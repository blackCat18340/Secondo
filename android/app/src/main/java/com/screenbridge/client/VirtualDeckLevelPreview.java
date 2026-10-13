package com.screenbridge.client;

import java.util.HashMap;
import java.util.Map;

/** Local input feedback, kept separate from the provider's actual level. */
final class VirtualDeckLevelPreview {
    private static final class Intent {
        final float level;
        final long expires;
        Intent(float level, long expires) { this.level = level; this.expires = expires; }
    }
    private final Map<String, Intent> intents = new HashMap<>();

    void hold(String id, float level, long now) {
        intents.put(id, new Intent(Math.max(0f, Math.min(1f, level)), now + 5000));
    }

    float resolve(String id, float actual, long now, boolean confirmed, boolean enabled) {
        Intent intent = intents.get(id);
        if (intent == null) return actual;
        if (!enabled || now >= intent.expires || confirmed && Math.abs(actual - intent.level) <= .015f) {
            intents.remove(id);
            return actual;
        }
        return intent.level;
    }

    void clear() { intents.clear(); }
}
