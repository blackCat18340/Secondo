package com.screenbridge.client;

import android.content.Context;
import android.util.SparseIntArray;
import android.util.DisplayMetrics;
import android.view.InputDevice;
import android.view.MotionEvent;

import com.screenbridge.client.protocol.PacketWriter;
import com.screenbridge.client.protocol.Protocol;

import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.util.ArrayDeque;
import java.util.Iterator;

final class TouchpadContactSender implements AutoCloseable {
    private static final byte ACTION_DOWN = 0;
    private static final byte ACTION_MOVE = 1;
    private static final byte ACTION_UP = 2;
    private static final byte ACTION_CANCEL = 3;
    private static final byte NO_CONTACT = (byte) 0xFF;
    private static final int MAXIMUM_CONTACTS = 5;
    private static final int HEADER_SIZE = 6;
    private static final int CONTACT_SIZE = 10;
    private static final int MAXIMUM_QUEUED_FRAMES = 256;
    private static final float VIRTUAL_WIDTH = 630f;
    private static final float VIRTUAL_HEIGHT = 450f;

    private final PacketWriter writer;
    private final Runnable transportFailure;
    private final Object queueGate = new Object();
    private final Object contactGate = new Object();
    private final ArrayDeque<PendingFrame> queue = new ArrayDeque<>();
    private final SparseIntArray pointerSlots = new SparseIntArray();
    private final boolean[] usedSlots = new boolean[MAXIMUM_CONTACTS];
    private final Thread writerThread;
    private final float displayHorizontalPpi;
    private final float displayVerticalPpi;

    private volatile boolean enabled;
    private volatile boolean closed;

    TouchpadContactSender(
        Context context,
        PacketWriter writer,
        Runnable transportFailure
    ) {
        this.writer = writer;
        this.transportFailure = transportFailure;
        DisplayMetrics metrics =
            context.getResources().getDisplayMetrics();
        displayHorizontalPpi = usablePixelsPerInch(metrics.xdpi)
            ? metrics.xdpi
            : 0f;
        displayVerticalPpi = usablePixelsPerInch(metrics.ydpi)
            ? metrics.ydpi
            : 0f;
        writerThread = new Thread(
            this::writeLoop,
            "ScreenBridge-TouchpadContacts"
        );
        writerThread.setPriority(Thread.MAX_PRIORITY);
        writerThread.start();
    }

    void setEnabled(boolean value) {
        synchronized (contactGate) {
            if (enabled && !value) {
                enqueueCancel();
                clearSlots();
            }
            enabled = value;
        }
    }

    boolean send(MotionEvent event, int viewWidth, int viewHeight) {
        synchronized (contactGate) {
            if (!enabled || closed || viewWidth <= 1 || viewHeight <= 1) {
                return false;
            }

            int maskedAction = event.getActionMasked();
            if (maskedAction == MotionEvent.ACTION_CANCEL) {
                enqueueCancel();
                clearSlots();
                return true;
            }
            if (event.getPointerCount() < 1
                || event.getPointerCount() > MAXIMUM_CONTACTS) {
                enqueueCancel();
                clearSlots();
                return true;
            }

            if (maskedAction == MotionEvent.ACTION_DOWN) {
                clearSlots();
            }

            int actionIndex = event.getActionIndex();
            int changedPointerId = -1;
            byte action;
            switch (maskedAction) {
                case MotionEvent.ACTION_DOWN:
                case MotionEvent.ACTION_POINTER_DOWN:
                    action = ACTION_DOWN;
                    changedPointerId = event.getPointerId(actionIndex);
                    if (ensureSlot(changedPointerId) < 0) {
                        enqueueCancel();
                        clearSlots();
                        return true;
                    }
                    break;
                case MotionEvent.ACTION_MOVE:
                    action = ACTION_MOVE;
                    break;
                case MotionEvent.ACTION_UP:
                case MotionEvent.ACTION_POINTER_UP:
                    action = ACTION_UP;
                    changedPointerId = event.getPointerId(actionIndex);
                    break;
                default:
                    return true;
            }

            for (int index = 0; index < event.getPointerCount(); index++) {
                if (ensureSlot(event.getPointerId(index)) < 0) {
                    enqueueCancel();
                    clearSlots();
                    return true;
                }
            }

            if (action == ACTION_MOVE) {
                for (int history = 0;
                     history < event.getHistorySize();
                     history++) {
                    enqueueFrame(
                        event,
                        viewWidth,
                        viewHeight,
                        action,
                        NO_CONTACT,
                        history);
                }
            }

            byte changedContactId = changedPointerId < 0
                ? NO_CONTACT
                : (byte) pointerSlots.get(changedPointerId, -1);
            enqueueFrame(
                event,
                viewWidth,
                viewHeight,
                action,
                changedContactId,
                -1);

            if (action == ACTION_UP) {
                releaseSlot(changedPointerId);
            }
            return true;
        }
    }

    void cancel() {
        synchronized (contactGate) {
            if (!enabled || closed) {
                return;
            }
            enqueueCancel();
            clearSlots();
        }
    }

    private void enqueueFrame(
        MotionEvent event,
        int viewWidth,
        int viewHeight,
        byte action,
        byte changedContactId,
        int history
    ) {
        int pointerCount = event.getPointerCount();
        long eventTime = history >= 0
            ? event.getHistoricalEventTime(history)
            : event.getEventTime();
        ByteBuffer payload = ByteBuffer
            .allocate(HEADER_SIZE + pointerCount * CONTACT_SIZE)
            .order(ByteOrder.LITTLE_ENDIAN);
        payload.put(action);
        payload.put(changedContactId);
        payload.putShort((short) ((eventTime * 10L) & 0xFFFF));
        payload.put((byte) pointerCount);
        payload.put((byte) 0);

        float horizontalPpi = pixelsPerInch(
            event,
            MotionEvent.AXIS_X,
            displayHorizontalPpi,
            viewWidth,
            VIRTUAL_WIDTH);
        float verticalPpi = pixelsPerInch(
            event,
            MotionEvent.AXIS_Y,
            displayVerticalPpi,
            viewHeight,
            VIRTUAL_HEIGHT);
        for (int index = 0; index < pointerCount; index++) {
            int slot = pointerSlots.get(event.getPointerId(index), -1);
            float x = history >= 0
                ? event.getHistoricalX(index, history)
                : event.getX(index);
            float y = history >= 0
                ? event.getHistoricalY(index, history)
                : event.getY(index);
            float pressure = history >= 0
                ? event.getHistoricalPressure(index, history)
                : event.getPressure(index);
            float major = history >= 0
                ? event.getHistoricalTouchMajor(index, history)
                : event.getTouchMajor(index);
            float minor = history >= 0
                ? event.getHistoricalTouchMinor(index, history)
                : event.getTouchMinor(index);
            float orientation = history >= 0
                ? event.getHistoricalAxisValue(
                    MotionEvent.AXIS_ORIENTATION,
                    index,
                    history)
                : event.getOrientation(index);
            byte width = contactExtent(
                major,
                minor,
                orientation,
                horizontalPpi,
                true);
            byte height = contactExtent(
                major,
                minor,
                orientation,
                verticalPpi,
                false);
            int toolType = event.getToolType(index);
            boolean confidence =
                toolType == MotionEvent.TOOL_TYPE_FINGER
                    || toolType == MotionEvent.TOOL_TYPE_UNKNOWN;
            confidence &= Byte.toUnsignedInt(width) < 98
                && Byte.toUnsignedInt(height) < 98;

            payload.put((byte) slot);
            payload.put((byte) (confidence ? 1 : 0));
            payload.putShort(physicalCoordinate(x, horizontalPpi));
            payload.putShort(physicalCoordinate(y, verticalPpi));
            payload.put(width);
            payload.put(height);
            payload.putShort(normalizePressure(pressure));
        }
        enqueue(new PendingFrame(payload.array(), action == ACTION_MOVE));
    }

    private void enqueueCancel() {
        byte[] payload = ByteBuffer
            .allocate(HEADER_SIZE)
            .order(ByteOrder.LITTLE_ENDIAN)
            .put(ACTION_CANCEL)
            .put(NO_CONTACT)
            .putShort((short) ((System.nanoTime() / 100_000L) & 0xFFFF))
            .put((byte) 0)
            .put((byte) 0)
            .array();
        enqueue(new PendingFrame(payload, false));
    }

    private void enqueue(PendingFrame frame) {
        synchronized (queueGate) {
            if (closed) {
                return;
            }
            while (queue.size() >= MAXIMUM_QUEUED_FRAMES) {
                boolean removed = false;
                Iterator<PendingFrame> iterator = queue.iterator();
                while (iterator.hasNext()) {
                    if (iterator.next().motion) {
                        iterator.remove();
                        removed = true;
                        break;
                    }
                }
                if (!removed) {
                    break;
                }
            }
            queue.addLast(frame);
            queueGate.notifyAll();
        }
    }

    private int ensureSlot(int pointerId) {
        int existing = pointerSlots.get(pointerId, -1);
        if (existing >= 0) {
            return existing;
        }
        for (int slot = 0; slot < usedSlots.length; slot++) {
            if (!usedSlots[slot]) {
                usedSlots[slot] = true;
                pointerSlots.put(pointerId, slot);
                return slot;
            }
        }
        return -1;
    }

    private void releaseSlot(int pointerId) {
        int slot = pointerSlots.get(pointerId, -1);
        if (slot >= 0) {
            usedSlots[slot] = false;
            pointerSlots.delete(pointerId);
        }
    }

    private void clearSlots() {
        pointerSlots.clear();
        for (int index = 0; index < usedSlots.length; index++) {
            usedSlots[index] = false;
        }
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
                writer.write(
                    Protocol.TOUCHPAD_CONTACTS,
                    0,
                    frame.payload);
            }
        } catch (InterruptedException ignored) {
            Thread.currentThread().interrupt();
        } catch (IOException error) {
            if (!closed) {
                transportFailure.run();
            }
        }
    }

    private static short physicalCoordinate(
        float coordinate,
        float pixelsPerInch
    ) {
        int value = (int) Math.round(
            Math.max(0f, coordinate) * 100.0 / pixelsPerInch);
        return (short) Math.min(0xFFFF, value);
    }

    private static short normalizePressure(float pressure) {
        double normalized = Math.max(0.0, Math.min(1.0, pressure));
        return (short) Math.round(normalized * 1024.0);
    }

    private static byte contactExtent(
        float major,
        float minor,
        float orientation,
        float pixelsPerInch,
        boolean horizontal
    ) {
        if (!Float.isFinite(major) || major <= 0f) {
            return 8;
        }
        if (!Float.isFinite(minor) || minor <= 0f) {
            minor = major;
        }
        if (!Float.isFinite(orientation)) {
            orientation = 0f;
        }

        double cosine = Math.cos(orientation);
        double sine = Math.sin(orientation);
        double projected = horizontal
            ? Math.sqrt(
                major * major * cosine * cosine
                    + minor * minor * sine * sine)
            : Math.sqrt(
                major * major * sine * sine
                    + minor * minor * cosine * cosine);
        int value = (int) Math.round(
            projected * 100.0 / pixelsPerInch);
        return (byte) Math.max(1, Math.min(100, value));
    }

    private static float pixelsPerInch(
        MotionEvent event,
        int axis,
        float displayPixelsPerInch,
        int viewSize,
        float virtualSize
    ) {
        InputDevice device = event.getDevice();
        if (device != null) {
            InputDevice.MotionRange range =
                device.getMotionRange(axis, event.getSource());
            if (range != null) {
                float inputPixelsPerInch =
                    range.getResolution() * 25.4f;
                if (usablePixelsPerInch(inputPixelsPerInch)) {
                    return inputPixelsPerInch;
                }
            }
        }
        if (usablePixelsPerInch(displayPixelsPerInch)) {
            return displayPixelsPerInch;
        }
        return Math.max(1f, viewSize * 100f / virtualSize);
    }

    private static boolean usablePixelsPerInch(float value) {
        return Float.isFinite(value) && value >= 50f && value <= 1000f;
    }

    @Override
    public void close() {
        synchronized (contactGate) {
            if (closed) {
                return;
            }
            closed = true;
            enabled = false;
            clearSlots();
        }
        synchronized (queueGate) {
            queue.clear();
            queueGate.notifyAll();
        }
        writerThread.interrupt();
    }

    private static final class PendingFrame {
        final byte[] payload;
        final boolean motion;

        PendingFrame(byte[] payload, boolean motion) {
            this.payload = payload;
            this.motion = motion;
        }
    }
}
