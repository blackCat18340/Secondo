package com.screenbridge.client;

import android.util.Log;

import com.screenbridge.client.protocol.PacketWriter;

import java.io.IOException;
import java.util.ArrayDeque;

/**
 * A background thread that drains queued payloads to one packet type.
 * Senders keep their own framing and their own rule for dropping stale
 * frames; the queue, the worker thread, and the shutdown handshake live
 * here so the concurrency exists in exactly one place.
 */
abstract class FrameQueueWriter implements AutoCloseable {
    protected final Object queueGate = new Object();
    protected final ArrayDeque<PendingFrame> queue = new ArrayDeque<>();

    private final PacketWriter writer;
    private final short packetType;
    private final Runnable transportFailure;
    private final Thread writerThread;

    protected volatile boolean closed;

    FrameQueueWriter(
        PacketWriter writer,
        short packetType,
        Runnable transportFailure,
        String threadName,
        int threadPriority
    ) {
        this.writer = writer;
        this.packetType = packetType;
        this.transportFailure = transportFailure;
        writerThread = new Thread(this::writeLoop, threadName);
        writerThread.setPriority(threadPriority);
        writerThread.start();
    }

    /**
     * Drops whatever the subclass considers stale so a slow link cannot let
     * the queue grow without bound. Called while holding the queue gate.
     */
    protected abstract void trimQueue(PendingFrame incoming);

    protected final void enqueue(PendingFrame frame) {
        synchronized (queueGate) {
            if (closed) {
                return;
            }
            trimQueue(frame);
            queue.addLast(frame);
            queueGate.notifyAll();
        }
    }

    /**
     * Stops the writer thread and discards anything still queued. Subclasses
     * override to release their own state first, then call this.
     */
    @Override
    public void close() {
        synchronized (queueGate) {
            queue.clear();
            queueGate.notifyAll();
        }
        writerThread.interrupt();
    }

    private void writeLoop() {
        try {
            while (true) {
                PendingFrame frame;
                synchronized (queueGate) {
                    while (queue.isEmpty() && !closed) {
                        queueGate.wait();
                    }
                    if (closed) {
                        return;
                    }
                    frame = queue.removeFirst();
                }
                writer.write(packetType, 0, frame.payload);
            }
        } catch (InterruptedException ignored) {
            Thread.currentThread().interrupt();
        } catch (IOException error) {
            if (!closed) {
                Log.e(
                    "ScreenBridge",
                    "Transport writer failed on "
                        + Thread.currentThread().getName(),
                    error
                );
                transportFailure.run();
            }
        }
    }

    /** A payload waiting to go out, and whether it is a droppable move. */
    protected static final class PendingFrame {
        final byte[] payload;
        final boolean motion;

        PendingFrame(byte[] payload, boolean motion) {
            this.payload = payload;
            this.motion = motion;
        }
    }
}
