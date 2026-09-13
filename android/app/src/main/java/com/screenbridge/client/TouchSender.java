package com.screenbridge.client;

import android.view.MotionEvent;

import com.screenbridge.client.protocol.PacketWriter;
import com.screenbridge.client.protocol.Protocol;

import java.nio.ByteBuffer;
import java.nio.ByteOrder;

final class TouchSender extends FrameQueueWriter {
    private static final byte ACTION_DOWN = 0;
    private static final byte ACTION_MOVE = 1;
    private static final byte ACTION_UP = 2;
    private static final byte ACTION_CANCEL = 3;
    private static final byte NO_CONTACT = (byte) 0xFF;
    private static final int MAXIMUM_CONTACTS = 10;
    private static final int HEADER_SIZE = 4;
    private static final int CONTACT_SIZE = 8;

    private volatile boolean enabled;

    TouchSender(PacketWriter writer, Runnable transportFailure) {
        super(
            writer,
            Protocol.TOUCH_FRAME,
            transportFailure,
            "ScreenBridge-Touch",
            Thread.NORM_PRIORITY
        );
    }

    void setEnabled(boolean value) {
        if (enabled && !value) {
            cancel();
        }
        enabled = value;
    }

    boolean send(MotionEvent event, int viewWidth, int viewHeight) {
        if (!enabled || closed || viewWidth <= 1 || viewHeight <= 1) {
            return false;
        }

        int pointerCount = event.getPointerCount();
        if (pointerCount < 1) {
            return true;
        }
        if (pointerCount > MAXIMUM_CONTACTS) {
            cancel();
            return true;
        }

        int maskedAction = event.getActionMasked();
        byte action;
        byte changedContactId = NO_CONTACT;
        switch (maskedAction) {
            case MotionEvent.ACTION_DOWN:
            case MotionEvent.ACTION_POINTER_DOWN:
                action = ACTION_DOWN;
                changedContactId = contactId(
                    event.getPointerId(event.getActionIndex())
                );
                break;
            case MotionEvent.ACTION_MOVE:
                action = ACTION_MOVE;
                break;
            case MotionEvent.ACTION_UP:
            case MotionEvent.ACTION_POINTER_UP:
                action = ACTION_UP;
                changedContactId = contactId(
                    event.getPointerId(event.getActionIndex())
                );
                break;
            case MotionEvent.ACTION_CANCEL:
                action = ACTION_CANCEL;
                break;
            default:
                return true;
        }

        ByteBuffer payload = ByteBuffer
            .allocate(HEADER_SIZE + pointerCount * CONTACT_SIZE)
            .order(ByteOrder.LITTLE_ENDIAN);
        payload.put(action);
        payload.put(changedContactId);
        payload.putShort((short) pointerCount);
        for (int index = 0; index < pointerCount; index++) {
            payload.put(contactId(event.getPointerId(index)));
            payload.put((byte) 0);
            payload.putShort(normalizeCoordinate(
                event.getX(index),
                viewWidth
            ));
            payload.putShort(normalizeCoordinate(
                event.getY(index),
                viewHeight
            ));
            payload.putShort(normalizePressure(event.getPressure(index)));
        }
        enqueue(new PendingFrame(payload.array(), action == ACTION_MOVE));
        return true;
    }

    void cancel() {
        if (!enabled || closed) {
            return;
        }
        ByteBuffer payload = ByteBuffer
            .allocate(HEADER_SIZE)
            .order(ByteOrder.LITTLE_ENDIAN);
        payload.put(ACTION_CANCEL);
        payload.put(NO_CONTACT);
        payload.putShort((short) 0);
        enqueue(new PendingFrame(payload.array(), false));
    }

    @Override
    protected void trimQueue(PendingFrame incoming) {
        PendingFrame last = queue.peekLast();
        if (incoming.motion && last != null && last.motion) {
            queue.removeLast();
        }
    }

    private static byte contactId(int pointerId) {
        return (byte) Math.max(0, Math.min(254, pointerId));
    }

    private static short normalizeCoordinate(float coordinate, int size) {
        double normalized = Math.max(
            0.0,
            Math.min(1.0, coordinate / (double) (size - 1))
        );
        return (short) Math.round(normalized * 65535.0);
    }

    private static short normalizePressure(float pressure) {
        double normalized = Math.max(0.0, Math.min(1.0, pressure));
        return (short) Math.round(normalized * 1024.0);
    }

    @Override
    public void close() {
        synchronized (queueGate) {
            if (closed) {
                return;
            }
            closed = true;
            enabled = false;
        }
        super.close();
    }
}
