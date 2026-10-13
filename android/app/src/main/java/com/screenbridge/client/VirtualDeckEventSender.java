package com.screenbridge.client;

import com.screenbridge.client.protocol.PacketWriter;
import com.screenbridge.client.protocol.Protocol;

import org.json.JSONException;
import org.json.JSONObject;

import java.nio.charset.StandardCharsets;

final class VirtualDeckEventSender extends FrameQueueWriter {
    private static final int MAXIMUM_QUEUED_EVENTS = 64;

    VirtualDeckEventSender(
        PacketWriter writer,
        Runnable transportFailure
    ) {
        super(
            writer,
            Protocol.VIRTUAL_DECK_EVENT,
            transportFailure,
            "ScreenBridge-VirtualDeck",
            Thread.NORM_PRIORITY
        );
    }

    void send(String buttonId, String event, boolean active) {
        try {
            byte[] payload = new JSONObject()
                .put("buttonId", buttonId)
                .put("event", event)
                .put("active", active)
                .toString()
                .getBytes(StandardCharsets.UTF_8);
            enqueue(new PendingFrame(payload, false));
        } catch (JSONException error) {
            throw new IllegalArgumentException(
                "Unable to create a Virtual Deck event",
                error
            );
        }
    }

    /**
     * Where a knob or fader was dragged to, 0 to 100. The deck runs the
     * key's own actions with that value.
     */
    void sendLevel(String buttonId, int level) {
        try {
            byte[] payload = new JSONObject()
                .put("buttonId", buttonId)
                .put("event", "level")
                .put("level", Math.max(0, Math.min(100, level)))
                .toString()
                .getBytes(StandardCharsets.UTF_8);
            enqueue(new PendingFrame(payload, false));
        } catch (JSONException error) {
            throw new IllegalArgumentException(
                "Unable to create a Virtual Deck level event",
                error
            );
        }
    }

    @Override
    protected void trimQueue(PendingFrame incoming) {
        while (queue.size() >= MAXIMUM_QUEUED_EVENTS) {
            queue.removeFirst();
        }
    }

    void sendColor(String buttonId, String color) {
        try {
            byte[] payload = new JSONObject().put("buttonId", buttonId)
                .put("event", "color").put("color", color)
                .toString().getBytes(StandardCharsets.UTF_8);
            enqueue(new PendingFrame(payload, false));
        } catch (JSONException error) {
            throw new IllegalArgumentException("Unable to create a Virtual Deck colour event", error);
        }
    }

    void sendTrack(String buttonId, String trackId) {
        try {
            byte[] payload = new JSONObject().put("buttonId", buttonId).put("event", "track")
                .put("trackId", trackId).toString().getBytes(StandardCharsets.UTF_8);
            enqueue(new PendingFrame(payload, false));
        } catch (JSONException error) {
            throw new IllegalArgumentException("Unable to create a track selection", error);
        }
    }

    @Override
    public void close() {
        synchronized (queueGate) {
            if (closed) {
                return;
            }
            closed = true;
        }
        super.close();
    }
}
