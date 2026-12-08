package com.secondo.client;

import android.media.MediaCodec;
import android.media.MediaFormat;
import android.os.Handler;
import android.os.HandlerThread;
import android.os.Process;
import android.view.Choreographer;
import android.view.Surface;

import org.json.JSONObject;

import java.nio.ByteBuffer;
import java.util.ArrayDeque;
import java.util.Deque;
import java.util.Map;
import java.util.concurrent.atomic.AtomicBoolean;

public final class VideoDecoder implements AutoCloseable {
    private static final int MAX_QUEUED_FRAMES = 1;
    private static final int MAX_INPUT_SIZE = 4 * 1024 * 1024;
    private static final long OUTPUT_DEQUEUE_TIMEOUT_US = 250_000L;

    private final Surface surface;
    private final long appVsyncOffsetNanos;
    private final PlayoutTelemetry telemetry = new PlayoutTelemetry();
    private volatile int activeSessionGen;
    private volatile String decoderName = "";
    private volatile CpuTopologyScheduler.SessionAffinityScope sessionAffinityScope;

    private final Object gate = new Object();
    private final Deque<WorkItem> work = new ArrayDeque<>();
    private final Thread worker;
    private volatile boolean closed;
    private OutputRenderer outputRenderer;
    private long lastInputTimestampUs;
    private int queuedFrames;

    public VideoDecoder(Surface surface, long appVsyncOffsetNanos) {
        this.surface = surface;
        this.appVsyncOffsetNanos = Math.max(0L, appVsyncOffsetNanos);
        worker = new Thread(this::run, "Secondo-MediaCodec");
        worker.setPriority(Thread.MAX_PRIORITY);
        worker.start();
    }

    public void configure(JSONObject config) {
        synchronized (gate) {
            releaseQueuedFramesLocked();
            lastInputTimestampUs = 0;
            work.addFirst(WorkItem.config(config));
            gate.notifyAll();
        }
    }

    public Map<String, Object> takeTelemetrySnapshot() {
        Map<String, Object> snapshot = telemetry.takeWindowSnapshot();
        snapshot.put("decoderName", decoderName);
        return snapshot;
    }

    public boolean offerFrame(
        byte[] data,
        int length,
        long timestampUs,
        int flags,
        long sourceFrameId,
        long clientRxCompleteNs,
        Runnable releaseBuffer
    ) {
        synchronized (gate) {
            if (closed) {
                return false;
            }

            while (!closed && queuedFrames >= MAX_QUEUED_FRAMES) {
                try {
                    gate.wait();
                } catch (InterruptedException interrupted) {
                    Thread.currentThread().interrupt();
                    return false;
                }
            }
            if (closed) {
                return false;
            }

            long enqueueNs = System.nanoTime();
            long rxNs = clientRxCompleteNs > 0L ? clientRxCompleteNs : enqueueNs;
            long localTimestampUs = nextMonotonicPtsUsLocked(enqueueNs);
            int gen = activeSessionGen;
            if (gen > 0) {
                telemetry.onFrameEnqueued(gen, localTimestampUs, sourceFrameId, rxNs, enqueueNs);
            }
            work.addLast(WorkItem.frame(
                new EncodedFrame(
                    data,
                    length,
                    localTimestampUs,
                    sourceFrameId,
                    rxNs,
                    enqueueNs,
                    gen,
                    flags,
                    releaseBuffer
                )
            ));
            queuedFrames++;
            gate.notifyAll();
            return true;
        }
    }

    private long nextMonotonicPtsUsLocked(long enqueueNs) {
        long localTimestampUs = enqueueNs / 1_000L;
        if (localTimestampUs <= lastInputTimestampUs) {
            localTimestampUs = lastInputTimestampUs + 1;
        }
        lastInputTimestampUs = localTimestampUs;
        return localTimestampUs;
    }

    private void run() {
        MediaCodec codec = null;
        try {
            while (true) {
                WorkItem item;
                synchronized (gate) {
                    while (work.isEmpty() && !closed) {
                        gate.wait();
                    }
                    if (closed) {
                        return;
                    }
                    item = work.removeFirst();
                    if (item.frame != null) {
                        queuedFrames--;
                        gate.notifyAll();
                    }
                }

                if (item.config != null) {
                    codec = release(codec);
                    codec = createCodec(item.config);
                } else if (item.frame != null) {
                    try {
                        if (codec != null) {
                            decode(codec, item.frame);
                        }
                    } finally {
                        if (item.frame.releaseBuffer != null) {
                            item.frame.releaseBuffer.run();
                        }
                    }
                }
            }
        } catch (InterruptedException interrupted) {
            Thread.currentThread().interrupt();
        } catch (Exception ignored) {
        } finally {
            synchronized (gate) {
                closed = true;
                releaseQueuedFramesLocked();
                gate.notifyAll();
            }
            release(codec);
        }
    }

    private MediaCodec createCodec(JSONObject config) throws Exception {
        String mime = config.getString("mime");
        int width = config.getInt("width");
        int height = config.getInt("height");
        int fps = Math.max(1, config.optInt("fps", 120));
        double displayHz = config.optDouble("displayRefreshRate", fps);
        if (Double.isNaN(displayHz) || displayHz <= 0.0) {
            displayHz = fps;
        }
        boolean lowLatencyMode = config.optBoolean("lowLatencyMode", false);
        FramePacingScheduler.Config schedulerConfig = FramePacingScheduler.Config.defaults(
            fps,
            displayHz,
            appVsyncOffsetNanos,
            lowLatencyMode
        );

        int sessionGen = telemetry.beginSession(fps, displayHz);
        activeSessionGen = sessionGen;

        CpuTopologyScheduler.Topology topo = CpuTopologyScheduler.discoverTopology();
        int effectiveMask = CpuTopologyScheduler.resolveDecoderMask(topo);
        CpuTopologyScheduler.SessionAffinityScope affinityScope =
            new CpuTopologyScheduler.SessionAffinityScope();
        sessionAffinityScope = affinityScope;

        String selected = DecoderCapabilityProbe.selectHardwareDecoder(mime, width, height, fps);

        MediaFormat format = MediaFormat.createVideoFormat(mime, width, height);
        format.setInteger(MediaFormat.KEY_LOW_LATENCY, 1);
        format.setInteger(MediaFormat.KEY_PRIORITY, 0);
        format.setFloat(MediaFormat.KEY_OPERATING_RATE, (float) Short.MAX_VALUE);
        format.setInteger(MediaFormat.KEY_FRAME_RATE, fps);
        format.setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, MAX_INPUT_SIZE);
        format.setInteger("vdec-lowlatency", 1);

        MediaCodec result = selected != null
            ? MediaCodec.createByCodecName(selected)
            : MediaCodec.createDecoderByType(mime);
        decoderName = result.getName();
        try {
            result.configure(format, surface, null, 0);
            result.start();
        } catch (RuntimeException startError) {
            result.release();
            throw startError;
        }

        if (effectiveMask > 0) {
            affinityScope.applyCurrentThread(
                "Secondo-MediaCodec",
                effectiveMask,
                Process.THREAD_PRIORITY_URGENT_DISPLAY
            );
            CpuTopologyScheduler.enforceCodecThreads(
                affinityScope, effectiveMask, CpuTopologyScheduler.NICE_UNSET
            );
        }

        OutputRenderer renderer = new OutputRenderer(
            result,
            schedulerConfig,
            sessionGen,
            effectiveMask,
            affinityScope
        );
        outputRenderer = renderer;
        renderer.start();
        return result;
    }

    private void decode(MediaCodec codec, EncodedFrame frame) {
        try {
            int inputIndex = -1;
            while (!closed && inputIndex < 0) {
                inputIndex = codec.dequeueInputBuffer(5_000);
            }
            if (inputIndex < 0) {
                return;
            }
            ByteBuffer input = codec.getInputBuffer(inputIndex);
            if (input == null || input.capacity() < frame.length) {
                throw new IllegalStateException(
                    "Access unit exceeds decoder input buffer: " + frame.length
                );
            }
            input.clear();
            input.put(frame.data, 0, frame.length);

            int gen = activeSessionGen;
            if (frame.enqueuedGen != gen && gen > 0) {
                telemetry.onFrameEnqueued(
                    gen,
                    frame.timestampUs,
                    frame.sourceFrameId,
                    frame.clientRxCompleteNs,
                    frame.enqueueNs
                );
            }
            telemetry.onDecoderInputQueued(gen, frame.timestampUs, System.nanoTime());

            int codecFlags = (frame.flags & 1) != 0 ? MediaCodec.BUFFER_FLAG_KEY_FRAME : 0;
            codec.queueInputBuffer(inputIndex, 0, frame.length, frame.timestampUs, codecFlags);
        } catch (MediaCodec.CodecException ignored) {
        }
    }

    private MediaCodec release(MediaCodec codec) {
        OutputRenderer renderer = outputRenderer;
        outputRenderer = null;
        if (renderer != null) {
            renderer.stop();
        }
        if (codec != null) {
            try {
                codec.stop();
            } catch (RuntimeException ignored) {
            }
            codec.release();
        }
        CpuTopologyScheduler.SessionAffinityScope scope = sessionAffinityScope;
        sessionAffinityScope = null;
        if (scope != null) {
            scope.restoreAll();
        }
        return null;
    }

    @Override
    public void close() {
        synchronized (gate) {
            closed = true;
            releaseQueuedFramesLocked();
            gate.notifyAll();
        }
        try {
            worker.join(1_000);
        } catch (InterruptedException interrupted) {
            Thread.currentThread().interrupt();
        }
    }

    private void releaseQueuedFramesLocked() {
        for (WorkItem item : work) {
            if (item.frame != null && item.frame.releaseBuffer != null) {
                item.frame.releaseBuffer.run();
            }
        }
        work.clear();
        queuedFrames = 0;
    }

    private final class OutputRenderer {
        private final MediaCodec codec;
        private final int sessionGen;
        private final int cpuAffinityMask;
        private final CpuTopologyScheduler.SessionAffinityScope affinityScope;
        private final Thread thread;
        private final Choreographer.FrameCallback frameCallback = this::doFrame;
        private final AtomicBoolean vsyncArmed = new AtomicBoolean(false);
        private final Runnable postFrameCallbackTask = this::postFrameCallback;
        private final FramePacingScheduler scheduler;
        private HandlerThread choreographerThread;
        private Handler choreographerHandler;
        private volatile boolean stopping;
        private boolean frameCallbackPosted;

        OutputRenderer(
            MediaCodec codec,
            FramePacingScheduler.Config schedulerConfig,
            int sessionGen,
            int cpuAffinityMask,
            CpuTopologyScheduler.SessionAffinityScope affinityScope
        ) {
            this.codec = codec;
            this.sessionGen = sessionGen;
            this.cpuAffinityMask = cpuAffinityMask;
            this.affinityScope = affinityScope;
            this.scheduler = new FramePacingScheduler(
                schedulerConfig,
                sessionGen,
                telemetry,
                new FramePacingScheduler.BufferReleaser() {
                    @Override
                    public boolean releaseBuffer(
                        int bufferIndex,
                        boolean render,
                        long renderTimestampNs
                    ) {
                        try {
                            if (!render) {
                                codec.releaseOutputBuffer(bufferIndex, false);
                            } else {
                                codec.releaseOutputBuffer(bufferIndex, renderTimestampNs);
                            }
                            return true;
                        } catch (IllegalStateException ignored) {
                            return false;
                        }
                    }

                    @Override
                    public void scheduleVsync() {
                        scheduleFrameCallback();
                    }
                }
            );
            this.thread = new Thread(this::run, "Secondo-Renderer");
            this.thread.setPriority(Thread.MAX_PRIORITY);
        }

        void start() {
            choreographerThread = new HandlerThread(
                "Secondo-VSync",
                Process.THREAD_PRIORITY_URGENT_DISPLAY
            );
            choreographerThread.start();
            choreographerHandler = new Handler(choreographerThread.getLooper());
            if (cpuAffinityMask > 0 && affinityScope != null) {
                int mask = cpuAffinityMask;
                choreographerHandler.post(() -> affinityScope.applyCurrentThread(
                    "Secondo-VSync", mask, Process.THREAD_PRIORITY_URGENT_DISPLAY
                ));
            }
            thread.start();
        }

        void stop() {
            stopping = true;
            thread.interrupt();
            try {
                thread.join(500);
            } catch (InterruptedException interrupted) {
                Thread.currentThread().interrupt();
            }

            Handler handler = choreographerHandler;
            HandlerThread handlerThread = choreographerThread;
            if (handler != null && handlerThread != null) {
                handler.post(() -> {
                    Choreographer.getInstance().removeFrameCallback(frameCallback);
                    frameCallbackPosted = false;
                    vsyncArmed.set(false);
                    handlerThread.quitSafely();
                });
                try {
                    handlerThread.join(500);
                } catch (InterruptedException interrupted) {
                    Thread.currentThread().interrupt();
                }
                if (handlerThread.isAlive()) {
                    handlerThread.quit();
                }
            }

            scheduler.clearLifecycle();
        }

        private void doFrame(long frameTimeNanos) {
            if (stopping || closed) {
                frameCallbackPosted = false;
                vsyncArmed.set(false);
                return;
            }
            telemetry.onVsyncCallback(sessionGen, frameTimeNanos, scheduler.displayPeriodNs());

            boolean preArmed = scheduler.shouldKeepVsyncArmed();
            if (preArmed) {
                frameCallbackPosted = true;
                vsyncArmed.set(true);
                Choreographer.getInstance().postFrameCallback(frameCallback);
            } else {
                frameCallbackPosted = false;
                vsyncArmed.set(false);
            }

            scheduler.onVsync(frameTimeNanos, System.nanoTime());

            if (preArmed && !scheduler.shouldKeepVsyncArmed()) {
                Choreographer.getInstance().removeFrameCallback(frameCallback);
                frameCallbackPosted = false;
                vsyncArmed.set(false);
                telemetry.resetVsyncTracking();
            } else if (!preArmed && scheduler.shouldKeepVsyncArmed()) {
                frameCallbackPosted = true;
                vsyncArmed.set(true);
                Choreographer.getInstance().postFrameCallback(frameCallback);
            }
        }

        private void scheduleFrameCallback() {
            Handler handler = choreographerHandler;
            if (handler == null || stopping || closed) {
                return;
            }
            if (!vsyncArmed.compareAndSet(false, true)) {
                return;
            }
            handler.post(postFrameCallbackTask);
        }

        private void postFrameCallback() {
            if (stopping || closed) {
                vsyncArmed.set(false);
                return;
            }
            if (frameCallbackPosted) {
                return;
            }
            frameCallbackPosted = true;
            Choreographer.getInstance().postFrameCallback(frameCallback);
        }

        private void run() {
            if (cpuAffinityMask > 0 && affinityScope != null) {
                affinityScope.applyCurrentThread(
                    "Secondo-Renderer", cpuAffinityMask, Process.THREAD_PRIORITY_URGENT_DISPLAY
                );
            }
            MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();
            while (!stopping && !closed) {
                try {
                    int outputIndex = codec.dequeueOutputBuffer(info, OUTPUT_DEQUEUE_TIMEOUT_US);
                    if (outputIndex < 0) {
                        continue;
                    }
                    scheduler.onDecodedFrame(
                        sessionGen,
                        outputIndex,
                        info.presentationTimeUs,
                        System.nanoTime()
                    );
                } catch (MediaCodec.CodecException ignored) {
                    return;
                } catch (IllegalStateException ignored) {
                    return;
                }
            }
        }
    }

    private static final class EncodedFrame {
        final byte[] data;
        final int length;
        final long timestampUs;
        final long sourceFrameId;
        final long clientRxCompleteNs;
        final long enqueueNs;
        final int enqueuedGen;
        final int flags;
        final Runnable releaseBuffer;

        EncodedFrame(
            byte[] data,
            int length,
            long timestampUs,
            long sourceFrameId,
            long clientRxCompleteNs,
            long enqueueNs,
            int enqueuedGen,
            int flags,
            Runnable releaseBuffer
        ) {
            this.data = data;
            this.length = length;
            this.timestampUs = timestampUs;
            this.sourceFrameId = sourceFrameId;
            this.clientRxCompleteNs = clientRxCompleteNs;
            this.enqueueNs = enqueueNs;
            this.enqueuedGen = enqueuedGen;
            this.flags = flags;
            this.releaseBuffer = releaseBuffer;
        }
    }

    private static final class WorkItem {
        final JSONObject config;
        final EncodedFrame frame;

        private WorkItem(JSONObject config, EncodedFrame frame) {
            this.config = config;
            this.frame = frame;
        }

        static WorkItem config(JSONObject config) {
            return new WorkItem(config, null);
        }

        static WorkItem frame(EncodedFrame frame) {
            return new WorkItem(null, frame);
        }
    }
}
