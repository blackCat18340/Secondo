package com.secondo.client;

import java.util.Arrays;
import java.util.LinkedHashMap;
import java.util.Map;

public final class PlayoutTelemetry {
    private static final int FRAME_RING_SIZE = 128;
    private static final int FRAME_RING_MASK = FRAME_RING_SIZE - 1;
    private static final int OWNERSHIP_TABLE_SIZE = 64;
    private static final long MAX_VALID_LATENCY_US = 500_000L;

    private final Object gate = new Object();

    private final int[] ringSessionGen = new int[FRAME_RING_SIZE];
    private final long[] ringSourceFrameId = new long[FRAME_RING_SIZE];
    private final long[] ringPtsUs = new long[FRAME_RING_SIZE];
    private final long[] ringClientRxCompleteNs = new long[FRAME_RING_SIZE];
    private final long[] ringEnqueueNs = new long[FRAME_RING_SIZE];
    private int ringCursor;

    private final int[] ownGen = new int[OWNERSHIP_TABLE_SIZE];
    private final long[] ownId = new long[OWNERSHIP_TABLE_SIZE];
    private final boolean[] ownActive = new boolean[OWNERSHIP_TABLE_SIZE];
    private long nextOwnershipId = 1L;

    private int sessionGeneration;
    private int targetFps = 60;
    private long expectedIntervalNs = 1_000_000_000L / 60L;
    private double displayRefreshRateHz = 60.0;
    private long feedbackSeq;

    private boolean hasLastVsyncTime;
    private long lastVsyncTimeNs;
    private double estimatedVsyncPeriodNsDouble = 16_666_667.0;
    private long estimatedVsyncPeriodNs = 16_666_667L;
    private long vsyncPeriodSamples;

    private int windowStartPending;
    private int currentPending;
    private long wDecodedOutputFrames;
    private long wReleasedOutputFrames;
    private long wOverwrittenOutputFrames;
    private long wLateDroppedOutputFrames;
    private long wAgeDroppedOutputFrames;
    private long wLifecycleDiscardedFrames;
    private long wReleaseFailedFrames;
    private long wOwnershipViolations;
    private long wQueueUnderflows;
    private long wRecoveryEvents;
    private long wRebufferEvents;
    private long wAppWaitSumUs;
    private long wAppWaitCount;

    private long effectiveTargetBufferNs;
    private String schedulerState = "STARTUP";
    private double rateFeedbackIntegralPpm;
    private double recommendedRatePpm;

    private volatile long instPresentLatencyUs;
    private volatile long instDecodeLatencyUs;
    private volatile long instInputLatencyUs;

    public PlayoutTelemetry() {}

    public int beginSession(int fps, double displayHz) {
        synchronized (gate) {
            sessionGeneration++;
            targetFps = Math.max(1, fps);
            expectedIntervalNs = 1_000_000_000L / targetFps;
            displayRefreshRateHz = displayHz > 0.0 ? displayHz : targetFps;
            estimatedVsyncPeriodNsDouble = Math.max(
                1_000_000.0,
                1_000_000_000.0 / displayRefreshRateHz
            );
            estimatedVsyncPeriodNs = Math.round(estimatedVsyncPeriodNsDouble);
            vsyncPeriodSamples = 0L;
            feedbackSeq = 0L;

            hasLastVsyncTime = false;
            lastVsyncTimeNs = 0L;

            Arrays.fill(ringSessionGen, 0);
            ringCursor = 0;

            Arrays.fill(ownActive, false);
            Arrays.fill(ownGen, 0);

            windowStartPending = 0;
            currentPending = 0;
            effectiveTargetBufferNs = 0L;
            schedulerState = "STARTUP";
            rateFeedbackIntegralPpm = 0.0;
            recommendedRatePpm = 0.0;

            clearWindowCountersLocked();

            instPresentLatencyUs = 0;
            instDecodeLatencyUs = 0;
            instInputLatencyUs = 0;

            return sessionGeneration;
        }
    }

    public void resetVsyncTracking() {
        synchronized (gate) {
            hasLastVsyncTime = false;
            lastVsyncTimeNs = 0L;
        }
    }

    public void onVsyncCallback(int generation, long frameTimeNanos, long nominalDisplayPeriodNs) {
        synchronized (gate) {
            if (generation != sessionGeneration) {
                return;
            }
            if (hasLastVsyncTime && nominalDisplayPeriodNs > 0L) {
                long delta = frameTimeNanos - lastVsyncTimeNs;
                if (delta >= (nominalDisplayPeriodNs * 85L) / 100L
                    && delta <= (nominalDisplayPeriodNs * 115L) / 100L) {
                    estimatedVsyncPeriodNsDouble =
                        estimatedVsyncPeriodNsDouble * 0.98 + delta * 0.02;
                    estimatedVsyncPeriodNs = Math.round(estimatedVsyncPeriodNsDouble);
                    vsyncPeriodSamples++;
                }
            }
            lastVsyncTimeNs = frameTimeNanos;
            hasLastVsyncTime = true;
        }
    }

    public long estimatedVsyncPeriodNs() {
        synchronized (gate) {
            return estimatedVsyncPeriodNs;
        }
    }

    public void updateControlState(int generation, long targetBufferNs, String stateName) {
        synchronized (gate) {
            if (generation != sessionGeneration) {
                return;
            }
            effectiveTargetBufferNs = Math.max(0L, targetBufferNs);
            schedulerState = stateName != null ? stateName : "STABLE";
        }
    }

    public void onRecoveryEvent(int generation) {
        synchronized (gate) {
            if (generation != sessionGeneration) {
                return;
            }
            wRecoveryEvents++;
        }
    }

    public void onRebufferEvent(int generation) {
        synchronized (gate) {
            if (generation != sessionGeneration) {
                return;
            }
            wRebufferEvents++;
        }
    }

    public void onFrameEnqueued(
        int generation,
        long localPtsUs,
        long sourceFrameId,
        long clientRxCompleteNs,
        long enqueueTimeNs
    ) {
        synchronized (gate) {
            if (generation != sessionGeneration) {
                return;
            }
            int slot = ringCursor & FRAME_RING_MASK;
            ringCursor++;
            ringSessionGen[slot] = generation;
            ringSourceFrameId[slot] = sourceFrameId;
            ringPtsUs[slot] = localPtsUs;
            ringClientRxCompleteNs[slot] = clientRxCompleteNs > 0L
                ? clientRxCompleteNs
                : enqueueTimeNs;
            ringEnqueueNs[slot] = enqueueTimeNs;
        }
    }

    public void onDecoderInputQueued(int generation, long localPtsUs, long inputTimeNs) {
        synchronized (gate) {
            if (generation != sessionGeneration) {
                return;
            }
            int slot = findRingSlotLocked(generation, localPtsUs);
            long inputUs = slot >= 0
                ? (inputTimeNs - ringEnqueueNs[slot]) / 1_000L
                : (inputTimeNs / 1_000L - localPtsUs);
            if (inputUs >= 0L && inputUs < MAX_VALID_LATENCY_US) {
                instInputLatencyUs = inputUs;
            }
        }
    }

    public long acquireOutputOwnership(int generation, long localPtsUs, long decodedReadyNs) {
        synchronized (gate) {
            if (generation != sessionGeneration) {
                return 0L;
            }
            long ownershipId = nextOwnershipId++;
            int ownSlot = findFreeOwnershipSlotLocked();
            if (ownSlot >= 0) {
                ownGen[ownSlot] = generation;
                ownId[ownSlot] = ownershipId;
                ownActive[ownSlot] = true;
            } else {
                wOwnershipViolations++;
            }

            wDecodedOutputFrames++;
            currentPending++;

            int slot = findRingSlotLocked(generation, localPtsUs);
            long decodeUs = slot >= 0
                ? (decodedReadyNs - ringEnqueueNs[slot]) / 1_000L
                : (decodedReadyNs / 1_000L - localPtsUs);
            if (decodeUs >= 0L && decodeUs < MAX_VALID_LATENCY_US) {
                instDecodeLatencyUs = decodeUs;
            }
            return ownershipId;
        }
    }

    public long lookupClientRxCompleteNs(int generation, long localPtsUs, long fallbackNs) {
        synchronized (gate) {
            if (generation != sessionGeneration) {
                return fallbackNs;
            }
            int slot = findRingSlotLocked(generation, localPtsUs);
            if (slot >= 0 && ringClientRxCompleteNs[slot] > 0L) {
                return ringClientRxCompleteNs[slot];
            }
            return fallbackNs;
        }
    }

    public long lookupSourceFrameId(int generation, long localPtsUs) {
        synchronized (gate) {
            if (generation != sessionGeneration) {
                return -1L;
            }
            int slot = findRingSlotLocked(generation, localPtsUs);
            return slot >= 0 ? ringSourceFrameId[slot] : -1L;
        }
    }

    public void onFrameReleasedToSurface(
        int generation,
        long ownershipId,
        long localPtsUs,
        long decodedReadyNs,
        long releaseCallNs,
        long reportedPresentLatencyUs
    ) {
        synchronized (gate) {
            if (!terminateOwnershipLocked(generation, ownershipId)) {
                return;
            }
            wReleasedOutputFrames++;

            long appWaitUs = Math.max(0L, (releaseCallNs - decodedReadyNs) / 1_000L);
            if (appWaitUs < MAX_VALID_LATENCY_US) {
                wAppWaitSumUs += appWaitUs;
                wAppWaitCount++;
            }

            int slot = findRingSlotLocked(generation, localPtsUs);
            long enqueueNs = slot >= 0 ? ringEnqueueNs[slot] : localPtsUs * 1_000L;
            long frameAgeUs = Math.max(0L, (releaseCallNs - enqueueNs) / 1_000L);
            long releaseUs = reportedPresentLatencyUs > 0L
                ? reportedPresentLatencyUs
                : frameAgeUs;
            if (releaseUs >= 0L && releaseUs < MAX_VALID_LATENCY_US) {
                instPresentLatencyUs = releaseUs;
            }
        }
    }

    public void onFrameDroppedOverwritten(int generation, long ownershipId) {
        synchronized (gate) {
            if (!terminateOwnershipLocked(generation, ownershipId)) {
                return;
            }
            wOverwrittenOutputFrames++;
        }
    }

    public void onFrameDroppedLate(int generation, long ownershipId) {
        synchronized (gate) {
            if (!terminateOwnershipLocked(generation, ownershipId)) {
                return;
            }
            wLateDroppedOutputFrames++;
        }
    }

    public void onFrameDroppedAge(int generation, long ownershipId) {
        synchronized (gate) {
            if (!terminateOwnershipLocked(generation, ownershipId)) {
                return;
            }
            wAgeDroppedOutputFrames++;
        }
    }

    public void onFrameDiscardedLifecycle(int generation, long ownershipId) {
        synchronized (gate) {
            if (!terminateOwnershipLocked(generation, ownershipId)) {
                return;
            }
            wLifecycleDiscardedFrames++;
        }
    }

    public void onFrameReleaseFailed(int generation, long ownershipId) {
        synchronized (gate) {
            if (!terminateOwnershipLocked(generation, ownershipId)) {
                return;
            }
            wReleaseFailedFrames++;
        }
    }

    public void onEligiblePlayoutSlot(int generation, boolean hadFrame) {
        synchronized (gate) {
            if (generation != sessionGeneration) {
                return;
            }
            if (!hadFrame) {
                wQueueUnderflows++;
            }
        }
    }

    private int findFreeOwnershipSlotLocked() {
        for (int i = 0; i < OWNERSHIP_TABLE_SIZE; i++) {
            if (!ownActive[i]) {
                return i;
            }
        }
        return -1;
    }

    private boolean terminateOwnershipLocked(int generation, long ownershipId) {
        if (generation != sessionGeneration) {
            return false;
        }
        if (ownershipId > 0L) {
            int found = -1;
            for (int i = 0; i < OWNERSHIP_TABLE_SIZE; i++) {
                if (ownActive[i] && ownGen[i] == generation && ownId[i] == ownershipId) {
                    found = i;
                    break;
                }
            }
            if (found < 0) {
                wOwnershipViolations++;
                return false;
            }
            ownActive[found] = false;
        }
        currentPending = Math.max(0, currentPending - 1);
        return true;
    }

    private int findRingSlotLocked(int generation, long ptsUs) {
        int start = (ringCursor - 1) & FRAME_RING_MASK;
        for (int i = 0; i < FRAME_RING_SIZE; i++) {
            int idx = (start - i) & FRAME_RING_MASK;
            if (ringSessionGen[idx] == generation && ringPtsUs[idx] == ptsUs) {
                return idx;
            }
        }
        return -1;
    }

    private void updateSlowRateFeedbackLocked() {
        double appWaitMeanMs = wAppWaitCount > 0
            ? (wAppWaitSumUs / (double) wAppWaitCount) / 1_000.0
            : -1.0;
        if (appWaitMeanMs < 0.0 || wReleasedOutputFrames < Math.max(10, targetFps / 4)) {
            return;
        }
        double displayPeriodMs = displayRefreshRateHz > 0.0
            ? (1_000.0 / displayRefreshRateHz)
            : (expectedIntervalNs / 1_000_000.0);

        double panelFeedforwardPpm = 0.0;
        if (vsyncPeriodSamples >= 120 && estimatedVsyncPeriodNs > 0L && displayRefreshRateHz > 0.0) {
            double measuredHz = 1_000_000_000.0 / estimatedVsyncPeriodNs;
            double rawPpm = ((measuredHz / displayRefreshRateHz) - 1.0) * 1_000_000.0;
            if (Math.abs(rawPpm) >= 25.0 && Math.abs(rawPpm) <= 2_500.0) {
                panelFeedforwardPpm = Math.max(-1000.0, Math.min(1000.0, rawPpm));
            }
        }

        double nominalAppWaitMs = (effectiveTargetBufferNs / 1_000_000.0) + 0.5 * displayPeriodMs;
        double errorMs = appWaitMeanMs - nominalAppWaitMs;
        double deadbandMs = Math.max(1.5, (expectedIntervalNs / 1_000_000.0) * 0.22);
        double proportionalPpm = 0.0;
        if (Math.abs(errorMs) > deadbandMs) {
            double excess = errorMs > 0 ? (errorMs - deadbandMs) : (errorMs + deadbandMs);
            proportionalPpm = -excess * 30.0;
        }
        boolean cleanWindow = wQueueUnderflows == 0
            && wRecoveryEvents == 0
            && wLateDroppedOutputFrames == 0
            && wAgeDroppedOutputFrames == 0;
        if (cleanWindow && Math.abs(errorMs) > deadbandMs) {
            double excess = errorMs > 0 ? (errorMs - deadbandMs) : (errorMs + deadbandMs);
            rateFeedbackIntegralPpm += -excess * 12.0;
        }
        if (rateFeedbackIntegralPpm > 800.0) {
            rateFeedbackIntegralPpm = 800.0;
        } else if (rateFeedbackIntegralPpm < -800.0) {
            rateFeedbackIntegralPpm = -800.0;
        }
        double totalPpm = panelFeedforwardPpm + rateFeedbackIntegralPpm + proportionalPpm;
        if (totalPpm > 1000.0) {
            totalPpm = 1000.0;
        } else if (totalPpm < -1000.0) {
            totalPpm = -1000.0;
        }
        recommendedRatePpm = totalPpm;
    }

    private void clearWindowCountersLocked() {
        wDecodedOutputFrames = 0;
        wReleasedOutputFrames = 0;
        wOverwrittenOutputFrames = 0;
        wLateDroppedOutputFrames = 0;
        wAgeDroppedOutputFrames = 0;
        wLifecycleDiscardedFrames = 0;
        wReleaseFailedFrames = 0;
        wOwnershipViolations = 0;
        wQueueUnderflows = 0;
        wRecoveryEvents = 0;
        wRebufferEvents = 0;
        wAppWaitSumUs = 0;
        wAppWaitCount = 0;
    }

    public Map<String, Object> takeWindowSnapshot() {
        synchronized (gate) {
            updateSlowRateFeedbackLocked();
            feedbackSeq++;

            long droppedOutputFrames =
                wOverwrittenOutputFrames + wLateDroppedOutputFrames + wAgeDroppedOutputFrames;
            long lhs = windowStartPending + wDecodedOutputFrames;
            long rhs = wReleasedOutputFrames
                + droppedOutputFrames
                + wLifecycleDiscardedFrames
                + wReleaseFailedFrames
                + currentPending;

            Map<String, Object> out = new LinkedHashMap<>();
            out.put("decodeLatencyUs", instDecodeLatencyUs);
            out.put("presentLatencyUs", instPresentLatencyUs);
            out.put("inputLatencyUs", instInputLatencyUs);

            Map<String, Object> playout = new LinkedHashMap<>();
            playout.put("feedbackEpoch", sessionGeneration);
            playout.put("feedbackSeq", feedbackSeq);
            playout.put("recommendedRatePpm", recommendedRatePpm);
            playout.put("conservationValid", lhs == rhs && wOwnershipViolations == 0L);
            playout.put("decodedOutputFrames", wDecodedOutputFrames);
            playout.put("releasedOutputFrames", wReleasedOutputFrames);
            playout.put("droppedOutputFrames", droppedOutputFrames);
            playout.put("overwrittenOutputFrames", wOverwrittenOutputFrames);
            playout.put("lateDroppedOutputFrames", wLateDroppedOutputFrames);
            playout.put("ageDroppedOutputFrames", wAgeDroppedOutputFrames);
            playout.put("lifecycleDiscardedFrames", wLifecycleDiscardedFrames);
            playout.put("releaseFailedFrames", wReleaseFailedFrames);
            playout.put("queueUnderflows", wQueueUnderflows);
            playout.put("recoveryEvents", wRecoveryEvents);
            playout.put("rebufferEvents", wRebufferEvents);
            playout.put("effectiveTargetBufferUs", effectiveTargetBufferNs / 1_000L);
            playout.put("schedulerState", schedulerState);
            out.put("playout", playout);

            windowStartPending = currentPending;
            clearWindowCountersLocked();
            return out;
        }
    }
}
