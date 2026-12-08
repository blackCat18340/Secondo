package com.secondo.client;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicReference;

public final class FramePacingSchedulerTest {
    private static final long NS_PER_MS = 1_000_000L;
    private static final long BASE_TIME_NS = 10_000_000_000L;

    private static final class MockReleaser implements FramePacingScheduler.BufferReleaser {
        final Map<Integer, Integer> releaseCounts = new HashMap<>();
        final List<Integer> renderedIndices = new ArrayList<>();
        final List<Long> renderedTimestampsNs = new ArrayList<>();
        final List<Integer> droppedIndices = new ArrayList<>();
        int failOnBufferIndex = -1;
        boolean vsyncScheduled;

        @Override
        public synchronized boolean releaseBuffer(
            int bufferIndex,
            boolean render,
            long renderTimestampNs
        ) {
            releaseCounts.put(bufferIndex, releaseCounts.getOrDefault(bufferIndex, 0) + 1);
            if (bufferIndex == failOnBufferIndex) {
                return false;
            }
            if (render) {
                renderedIndices.add(bufferIndex);
                renderedTimestampsNs.add(renderTimestampNs);
            } else {
                droppedIndices.add(bufferIndex);
            }
            return true;
        }

        @Override
        public synchronized void scheduleVsync() {
            vsyncScheduled = true;
        }

        synchronized boolean consumeVsyncScheduled() {
            boolean was = vsyncScheduled;
            vsyncScheduled = false;
            return was;
        }

        synchronized void assertExactOnce(int expectedBufferCount) {
            assertEq(expectedBufferCount, releaseCounts.size(), "unique released buffer count");
            for (Map.Entry<Integer, Integer> entry : releaseCounts.entrySet()) {
                assertEq(1, entry.getValue(), "release count for buffer " + entry.getKey());
            }
        }
    }

    @SuppressWarnings("unchecked")
    private static Map<String, Object> playout(Map<String, Object> snap) {
        return (Map<String, Object>) snap.get("playout");
    }

    private static long asLong(Map<String, Object> m, String key) {
        return ((Number) m.get(key)).longValue();
    }

    private static double asDouble(Map<String, Object> m, String key) {
        return ((Number) m.get(key)).doubleValue();
    }

    private static boolean asBool(Map<String, Object> m, String key) {
        return (Boolean) m.get(key);
    }

    private static void assertTrue(boolean cond, String msg) {
        if (!cond) {
            throw new AssertionError("Assertion failed: " + msg);
        }
    }

    private static void assertEq(long expected, long actual, String msg) {
        if (expected != actual) {
            throw new AssertionError(msg + ": expected=" + expected + ", actual=" + actual);
        }
    }

    private static void assertConservation(Map<String, Object> snap, String label) {
        Map<String, Object> p = playout(snap);
        assertTrue(asBool(p, "conservationValid"), label + " conservationValid");
    }

    private static void test1_DefaultsCap3AndLowLatencyCap2() {
        FramePacingScheduler.Config cap3 =
            FramePacingScheduler.Config.defaults(144, 144.0, 3_878_000L, false);
        assertEq(3, cap3.queueCapacity, "default cap3");
        assertTrue(cap3.adaptiveBufferEnabled, "default adaptiveBufferEnabled");

        FramePacingScheduler.Config cap2 =
            FramePacingScheduler.Config.defaults(144, 144.0, 3_878_000L, true);
        assertEq(2, cap2.queueCapacity, "low-latency cap2");
        assertTrue(!cap2.adaptiveBufferEnabled, "low-latency fixed buffer");
        assertEq(2 * NS_PER_MS, cap2.targetBufferNs, "low-latency 2ms cushion");
    }

    private static void test2_Steady60At120And144At144() {
        for (boolean lowLatency : new boolean[] { false, true }) {
            PlayoutTelemetry telemetry = new PlayoutTelemetry();
            int gen = telemetry.beginSession(60, 120.0);
            MockReleaser releaser = new MockReleaser();
            FramePacingScheduler.Config cfg =
                FramePacingScheduler.Config.defaults(60, 120.0, 3_878_000L, lowLatency);
            FramePacingScheduler scheduler =
                new FramePacingScheduler(cfg, gen, telemetry, releaser);

            int totalFrames = 180;
            int sent = 0;
            for (long v = 0; v < 420 && releaser.renderedIndices.size() < totalFrames; v++) {
                long vsyncNs = BASE_TIME_NS + (v * 1_000_000_000L) / 120L;
                while (sent < totalFrames) {
                    long readyNs = BASE_TIME_NS + (sent * 1_000_000_000L) / 60L + 10 * NS_PER_MS;
                    if (readyNs > vsyncNs) break;
                    long enqNs = readyNs - 10 * NS_PER_MS;
                    long ptsUs = enqNs / 1_000L;
                    telemetry.onFrameEnqueued(gen, ptsUs, sent, enqNs - 500_000L, enqNs);
                    telemetry.onDecoderInputQueued(gen, ptsUs, enqNs + 200_000L);
                    scheduler.onDecodedFrame(gen, sent, ptsUs, readyNs);
                    sent++;
                }
                if (releaser.consumeVsyncScheduled()) {
                    telemetry.onVsyncCallback(gen, vsyncNs, scheduler.displayPeriodNs());
                    scheduler.onVsync(vsyncNs, vsyncNs);
                }
            }
            scheduler.clearLifecycle();
            Map<String, Object> snap = telemetry.takeWindowSnapshot();
            assertConservation(snap, "60@120 lowLatency=" + lowLatency);
            Map<String, Object> p = playout(snap);
            assertEq(totalFrames, asLong(p, "decodedOutputFrames"), "decoded 60@120");
            assertEq(totalFrames, asLong(p, "releasedOutputFrames"), "released 60@120");
            assertEq(0, asLong(p, "droppedOutputFrames"), "drops 60@120");
            assertEq(0, asLong(p, "queueUnderflows"), "underflows 60@120");
            assertTrue(asLong(snap, "decodeLatencyUs") > 0, "decodeLatencyUs");
            assertTrue(asLong(snap, "presentLatencyUs") > 0, "presentLatencyUs");
            releaser.assertExactOnce(totalFrames);
        }

        PlayoutTelemetry telemetry = new PlayoutTelemetry();
        int gen = telemetry.beginSession(144, 144.0);
        MockReleaser releaser = new MockReleaser();
        FramePacingScheduler.Config cfg =
            FramePacingScheduler.Config.defaults(144, 144.0, 3_878_000L, false);
        FramePacingScheduler scheduler =
            new FramePacingScheduler(cfg, gen, telemetry, releaser);
        int totalFrames = 288;
        int sent = 0;
        for (long v = 0; v < 340 && releaser.renderedIndices.size() < totalFrames; v++) {
            long vsyncNs = BASE_TIME_NS + (v * 1_000_000_000L) / 144L;
            while (sent < totalFrames) {
                long readyNs = BASE_TIME_NS + (sent * 1_000_000_000L) / 144L + 8 * NS_PER_MS;
                if (readyNs > vsyncNs) break;
                long enqNs = readyNs - 8 * NS_PER_MS;
                long ptsUs = enqNs / 1_000L;
                telemetry.onFrameEnqueued(gen, ptsUs, sent, enqNs, enqNs);
                scheduler.onDecodedFrame(gen, sent, ptsUs, readyNs);
                sent++;
            }
            if (releaser.consumeVsyncScheduled()) {
                telemetry.onVsyncCallback(gen, vsyncNs, scheduler.displayPeriodNs());
                scheduler.onVsync(vsyncNs, vsyncNs);
            }
        }
        scheduler.clearLifecycle();
        Map<String, Object> snap = telemetry.takeWindowSnapshot();
        assertConservation(snap, "144@144");
        Map<String, Object> p = playout(snap);
        assertEq(totalFrames, asLong(p, "releasedOutputFrames"), "released 144@144");
        assertEq(0, asLong(p, "droppedOutputFrames"), "drops 144@144");
        releaser.assertExactOnce(totalFrames);
    }

    private static void test3_IdlePauseRebufferAndLifecycleDiscard() {
        PlayoutTelemetry telemetry = new PlayoutTelemetry();
        int gen = telemetry.beginSession(60, 120.0);
        MockReleaser releaser = new MockReleaser();
        FramePacingScheduler.Config cfg =
            FramePacingScheduler.Config.defaults(60, 120.0, 0L, false);
        FramePacingScheduler scheduler =
            new FramePacingScheduler(cfg, gen, telemetry, releaser);

        long t = BASE_TIME_NS;
        scheduler.onDecodedFrame(gen, 0, t / 1_000L, t);
        scheduler.onVsync(t + 5 * NS_PER_MS, t + 5 * NS_PER_MS);
        for (int i = 1; i <= 5; i++) {
            long vt = t + 5 * NS_PER_MS + i * 16_666_667L;
            scheduler.onVsync(vt, vt);
        }
        assertTrue(!scheduler.shouldKeepVsyncArmed(), "VSync disarms after idle grace");

        long resumeNs = t + 500 * NS_PER_MS;
        scheduler.onDecodedFrame(gen, 1, resumeNs / 1_000L, resumeNs);
        scheduler.onVsync(resumeNs + 5 * NS_PER_MS, resumeNs + 5 * NS_PER_MS);

        scheduler.onDecodedFrame(gen, 2, (resumeNs + 16 * NS_PER_MS) / 1_000L, resumeNs + 16 * NS_PER_MS);
        scheduler.onDecodedFrame(gen, 3, (resumeNs + 32 * NS_PER_MS) / 1_000L, resumeNs + 32 * NS_PER_MS);
        scheduler.clearLifecycle();

        int gen2 = telemetry.beginSession(60, 120.0);
        assertTrue(gen2 > gen, "sessionGeneration increments");
        scheduler.onDecodedFrame(gen, 4, (resumeNs + 48 * NS_PER_MS) / 1_000L, resumeNs + 48 * NS_PER_MS);

        Map<String, Object> snap = telemetry.takeWindowSnapshot();
        assertConservation(snap, "idle-rebuffer-lifecycle");
        releaser.assertExactOnce(5);
    }

    private static void test4_OverflowAgeAndReleaseFailureAccounting() {
        PlayoutTelemetry telemetry = new PlayoutTelemetry();
        int gen = telemetry.beginSession(144, 144.0);
        MockReleaser releaser = new MockReleaser();
        releaser.failOnBufferIndex = 3;
        FramePacingScheduler.Config cfg =
            FramePacingScheduler.Config.defaults(144, 144.0, 0L, true);
        FramePacingScheduler scheduler =
            new FramePacingScheduler(cfg, gen, telemetry, releaser);

        long t = BASE_TIME_NS;
        scheduler.onDecodedFrame(gen, 0, t / 1_000L, t);
        scheduler.onDecodedFrame(gen, 1, (t + 2 * NS_PER_MS) / 1_000L, t + 2 * NS_PER_MS);
        scheduler.onDecodedFrame(gen, 2, (t + 4 * NS_PER_MS) / 1_000L, t + 4 * NS_PER_MS);
        scheduler.onVsync(t + 100 * NS_PER_MS, t + 100 * NS_PER_MS);
        scheduler.onDecodedFrame(gen, 3, (t + 105 * NS_PER_MS) / 1_000L, t + 105 * NS_PER_MS);
        scheduler.onVsync(t + 107 * NS_PER_MS, t + 107 * NS_PER_MS);
        scheduler.clearLifecycle();

        Map<String, Object> snap = telemetry.takeWindowSnapshot();
        assertConservation(snap, "overflow-age-failure");
        Map<String, Object> p = playout(snap);
        assertEq(1, asLong(p, "overwrittenOutputFrames"), "overwritten");
        assertEq(1, asLong(p, "ageDroppedOutputFrames"), "ageDropped");
        assertEq(1, asLong(p, "releaseFailedFrames"), "releaseFailed");
        assertEq(1, asLong(p, "releasedOutputFrames"), "released");
        releaser.assertExactOnce(4);
    }

    private static void test5_Phase6D_60At120PhaseStepRecovery() {
        PlayoutTelemetry telemetry = new PlayoutTelemetry();
        int gen = telemetry.beginSession(60, 120.0);
        MockReleaser releaser = new MockReleaser();
        FramePacingScheduler.Config cfg = new FramePacingScheduler.Config(
            60, 120.0, 0L,
            3 * NS_PER_MS, 45 * NS_PER_MS, 3,
            true, 12 * NS_PER_MS, 60 * NS_PER_MS, true,
            true, 500 * NS_PER_MS, 16,
            false, 0.95, 60, 500 * NS_PER_MS,
            2 * NS_PER_MS, 12 * NS_PER_MS, 2 * NS_PER_MS, 5_000 * NS_PER_MS
        );
        FramePacingScheduler scheduler =
            new FramePacingScheduler(cfg, gen, telemetry, releaser);

        long period60 = 1_000_000_000L / 60L;
        long period120 = 1_000_000_000L / 120L;
        int nextBuf = 0;
        long t0 = BASE_TIME_NS;
        scheduler.onDecodedFrame(gen, nextBuf++, t0 / 1_000L, t0);
        scheduler.onVsync(t0 + 4 * NS_PER_MS, t0 + 4 * NS_PER_MS);
        for (int f = 1; f <= 50; f++) {
            long nominalSlot = t0 + 4 * NS_PER_MS + f * period60;
            long earlyReady = nominalSlot - 20 * NS_PER_MS;
            scheduler.onDecodedFrame(gen, nextBuf++, earlyReady / 1_000L, earlyReady);
            long midVsync = nominalSlot - period120;
            scheduler.onVsync(midVsync, midVsync);
            scheduler.onVsync(nominalSlot, nominalSlot);
        }
        scheduler.clearLifecycle();
        Map<String, Object> snap = telemetry.takeWindowSnapshot();
        assertConservation(snap, "phase6d-recovery");
        assertTrue(asLong(playout(snap), "recoveryEvents") >= 1, "60@120 phase-step recovery triggered");
    }

    private static void test6_Phase6B_AdaptiveBufferAndPhase6E_RateFeedback() {
        PlayoutTelemetry telemetry = new PlayoutTelemetry();
        int gen = telemetry.beginSession(60, 120.0);
        MockReleaser releaser = new MockReleaser();
        FramePacingScheduler.Config cfg =
            FramePacingScheduler.Config.defaults(60, 120.0, 0L, false);
        FramePacingScheduler scheduler =
            new FramePacingScheduler(cfg, gen, telemetry, releaser);

        long initialBuf = scheduler.effectiveTargetBufferNs();
        long t = BASE_TIME_NS;
        scheduler.onDecodedFrame(gen, 0, t / 1_000L, t);
        scheduler.onVsync(t + 4 * NS_PER_MS, t + 4 * NS_PER_MS);
        scheduler.onVsync(t + 4 * NS_PER_MS + 16_666_667L, t + 4 * NS_PER_MS + 16_666_667L);
        assertTrue(scheduler.effectiveTargetBufferNs() > initialBuf, "adaptive buffer grows on underflow");

        long skewedPeriod = Math.round((1_000_000_000.0 / 120.0) / 1.0004);
        long vt = BASE_TIME_NS + 100 * NS_PER_MS;
        for (int i = 0; i < 160; i++) {
            telemetry.onVsyncCallback(gen, vt, 8_333_333L);
            vt += skewedPeriod;
        }
        for (int i = 1; i <= 30; i++) {
            long ready = vt + i * 16_666_667L;
            long own = telemetry.acquireOutputOwnership(gen, ready / 1_000L, ready);
            telemetry.onFrameReleasedToSurface(
                gen, own, ready / 1_000L, ready, ready + 7_000_000L, 12_000L
            );
        }
        Map<String, Object> snap = telemetry.takeWindowSnapshot();
        Map<String, Object> p = playout(snap);
        assertTrue(asDouble(p, "recommendedRatePpm") > 100.0, "crystal skew feedforward positive ppm");
        assertEq(gen, asLong(p, "feedbackEpoch"), "feedbackEpoch");
        assertEq(1, asLong(p, "feedbackSeq"), "feedbackSeq");
        scheduler.clearLifecycle();
    }

    private static void test7_MultiThreadedSnapshotConservation() throws Exception {
        PlayoutTelemetry telemetry = new PlayoutTelemetry();
        int gen = telemetry.beginSession(144, 144.0);
        MockReleaser releaser = new MockReleaser();
        FramePacingScheduler.Config cfg =
            FramePacingScheduler.Config.defaults(144, 144.0, 0L, false);
        FramePacingScheduler scheduler =
            new FramePacingScheduler(cfg, gen, telemetry, releaser);

        AtomicBoolean done = new AtomicBoolean(false);
        AtomicReference<Throwable> error = new AtomicReference<>();
        CountDownLatch started = new CountDownLatch(1);
        Thread reader = new Thread(() -> {
            started.countDown();
            while (!done.get()) {
                try {
                    Map<String, Object> snap = telemetry.takeWindowSnapshot();
                    assertConservation(snap, "mt-snap");
                    Thread.yield();
                } catch (Throwable t) {
                    error.compareAndSet(null, t);
                    return;
                }
            }
        });
        reader.start();
        started.await();

        long period = 1_000_000_000L / 144L;
        for (int i = 0; i < 600; i++) {
            long ready = BASE_TIME_NS + i * period;
            scheduler.onDecodedFrame(gen, i, ready / 1_000L, ready);
            scheduler.onVsync(ready + 4 * NS_PER_MS, ready + 4 * NS_PER_MS);
        }
        scheduler.clearLifecycle();
        done.set(true);
        reader.join(2_000);
        if (error.get() != null) {
            throw new AssertionError("Concurrent snapshot failed", error.get());
        }
        assertConservation(telemetry.takeWindowSnapshot(), "mt-final");
        releaser.assertExactOnce(600);
    }

    public static void main(String[] args) throws Exception {
        test1_DefaultsCap3AndLowLatencyCap2();
        test2_Steady60At120And144At144();
        test3_IdlePauseRebufferAndLifecycleDiscard();
        test4_OverflowAgeAndReleaseFailureAccounting();
        test5_Phase6D_60At120PhaseStepRecovery();
        test6_Phase6B_AdaptiveBufferAndPhase6E_RateFeedback();
        test7_MultiThreadedSnapshotConservation();
        System.out.println("ALL 7 FRAME PACING SCHEDULER UNIT TESTS PASSED.");
    }
}
