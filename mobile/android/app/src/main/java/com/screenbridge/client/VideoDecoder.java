package com.screenbridge.client;

import android.media.MediaCodec;
import android.media.MediaCodecInfo;
import android.media.MediaCodecList;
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
import java.util.Locale;
import java.util.concurrent.ArrayBlockingQueue;

public final class VideoDecoder implements AutoCloseable {
    private static final int MAX_QUEUED_FRAMES = 1;
    private static final int MAX_INPUT_SIZE = 4 * 1024 * 1024;
    private static final long OUTPUT_DEQUEUE_TIMEOUT_US = 250_000L;

    private final Surface surface;
    private final long appVsyncOffsetNanos;
    // Latest decode-to-display time, written by the renderer thread and read
    // by whoever builds transport feedback. Zero until a frame is shown.
    private volatile long presentLatencyUs;
    private volatile long decodeLatencyUs;
    // How much of the decode latency is spent before MediaCodec is even
    // handed the access unit: waiting behind the previous frame and waiting
    // for a free input buffer. Without this split, a slow decoder and a
    // decoder we are feeding late look exactly the same from the host.
    private volatile long inputLatencyUs;
    private volatile String decoderName = "";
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
        worker = new Thread(this::run, "ScreenBridge-MediaCodec");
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

    /**
     * Microseconds from handing an encoded frame to MediaCodec to the refresh
     * that displayed it. Zero when nothing has been shown yet.
     */
    public long presentLatencyUs() {
        return presentLatencyUs;
    }

    /**
     * The MediaCodec share of {@link #presentLatencyUs()}. Whatever is left
     * over is the output queue plus the wait for a refresh.
     */
    public long decodeLatencyUs() {
        return decodeLatencyUs;
    }

    /**
     * The share of {@link #decodeLatencyUs()} that is this app's own queue
     * and the wait for an input buffer. The hardware's own share is the
     * difference between the two.
     */
    public long inputLatencyUs() {
        return inputLatencyUs;
    }

    /** Which decoder MediaCodec actually gave us, which nothing else says. */
    public String decoderName() {
        return decoderName;
    }

    public boolean offerFrame(
        byte[] data,
        int length,
        long timestampUs,
        int flags,
        Runnable releaseBuffer
    ) {
        synchronized (gate) {
            if (closed) {
                return false;
            }

            // Inter frames depend on earlier encoded frames. Apply
            // backpressure instead of corrupting the prediction chain.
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

            // Match Moonlight: use the local enqueue time as the MediaCodec
            // PTS. Do not invent a fixed 120 Hz media clock or space bursty
            // transport arrivals into the future.
            long nowUs = System.nanoTime() / 1_000L;
            long localTimestampUs = nowUs;
            if (localTimestampUs <= lastInputTimestampUs) {
                localTimestampUs = lastInputTimestampUs + 1;
            }
            lastInputTimestampUs = localTimestampUs;
            work.addLast(WorkItem.frame(
                new EncodedFrame(
                    data,
                    length,
                    localTimestampUs,
                    flags,
                    releaseBuffer
                )
            ));
            queuedFrames++;
            gate.notifyAll();
            return true;
        }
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
                        item.frame.releaseBuffer.run();
                    }
                }
            }
        } catch (InterruptedException interrupted) {
            Thread.currentThread().interrupt();
        } catch (Exception ignored) {
        } finally {
            synchronized (gate) {
                releaseQueuedFramesLocked();
            }
            release(codec);
        }
    }

    private MediaCodec createCodec(JSONObject config) throws Exception {
        String mime = config.getString("mime");
        int width = config.getInt("width");
        int height = config.getInt("height");
        int fps = config.optInt("fps", 120);

        MediaFormat format = MediaFormat.createVideoFormat(mime, width, height);
        format.setInteger(MediaFormat.KEY_LOW_LATENCY, 1);
        format.setInteger(MediaFormat.KEY_PRIORITY, 0);
        // Keep the MediaTek decoder in its high-performance state even when
        // an adaptive stream temporarily selects less than 120 fps.
        // Moonlight requests the maximum operating rate so MediaTek never
        // power-throttles the decode pipeline at 2K/120.
        format.setFloat(MediaFormat.KEY_OPERATING_RATE, Short.MAX_VALUE);
        format.setInteger(MediaFormat.KEY_FRAME_RATE, fps);
        format.setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, MAX_INPUT_SIZE);
        // Moonlight enables this AOSP/MediaTek switch in addition to the
        // Android 11 low-latency key. It maps to MTK's LowLatencyDecode
        // decoder option on the Lenovo tablet's MediaTek SoC.
        format.setInteger("vdec-lowlatency", 1);

        String selected = selectLowLatencyDecoder(mime, width, height, fps);
        MediaCodec result = selected != null
            ? MediaCodec.createByCodecName(selected)
            : MediaCodec.createDecoderByType(mime);
        decoderName = result.getName();
        result.configure(format, surface, null, 0);
        result.start();
        outputRenderer = new OutputRenderer(result, fps);
        outputRenderer.start();
        return result;
    }

    private static String selectLowLatencyDecoder(
        String mime,
        int width,
        int height,
        int fps
    ) {
        String selected = null;
        int selectedScore = Integer.MIN_VALUE;
        MediaCodecInfo[] infos =
            new MediaCodecList(MediaCodecList.ALL_CODECS).getCodecInfos();
        for (MediaCodecInfo info : infos) {
            if (info.isEncoder() || !info.isHardwareAccelerated()) {
                continue;
            }
            for (String supportedType : info.getSupportedTypes()) {
                if (!supportedType.equalsIgnoreCase(mime)) {
                    continue;
                }
                try {
                    MediaCodecInfo.CodecCapabilities caps =
                        info.getCapabilitiesForType(supportedType);
                    MediaCodecInfo.VideoCapabilities video =
                        caps.getVideoCapabilities();
                    if (video == null) {
                        continue;
                    }

                    int score = 0;
                    boolean declaredRateSupported =
                        video.areSizeAndRateSupported(width, height, fps);
                    if (declaredRateSupported) {
                        score += 1000;
                    } else if (video.isSizeSupported(width, height)) {
                        score += 250;
                    }
                    String name =
                        info.getName().toLowerCase(Locale.ROOT);
                    if (caps.isFeatureSupported(
                        MediaCodecInfo.CodecCapabilities.FEATURE_LowLatency
                    )) {
                        score += 100;
                    }
                    if (name.contains("lowlatency")) {
                        score += 100;
                    }
                    if (name.startsWith("c2.")) {
                        score += 10;
                    }
                    if (score > selectedScore) {
                        selected = info.getName();
                        selectedScore = score;
                    }
                } catch (RuntimeException ignored) {
                }
            }
        }
        return selected;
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
                    "Access unit exceeds decoder input buffer: "
                        + frame.length
                );
            }
            input.clear();
            input.put(frame.data, 0, frame.length);
            int codecFlags = (frame.flags & 1) != 0
                ? MediaCodec.BUFFER_FLAG_KEY_FRAME
                : 0;
            inputLatencyUs =
                System.nanoTime() / 1_000L - frame.timestampUs;
            codec.queueInputBuffer(
                inputIndex,
                0,
                frame.length,
                frame.timestampUs,
                codecFlags
            );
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
            if (item.frame != null) {
                item.frame.releaseBuffer.run();
            }
        }
        work.clear();
        queuedFrames = 0;
    }

    private final class OutputRenderer {
        private static final int MAX_QUEUED_OUTPUT_FRAMES = 2;

        private final MediaCodec codec;
        private final int fps;
        private final ArrayBlockingQueue<DecodedFrame> outputBuffers =
            new ArrayBlockingQueue<>(MAX_QUEUED_OUTPUT_FRAMES);
        private final Thread thread;
        private final Choreographer.FrameCallback frameCallback =
            this::doFrame;
        private HandlerThread choreographerThread;
        private Handler choreographerHandler;
        private volatile boolean stopping;
        private boolean frameCallbackPosted;
        private long lastRenderedFrameTimeNanos;

        OutputRenderer(MediaCodec codec, int fps) {
            this.codec = codec;
            this.fps = Math.max(1, fps);
            thread = new Thread(this::run, "ScreenBridge-Renderer");
            thread.setPriority(Thread.MAX_PRIORITY);
        }

        void start() {
            choreographerThread = new HandlerThread(
                "ScreenBridge-VSync",
                Process.THREAD_PRIORITY_DISPLAY
            );
            choreographerThread.start();
            choreographerHandler =
                new Handler(choreographerThread.getLooper());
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
                    Choreographer.getInstance()
                        .removeFrameCallback(frameCallback);
                    frameCallbackPosted = false;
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

            DecodedFrame decoded;
            while ((decoded = outputBuffers.poll()) != null) {
                try {
                    codec.releaseOutputBuffer(decoded.index, false);
                } catch (IllegalStateException ignored) {
                }
            }
        }

        private void doFrame(long frameTimeNanos) {
            frameCallbackPosted = false;
            if (stopping || closed) {
                return;
            }

            long renderTimeNanos = Math.max(
                0L,
                frameTimeNanos - appVsyncOffsetNanos
            );
            long actualFrameDelta =
                renderTimeNanos - lastRenderedFrameTimeNanos;
            long expectedFrameDelta = 800_000_000L / fps;
            if (lastRenderedFrameTimeNanos == 0L
                || actualFrameDelta >= expectedFrameDelta) {
                DecodedFrame decoded = outputBuffers.poll();
                if (decoded != null) {
                    try {
                        codec.releaseOutputBuffer(
                            decoded.index,
                            renderTimeNanos
                        );
                        lastRenderedFrameTimeNanos = renderTimeNanos;
                        // offerFrame stamps the PTS with nanoTime at enqueue,
                        // so this is decode + output queue + vsync wait: the
                        // part of the pipeline the transport metrics cannot
                        // see. Measured against the callback's own vsync
                        // rather than renderTimeNanos, because subtracting
                        // appVsyncOffsetNanos would report the frame as
                        // arriving before the refresh that shows it.
                        presentLatencyUs =
                            frameTimeNanos / 1_000L
                                - decoded.presentationTimeUs;
                        // Split out so the queue-and-vsync share is just
                        // present minus decode. Without it there is no way
                        // to tell a slow decoder from a deep output queue.
                        decodeLatencyUs =
                            decoded.decodeCompleteUs
                                - decoded.presentationTimeUs;
                    } catch (IllegalStateException ignored) {
                        return;
                    }
                }
            }

            if (!outputBuffers.isEmpty()) {
                postFrameCallback();
            }
        }

        private void scheduleFrameCallback() {
            Handler handler = choreographerHandler;
            if (handler == null || stopping || closed) {
                return;
            }
            handler.post(this::postFrameCallback);
        }

        private void postFrameCallback() {
            if (stopping || closed || frameCallbackPosted) {
                return;
            }
            frameCallbackPosted = true;
            Choreographer.getInstance().postFrameCallback(frameCallback);
        }

        private void run() {
            MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();
            while (!stopping && !closed) {
                try {
                    int outputIndex = codec.dequeueOutputBuffer(
                        info,
                        OUTPUT_DEQUEUE_TIMEOUT_US
                    );
                    if (outputIndex >= 0) {
                        // Match Moonlight's balanced pacing path. Keep at most
                        // two decoded frames so one frame can absorb USB and
                        // decoder jitter, while the producer drops the oldest
                        // stale output before it can build latency.
                        if (outputBuffers.remainingCapacity() == 0) {
                            DecodedFrame stale = outputBuffers.poll();
                            if (stale != null) {
                                codec.releaseOutputBuffer(stale.index, false);
                            }
                        }
                        DecodedFrame decoded = new DecodedFrame(
                            outputIndex,
                            info.presentationTimeUs,
                            System.nanoTime() / 1_000L
                        );
                        if (!outputBuffers.offer(decoded)) {
                            codec.releaseOutputBuffer(outputIndex, false);
                        } else {
                            scheduleFrameCallback();
                        }
                    }
                } catch (MediaCodec.CodecException ignored) {
                    return;
                } catch (IllegalStateException ignored) {
                    return;
                }
            }
        }
    }

    private static final class DecodedFrame {
        final int index;
        final long presentationTimeUs;
        final long decodeCompleteUs;

        DecodedFrame(
            int index,
            long presentationTimeUs,
            long decodeCompleteUs
        ) {
            this.index = index;
            this.presentationTimeUs = presentationTimeUs;
            this.decodeCompleteUs = decodeCompleteUs;
        }
    }

    private static final class EncodedFrame {
        final byte[] data;
        final int length;
        final long timestampUs;
        final int flags;
        final Runnable releaseBuffer;

        EncodedFrame(
            byte[] data,
            int length,
            long timestampUs,
            int flags,
            Runnable releaseBuffer
        ) {
            this.data = data;
            this.length = length;
            this.timestampUs = timestampUs;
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
