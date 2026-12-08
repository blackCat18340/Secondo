package com.secondo.client;

import java.util.ArrayDeque;
import java.util.Arrays;

public final class FramePacingScheduler {

    public enum State {
        STARTUP,
        STABLE,
        RECOVER,
        STARVED,
        REBUFFER,
        RECONFIGURE
    }

    public interface BufferReleaser {
        boolean releaseBuffer(int bufferIndex, boolean render, long renderTimestampNs);

        void scheduleVsync();
    }

    public static final class Config {
        public final int targetFps;
        public final double displayRefreshRateHz;
        public final long appVsyncOffsetNanos;
        public final long targetBufferNs;
        public final long maxFrameAgeNs;
        public final int queueCapacity;

        public final boolean ageControlEnabled;
        public final long softAgeBudgetNs;
        public final long hardLocalAgeBudgetNs;
        public final boolean dropObsoleteAfterMiss;

        public final boolean recoveryEnabled;
        public final long recoveryCooldownNs;
        public final int recoveryWindowFrames;

        public final boolean adaptiveBufferEnabled;
        public final double adaptiveQuantile;
        public final int adaptiveWindowFrames;
        public final long adaptiveUpdateNs;
        public final long minBufferNs;
        public final long maxBufferNs;
        public final long hysteresisNs;
        public final long decreaseStableNs;

        public Config(
            int targetFps,
            double displayRefreshRateHz,
            long appVsyncOffsetNanos,
            long targetBufferNs,
            long maxFrameAgeNs,
            int queueCapacity,
            boolean ageControlEnabled,
            long softAgeBudgetNs,
            long hardLocalAgeBudgetNs,
            boolean dropObsoleteAfterMiss,
            boolean recoveryEnabled,
            long recoveryCooldownNs,
            int recoveryWindowFrames,
            boolean adaptiveBufferEnabled,
            double adaptiveQuantile,
            int adaptiveWindowFrames,
            long adaptiveUpdateNs,
            long minBufferNs,
            long maxBufferNs,
            long hysteresisNs,
            long decreaseStableNs
        ) {
            this.targetFps = Math.max(1, targetFps);
            this.displayRefreshRateHz = displayRefreshRateHz > 0.0
                ? displayRefreshRateHz
                : this.targetFps;
            this.appVsyncOffsetNanos = Math.max(0L, appVsyncOffsetNanos);
            this.targetBufferNs = Math.max(0L, targetBufferNs);
            this.maxFrameAgeNs = Math.max(0L, maxFrameAgeNs);
            this.queueCapacity = Math.max(1, queueCapacity);
            this.ageControlEnabled = ageControlEnabled;
            this.softAgeBudgetNs = Math.max(0L, softAgeBudgetNs);
            this.hardLocalAgeBudgetNs = Math.max(0L, hardLocalAgeBudgetNs);
            this.dropObsoleteAfterMiss = dropObsoleteAfterMiss;
            this.recoveryEnabled = recoveryEnabled;
            this.recoveryCooldownNs = Math.max(0L, recoveryCooldownNs);
            this.recoveryWindowFrames = Math.max(8, Math.min(256, recoveryWindowFrames));
            this.adaptiveBufferEnabled = adaptiveBufferEnabled;
            this.adaptiveQuantile = Math.max(0.50, Math.min(0.999, adaptiveQuantile));
            this.adaptiveWindowFrames = Math.max(30, Math.min(512, adaptiveWindowFrames));
            this.adaptiveUpdateNs = Math.max(100_000_000L, adaptiveUpdateNs);
            this.minBufferNs = Math.max(0L, minBufferNs);
            this.maxBufferNs = Math.max(this.minBufferNs, maxBufferNs);
            this.hysteresisNs = Math.max(500_000L, hysteresisNs);
            this.decreaseStableNs = Math.max(1_000_000_000L, decreaseStableNs);
        }

        public static Config defaults(
            int targetFps,
            double displayRefreshRateHz,
            long appVsyncOffsetNanos,
            boolean lowLatencyMode
        ) {
            int fps = Math.max(1, targetFps);
            double displayHz = displayRefreshRateHz > 0.0 ? displayRefreshRateHz : fps;
            long expectedIntervalNs = 1_000_000_000L / fps;
            long displayPeriodNs = Math.max(
                1_000_000L,
                Math.round(1_000_000_000.0 / displayHz)
            );
            long releaseBlockGuardNs = 13_000_000L;

            int cap = lowLatencyMode ? 2 : 3;

            long targetBuf = lowLatencyMode
                ? 2_000_000L
                : Math.max(
                    2_000_000L,
                    Math.min(3_500_000L, displayPeriodNs / 2L)
                );

            long minBuf = Math.max(
                2_000_000L,
                Math.min(3_500_000L, expectedIntervalNs / 4L)
            );
            long maxBuf = Math.min(
                12_500_000L,
                Math.min(
                    expectedIntervalNs,
                    Math.max((expectedIntervalNs * 3L) / 4L, 7_000_000L)
                )
            );
            if (maxBuf < minBuf) {
                maxBuf = minBuf;
            }
            if (targetBuf > maxBuf) {
                targetBuf = maxBuf;
            }

            long maxAge = Math.max(
                lowLatencyMode ? 22_000_000L : 23_000_000L,
                Math.min(45_000_000L, releaseBlockGuardNs + (expectedIntervalNs * 3L) / 2L)
            );
            long hardLocalAge = maxAge + 15_000_000L;

            long softAge = Math.min(
                22_000_000L,
                maxBuf + Math.min(expectedIntervalNs, displayPeriodNs)
            );

            int recovWindow = Math.max(120, Math.min(240, fps * 2));
            int adaptWindow = Math.max(120, Math.min(360, fps * 2));

            return new Config(
                fps,
                displayHz,
                appVsyncOffsetNanos,
                targetBuf,
                maxAge,
                cap,
                true,
                softAge,
                hardLocalAge,
                true,
                true,
                2_000_000_000L,
                recovWindow,
                !lowLatencyMode,
                0.95,
                adaptWindow,
                500_000_000L,
                minBuf,
                maxBuf,
                2_000_000L,
                5_000_000_000L
            );
        }
    }

    private static final class PendingFrame {
        final long ownershipId;
        final int bufferIndex;
        final long presentationTimeUs;
        final long clientRxCompleteNs;
        final long decodedReadyTimeNs;

        PendingFrame(
            long ownershipId,
            int bufferIndex,
            long presentationTimeUs,
            long clientRxCompleteNs,
            long decodedReadyTimeNs
        ) {
            this.ownershipId = ownershipId;
            this.bufferIndex = bufferIndex;
            this.presentationTimeUs = presentationTimeUs;
            this.clientRxCompleteNs = clientRxCompleteNs;
            this.decodedReadyTimeNs = decodedReadyTimeNs;
        }
    }

    private static final int IDLE_GRACE_SLOTS = 4;
    private static final long MAX_CATCHUP_SLOTS = 4L;
    private static final long ANCHOR_TOLERANCE_NS = 250_000L;
    private static final int ROLLING_CAP = 512;

    private final Object gate = new Object();
    private final Config config;
    private final int sessionGeneration;
    private final PlayoutTelemetry telemetry;
    private final BufferReleaser releaser;

    private final long expectedIntervalNs;
    private final long nominalDisplayPeriodNs;
    private final boolean isIntegerCadence;
    private final int cadenceRatio;
    private final long capSafeMaxBufferNs;

    private final ArrayDeque<PendingFrame> queue = new ArrayDeque<>(4);

    private State state = State.STARTUP;
    private boolean timelineActive;
    private long anchorVsyncNs;
    private long nextEligibleVsyncNs;
    private long slotIndex;
    private long phaseCorrectionNs;
    private long firstReadyNsForAnchor;
    private int consecutiveMisses;
    private int underflowDebt;

    private double ewmaAppWaitNs = -1.0;
    private long lastRecoveryNs;
    private final long[] waitRingNs = new long[ROLLING_CAP];
    private final long[] waitSortScratch = new long[ROLLING_CAP];
    private int waitRingCursor;
    private int waitRingCount;

    private long effectiveTargetBufferNs;
    private boolean hasSourceAnchor;
    private long sourceAnchorNs;
    private long sourceAnchorFrameId = -1L;
    private long sourceFrameCounter;
    private final long[] residualRingNs = new long[ROLLING_CAP];
    private final long[] residualSortScratch = new long[ROLLING_CAP];
    private int residualRingCursor;
    private int residualRingCount;
    private long lastAdaptiveUpdateNs;
    private long lastUnderflowNs;
    private long lastUnderflowIncreaseNs;

    private boolean closed;

    public FramePacingScheduler(
        Config config,
        int sessionGeneration,
        PlayoutTelemetry telemetry,
        BufferReleaser releaser
    ) {
        this.config = config;
        this.sessionGeneration = sessionGeneration;
        this.telemetry = telemetry;
        this.releaser = releaser;
        this.expectedIntervalNs = 1_000_000_000L / config.targetFps;
        this.nominalDisplayPeriodNs = Math.max(
            1_000_000L,
            Math.round(1_000_000_000.0 / config.displayRefreshRateHz)
        );
        int ratio = (int) Math.max(1L, Math.round(config.displayRefreshRateHz / config.targetFps));
        double cadenceErr = Math.abs(config.displayRefreshRateHz - config.targetFps * ratio);
        this.isIntegerCadence = cadenceErr <= 3.0;
        this.cadenceRatio = this.isIntegerCadence ? ratio : 1;
        long capBoundNs = Math.round(Math.max(0.5, config.queueCapacity - 2.0) * expectedIntervalNs);
        this.capSafeMaxBufferNs = Math.max(config.minBufferNs, Math.min(config.maxBufferNs, capBoundNs));
        this.effectiveTargetBufferNs = config.adaptiveBufferEnabled
            ? Math.min(config.targetBufferNs, this.capSafeMaxBufferNs)
            : config.targetBufferNs;
        this.telemetry.updateControlState(
            sessionGeneration,
            this.effectiveTargetBufferNs,
            this.state.name()
        );
    }

    public Config config() {
        return config;
    }

    public long displayPeriodNs() {
        long est = telemetry.estimatedVsyncPeriodNs();
        if (est >= (nominalDisplayPeriodNs * 90L) / 100L
            && est <= (nominalDisplayPeriodNs * 110L) / 100L) {
            return est;
        }
        return nominalDisplayPeriodNs;
    }

    public long effectiveTargetBufferNs() {
        synchronized (gate) {
            return effectiveTargetBufferNs;
        }
    }

    public State state() {
        synchronized (gate) {
            return state;
        }
    }

    public boolean shouldKeepVsyncArmed() {
        synchronized (gate) {
            if (closed) {
                return false;
            }
            return !queue.isEmpty() || (timelineActive && consecutiveMisses < IDLE_GRACE_SLOTS);
        }
    }

    public void onDecodedFrame(
        int generation,
        int bufferIndex,
        long presentationTimeUs,
        long decodedReadyTimeNs
    ) {
        if (generation != sessionGeneration) {
            releaseSilently(bufferIndex);
            return;
        }
        long ownershipId = telemetry.acquireOutputOwnership(
            generation, presentationTimeUs, decodedReadyTimeNs
        );
        if (ownershipId == 0L) {
            releaseSilently(bufferIndex);
            return;
        }
        long sourceFrameId = telemetry.lookupSourceFrameId(generation, presentationTimeUs);
        long clientRxCompleteNs = telemetry.lookupClientRxCompleteNs(
            generation, presentationTimeUs, decodedReadyTimeNs
        );

        PendingFrame evicted = null;
        boolean evictedDueToClosed = false;
        boolean shouldSchedule = false;
        synchronized (gate) {
            if (closed) {
                evicted = new PendingFrame(
                    ownershipId, bufferIndex, presentationTimeUs,
                    clientRxCompleteNs, decodedReadyTimeNs
                );
                evictedDueToClosed = true;
            } else {
                recordSourceResidualLocked(sourceFrameId, decodedReadyTimeNs);
                PendingFrame incoming = new PendingFrame(
                    ownershipId, bufferIndex, presentationTimeUs,
                    clientRxCompleteNs, decodedReadyTimeNs
                );
                if (queue.size() >= config.queueCapacity) {
                    evicted = queue.pollFirst();
                    evictedDueToClosed = false;
                }
                queue.addLast(incoming);
                if (!timelineActive && firstReadyNsForAnchor == 0L) {
                    firstReadyNsForAnchor = decodedReadyTimeNs;
                }
                shouldSchedule = true;
            }
        }
        if (evicted != null) {
            boolean ok = releaser.releaseBuffer(evicted.bufferIndex, false, 0L);
            if (!ok) {
                telemetry.onFrameReleaseFailed(generation, evicted.ownershipId);
            } else if (evictedDueToClosed) {
                telemetry.onFrameDiscardedLifecycle(generation, evicted.ownershipId);
            } else {
                telemetry.onFrameDroppedOverwritten(generation, evicted.ownershipId);
            }
        }
        if (shouldSchedule) {
            releaser.scheduleVsync();
        }
    }

    public void onVsync(long frameTimeNanos) {
        onVsync(frameTimeNanos, frameTimeNanos);
    }

    public void onVsync(long frameTimeNanos, long nowNs) {
        long displayPeriodNs = displayPeriodNs();
        long halfDisplayPeriodNs = displayPeriodNs / 2L;
        long renderTimeNanos = Math.max(0L, frameTimeNanos - config.appVsyncOffsetNanos);

        ArrayDeque<PendingFrame> ageExpired = null;
        ArrayDeque<PendingFrame> lateExpired = null;
        PendingFrame toRender = null;
        boolean eligibleSlot = false;
        boolean intentionalRecoveryThisSlot = false;
        int extraMissedSlots = 0;
        boolean scheduleMore = false;

        synchronized (gate) {
            if (closed) {
                return;
            }

            if (!timelineActive) {
                if (queue.isEmpty()) {
                    firstReadyNsForAnchor = 0L;
                    return;
                }
                long baseReadyNs = firstReadyNsForAnchor > 0L
                    ? firstReadyNsForAnchor
                    : queue.peekFirst().decodedReadyTimeNs;
                long firstEligibleNs = baseReadyNs + effectiveTargetBufferNs;
                if (effectiveTargetBufferNs > 0L
                    && frameTimeNanos + ANCHOR_TOLERANCE_NS < firstEligibleNs) {
                    scheduleMore = true;
                } else {
                    anchorTimelineLocked(frameTimeNanos, nowNs, false);
                }
            }

            if (timelineActive) {
                long slotIntervalNs = isIntegerCadence
                    ? (cadenceRatio * displayPeriodNs)
                    : expectedIntervalNs;
                long nextSlotNs = isIntegerCadence
                    ? nextEligibleVsyncNs
                    : computeSlotTimeNsLocked(slotIndex);

                if (frameTimeNanos - nextSlotNs > 4L * slotIntervalNs
                    && consecutiveMisses >= IDLE_GRACE_SLOTS) {
                    timelineActive = false;
                    state = State.REBUFFER;
                    telemetry.onRebufferEvent(sessionGeneration);
                    firstReadyNsForAnchor = queue.isEmpty()
                        ? 0L
                        : queue.peekFirst().decodedReadyTimeNs;
                    if (!queue.isEmpty()) {
                        long firstEligibleNs = firstReadyNsForAnchor + effectiveTargetBufferNs;
                        if (effectiveTargetBufferNs == 0L
                            || frameTimeNanos + ANCHOR_TOLERANCE_NS >= firstEligibleNs) {
                            anchorTimelineLocked(frameTimeNanos, nowNs, true);
                            nextSlotNs = frameTimeNanos;
                        } else {
                            scheduleMore = true;
                        }
                    }
                    telemetry.updateControlState(
                        sessionGeneration, effectiveTargetBufferNs, state.name()
                    );
                }

                if (timelineActive) {
                    boolean canStepEarlyOnThisVsync =
                        config.recoveryEnabled
                            && cadenceRatio >= 2
                            && !queue.isEmpty()
                            && frameTimeNanos + halfDisplayPeriodNs < nextSlotNs
                            && frameTimeNanos + displayPeriodNs + halfDisplayPeriodNs >= nextSlotNs
                            && shouldExecutePhaseStepRecoveryLocked(nowNs, displayPeriodNs);

                    if (canStepEarlyOnThisVsync) {
                        if (isIntegerCadence) {
                            nextEligibleVsyncNs = frameTimeNanos;
                            nextSlotNs = frameTimeNanos;
                        } else {
                            phaseCorrectionNs -= displayPeriodNs;
                            nextSlotNs = computeSlotTimeNsLocked(slotIndex);
                        }
                        lastRecoveryNs = nowNs;
                        ewmaAppWaitNs = Math.max(0.0, ewmaAppWaitNs - displayPeriodNs);
                        waitRingCount = 0;
                        waitRingCursor = 0;
                        state = State.RECOVER;
                        intentionalRecoveryThisSlot = true;
                        telemetry.onRecoveryEvent(sessionGeneration);
                    }

                    if (frameTimeNanos + halfDisplayPeriodNs < nextSlotNs) {
                        scheduleMore = !queue.isEmpty() || consecutiveMisses < IDLE_GRACE_SLOTS;
                    } else {
                        while (frameTimeNanos - nextSlotNs >= slotIntervalNs - halfDisplayPeriodNs
                            && extraMissedSlots < MAX_CATCHUP_SLOTS) {
                            extraMissedSlots++;
                            slotIndex++;
                            consecutiveMisses++;
                            if (isIntegerCadence) {
                                nextEligibleVsyncNs += slotIntervalNs;
                                nextSlotNs = nextEligibleVsyncNs;
                            } else {
                                nextSlotNs = computeSlotTimeNsLocked(slotIndex);
                            }
                        }
                        if (frameTimeNanos - nextSlotNs >= slotIntervalNs - halfDisplayPeriodNs) {
                            anchorTimelineLocked(frameTimeNanos, nowNs, true);
                            nextSlotNs = frameTimeNanos;
                        }

                        long hardReadyBudget = config.maxFrameAgeNs;
                        long hardLocalBudget = config.ageControlEnabled
                            ? config.hardLocalAgeBudgetNs
                            : 0L;
                        while (queue.size() > 1) {
                            PendingFrame oldest = queue.peekFirst();
                            boolean expiredReady = hardReadyBudget > 0L
                                && nowNs - oldest.decodedReadyTimeNs > hardReadyBudget;
                            boolean expiredLocal = hardLocalBudget > 0L
                                && nowNs - oldest.clientRxCompleteNs > hardLocalBudget;
                            if (!expiredReady && !expiredLocal) {
                                break;
                            }
                            if (ageExpired == null) {
                                ageExpired = new ArrayDeque<>(2);
                            }
                            ageExpired.addLast(queue.pollFirst());
                        }

                        if (config.ageControlEnabled
                            && config.dropObsoleteAfterMiss
                            && underflowDebt > 0
                            && queue.size() >= 2) {
                            long minSafeNextWaitNs = Math.max(0L, effectiveTargetBufferNs - 1_500_000L);
                            while (underflowDebt > 0 && queue.size() >= 2) {
                                PendingFrame second = peekSecondLocked();
                                long secondWaitNs = second != null
                                    ? (nowNs - second.decodedReadyTimeNs)
                                    : 0L;
                                if (secondWaitNs < minSafeNextWaitNs) {
                                    underflowDebt = 0;
                                    break;
                                }
                                if (lateExpired == null) {
                                    lateExpired = new ArrayDeque<>(2);
                                }
                                lateExpired.addLast(queue.pollFirst());
                                underflowDebt--;
                            }
                        }

                        eligibleSlot = true;
                        toRender = queue.pollFirst();
                        slotIndex++;
                        if (isIntegerCadence) {
                            nextEligibleVsyncNs = frameTimeNanos + slotIntervalNs;
                        }

                        if (toRender != null) {
                            consecutiveMisses = 0;
                            if (queue.isEmpty()) {
                                underflowDebt = 0;
                            }

                            if (!isIntegerCadence) {
                                long vsyncLatenessNs = frameTimeNanos - nextSlotNs;
                                if (!intentionalRecoveryThisSlot && vsyncLatenessNs >= halfDisplayPeriodNs) {
                                    long shiftPeriods = Math.max(
                                        1L,
                                        Math.round((double) vsyncLatenessNs / displayPeriodNs)
                                    );
                                    phaseCorrectionNs += shiftPeriods * displayPeriodNs;
                                }
                            }

                            long appWaitNs = Math.max(0L, nowNs - toRender.decodedReadyTimeNs);
                            recordAppWaitLocked(appWaitNs);

                            if (!intentionalRecoveryThisSlot) {
                                state = State.STABLE;
                            }

                            if (config.adaptiveBufferEnabled) {
                                maybeUpdateAdaptiveBufferLocked(nowNs, displayPeriodNs);
                            }
                        } else {
                            consecutiveMisses++;
                            state = State.STARVED;
                            lastUnderflowNs = nowNs;
                            waitRingCount = 0;
                            waitRingCursor = 0;
                            if (config.ageControlEnabled && config.dropObsoleteAfterMiss) {
                                underflowDebt = Math.min(2, underflowDebt + 1);
                            }
                            if (config.adaptiveBufferEnabled && extraMissedSlots == 0) {
                                increaseAdaptiveBufferOnUnderflowLocked(nowNs, displayPeriodNs);
                            }
                        }

                        telemetry.updateControlState(
                            sessionGeneration, effectiveTargetBufferNs, state.name()
                        );
                        scheduleMore = !queue.isEmpty() || consecutiveMisses < IDLE_GRACE_SLOTS;
                    }
                }
            }
        }

        if (ageExpired != null) {
            for (PendingFrame drop : ageExpired) {
                boolean ok = releaser.releaseBuffer(drop.bufferIndex, false, 0L);
                if (ok) {
                    if (config.ageControlEnabled) {
                        telemetry.onFrameDroppedAge(sessionGeneration, drop.ownershipId);
                    } else {
                        telemetry.onFrameDroppedLate(sessionGeneration, drop.ownershipId);
                    }
                } else {
                    telemetry.onFrameReleaseFailed(sessionGeneration, drop.ownershipId);
                }
            }
        }

        if (lateExpired != null) {
            for (PendingFrame drop : lateExpired) {
                boolean ok = releaser.releaseBuffer(drop.bufferIndex, false, 0L);
                if (ok) {
                    telemetry.onFrameDroppedLate(sessionGeneration, drop.ownershipId);
                } else {
                    telemetry.onFrameReleaseFailed(sessionGeneration, drop.ownershipId);
                }
            }
        }

        for (int i = 0; i < extraMissedSlots; i++) {
            telemetry.onEligiblePlayoutSlot(sessionGeneration, false);
        }

        if (eligibleSlot) {
            submitOrRecordMiss(toRender, frameTimeNanos, nowNs, renderTimeNanos);
        }

        if (scheduleMore) {
            releaser.scheduleVsync();
        }
    }

    private void anchorTimelineLocked(long frameTimeNanos, long nowNs, boolean isRebuffer) {
        anchorVsyncNs = frameTimeNanos;
        nextEligibleVsyncNs = frameTimeNanos;
        slotIndex = 0L;
        phaseCorrectionNs = 0L;
        consecutiveMisses = 0;
        underflowDebt = 0;
        ewmaAppWaitNs = -1.0;
        waitRingCount = 0;
        waitRingCursor = 0;
        lastRecoveryNs = nowNs;
        lastAdaptiveUpdateNs = nowNs;
        lastUnderflowNs = nowNs;
        lastUnderflowIncreaseNs = 0L;
        timelineActive = true;
        state = isRebuffer ? State.REBUFFER : State.STABLE;
    }

    private long computeSlotTimeNsLocked(long index) {
        return anchorVsyncNs
            + (index * 1_000_000_000L) / config.targetFps
            + phaseCorrectionNs;
    }

    private void recordAppWaitLocked(long appWaitNs) {
        if (ewmaAppWaitNs < 0.0) {
            ewmaAppWaitNs = appWaitNs;
        } else {
            ewmaAppWaitNs = ewmaAppWaitNs * 0.90 + appWaitNs * 0.10;
        }
        waitRingNs[waitRingCursor] = appWaitNs;
        waitRingCursor = (waitRingCursor + 1) % config.recoveryWindowFrames;
        if (waitRingCount < config.recoveryWindowFrames) {
            waitRingCount++;
        }
    }

    private void recordSourceResidualLocked(long sourceFrameId, long decodedReadyTimeNs) {
        if (!hasSourceAnchor) {
            hasSourceAnchor = true;
            sourceAnchorNs = decodedReadyTimeNs;
            sourceAnchorFrameId = sourceFrameId;
            sourceFrameCounter = 0L;
            return;
        }
        long stepIndex;
        if (sourceFrameId >= 0L && sourceAnchorFrameId >= 0L
            && sourceFrameId > sourceAnchorFrameId
            && sourceFrameId - sourceAnchorFrameId < 1_000_000L) {
            stepIndex = sourceFrameId - sourceAnchorFrameId;
        } else {
            sourceFrameCounter++;
            stepIndex = sourceFrameCounter;
        }
        long idealNs = sourceAnchorNs + (stepIndex * 1_000_000_000L) / config.targetFps;
        long residualNs = decodedReadyTimeNs - idealNs;
        if (Math.abs(residualNs) > 250_000_000L) {
            sourceAnchorNs = decodedReadyTimeNs;
            sourceAnchorFrameId = sourceFrameId;
            sourceFrameCounter = 0L;
            residualRingCount = 0;
            residualRingCursor = 0;
            return;
        }
        residualRingNs[residualRingCursor] = residualNs;
        residualRingCursor = (residualRingCursor + 1) % config.adaptiveWindowFrames;
        if (residualRingCount < config.adaptiveWindowFrames) {
            residualRingCount++;
        }
        sourceAnchorNs += residualNs / 400L;
    }

    private boolean shouldExecutePhaseStepRecoveryLocked(long nowNs, long displayPeriodNs) {
        if (nowNs - lastRecoveryNs < config.recoveryCooldownNs) {
            return false;
        }
        if (waitRingCount < config.recoveryWindowFrames) {
            return false;
        }
        long softTriggerNs = config.softAgeBudgetNs > 0L
            ? Math.max(config.softAgeBudgetNs, effectiveTargetBufferNs + displayPeriodNs)
            : (effectiveTargetBufferNs + displayPeriodNs + 1_500_000L);
        if (ewmaAppWaitNs <= softTriggerNs) {
            return false;
        }
        long p05WaitNs = rollingQuantileLocked(waitRingNs, waitSortScratch, waitRingCount, 0.05);
        long headWaitNs = nowNs - queue.peekFirst().decodedReadyTimeNs;
        long requiredHeadroomNs = effectiveTargetBufferNs + displayPeriodNs;
        return p05WaitNs > requiredHeadroomNs && headWaitNs > displayPeriodNs + 1_500_000L;
    }

    private PendingFrame peekSecondLocked() {
        int idx = 0;
        for (PendingFrame f : queue) {
            if (idx == 1) {
                return f;
            }
            idx++;
        }
        return null;
    }

    private void increaseAdaptiveBufferOnUnderflowLocked(long nowNs, long displayPeriodNs) {
        if (lastUnderflowIncreaseNs > 0L && nowNs - lastUnderflowIncreaseNs < 1_000_000_000L) {
            return;
        }
        long stepNs = Math.min(2_000_000L, Math.max(1_000_000L, displayPeriodNs / 3L));
        long next = Math.min(capSafeMaxBufferNs, effectiveTargetBufferNs + stepNs);
        if (next > effectiveTargetBufferNs) {
            effectiveTargetBufferNs = next;
            lastUnderflowIncreaseNs = nowNs;
        }
    }

    private void maybeUpdateAdaptiveBufferLocked(long nowNs, long displayPeriodNs) {
        if (nowNs - lastAdaptiveUpdateNs < config.adaptiveUpdateNs) {
            return;
        }
        lastAdaptiveUpdateNs = nowNs;
        if (residualRingCount < Math.min(30, config.adaptiveWindowFrames)) {
            return;
        }
        long medianNs = rollingQuantileLocked(
            residualRingNs, residualSortScratch, residualRingCount, 0.50
        );
        long qNs = rollingQuantileLocked(
            residualRingNs, residualSortScratch, residualRingCount, config.adaptiveQuantile
        );
        long positiveSpreadNs = Math.max(0L, qNs - medianNs);
        long safetyNs = 1_500_000L;
        long desiredNs = Math.max(
            config.minBufferNs,
            Math.min(capSafeMaxBufferNs, positiveSpreadNs + safetyNs)
        );
        long stepNs = Math.min(2_000_000L, Math.max(1_000_000L, displayPeriodNs / 3L));

        if (desiredNs > effectiveTargetBufferNs + config.hysteresisNs) {
            effectiveTargetBufferNs = Math.min(capSafeMaxBufferNs, effectiveTargetBufferNs + stepNs);
        } else if (desiredNs < effectiveTargetBufferNs - config.hysteresisNs
            && nowNs - lastUnderflowNs >= config.decreaseStableNs) {
            effectiveTargetBufferNs = Math.max(config.minBufferNs, effectiveTargetBufferNs - stepNs);
        }
    }

    private static long rollingQuantileLocked(
        long[] ring,
        long[] scratch,
        int count,
        double q
    ) {
        if (count <= 0) {
            return 0L;
        }
        System.arraycopy(ring, 0, scratch, 0, count);
        Arrays.sort(scratch, 0, count);
        int idx = (int) Math.floor(q * (count - 1));
        if (idx < 0) {
            idx = 0;
        } else if (idx >= count) {
            idx = count - 1;
        }
        return scratch[idx];
    }

    private void submitOrRecordMiss(
        PendingFrame frame,
        long frameTimeNanos,
        long nowNs,
        long renderTimeNanos
    ) {
        if (frame == null) {
            telemetry.onEligiblePlayoutSlot(sessionGeneration, false);
            return;
        }
        boolean ok = releaser.releaseBuffer(frame.bufferIndex, true, renderTimeNanos);
        if (!ok) {
            telemetry.onFrameReleaseFailed(sessionGeneration, frame.ownershipId);
            return;
        }
        telemetry.onEligiblePlayoutSlot(sessionGeneration, true);
        long presentUs = frameTimeNanos / 1_000L - frame.presentationTimeUs;
        telemetry.onFrameReleasedToSurface(
            sessionGeneration,
            frame.ownershipId,
            frame.presentationTimeUs,
            frame.decodedReadyTimeNs,
            nowNs,
            presentUs
        );
    }

    public void clearLifecycle() {
        ArrayDeque<PendingFrame> toDiscard;
        synchronized (gate) {
            closed = true;
            timelineActive = false;
            state = State.RECONFIGURE;
            firstReadyNsForAnchor = 0L;
            underflowDebt = 0;
            telemetry.updateControlState(
                sessionGeneration, effectiveTargetBufferNs, state.name()
            );
            if (queue.isEmpty()) {
                return;
            }
            toDiscard = new ArrayDeque<>(queue);
            queue.clear();
        }
        for (PendingFrame frame : toDiscard) {
            boolean ok = releaser.releaseBuffer(frame.bufferIndex, false, 0L);
            if (ok) {
                telemetry.onFrameDiscardedLifecycle(sessionGeneration, frame.ownershipId);
            } else {
                telemetry.onFrameReleaseFailed(sessionGeneration, frame.ownershipId);
            }
        }
    }

    private void releaseSilently(int bufferIndex) {
        releaser.releaseBuffer(bufferIndex, false, 0L);
    }
}
