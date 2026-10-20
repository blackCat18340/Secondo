package com.screenbridge.client;

import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RectF;
import android.util.Base64;
import java.nio.charset.StandardCharsets;
import java.util.HashMap;
import java.util.Locale;

/** Hardware identity never depends on a key's size or a live reading. */
final class VirtualDeckMonitorIdentity {
    private static final HashMap<String, Path> paths = new HashMap<>();
    static String icon(String metric) {
        String source = metric.toLowerCase(Locale.ROOT);
        if (source.startsWith("sensor:")) {
            try { source = new String(Base64.decode(metric.substring(7), Base64.URL_SAFE | Base64.NO_WRAP), StandardCharsets.UTF_8).toLowerCase(Locale.ROOT); }
            catch (IllegalArgumentException error) { return "gauge"; }
        }
        if (source.contains("gpu")) return "gpu";
        if (source.startsWith("cpu") || source.contains("/cpu") || source.contains("/intelcpu") || source.contains("/amdcpu")) return "cpu";
        if (source.startsWith("memory") || source.contains("/ram")) return "memory";
        if (source.startsWith("network") || source.contains("/network")) return "network";
        if (source.startsWith("storage") || source.contains("/hdd") || source.contains("/ssd") || source.contains("/nvme")) return "storage";
        if (source.contains("/fan")) return "fan";
        if (source.contains("battery")) return "battery";
        if (source.contains("/power") || source.contains("psu")) return "power";
        if (source.contains("/temperature")) return "temperature";
        return "gauge";
    }
    /**
     * The deck icon a reading wears, from the shared drawings.
     *
     * <p>This file used to carry its own thin outlines, so a key drew a
     * filled chip before a reading arrived and a wireframe one after -- and
     * the desktop kept a second copy of the same outlines. Both sides read
     * assets/deck-icons.json now.
     */
    static String deckIcon(String icon) {
        switch (icon) {
            case "cpu": return "chip";
            case "gpu": return "gpu";
            case "memory": return "memory";
            case "storage": return "storage";
            case "network": return "network";
            case "fan": return "fan";
            case "battery": return "battery";
            case "temperature": return "temperature";
            case "power": return "power";
            default: return "gauge";
        }
    }
    static void draw(Canvas canvas, String metric, RectF bounds, Paint paint) {
        Path path = DeckIcons.fitted(deckIcon(icon(metric)),
            bounds.centerX(), bounds.centerY(), Math.min(bounds.width(), bounds.height()));
        if (path == null) return;
        paint.setStyle(Paint.Style.FILL);
        canvas.drawPath(path, paint);
    }
}
