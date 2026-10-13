package com.screenbridge.client;

import java.util.HashMap;
import java.util.Map;

/** One instance per transport connection. No wall-clock ordering across devices. */
final class VirtualDeckStateOrder {
    private String session = "";
    private final Map<String, Long> sequences = new HashMap<>();

    boolean accept(String sourceSession, long sequence, String buttonId) {
        if (sourceSession.isEmpty()) return session.isEmpty() && sequence == 0;
        if (sequence <= 0 || !session.isEmpty() && !session.equals(sourceSession)) return false;
        String key = buttonId.isEmpty() ? ":profile" : buttonId;
        Long previous = sequences.get(key);
        if (previous != null && sequence <= previous) return false;
        session = sourceSession;
        sequences.put(key, sequence);
        return true;
    }
}
