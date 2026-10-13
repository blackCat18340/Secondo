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
    static String outline(String icon) {
        switch (icon) {
            case "cpu": return "M6,6 L18,6 L18,18 L6,18 Z M9,9 L15,9 L15,15 L9,15 Z M9,3 L9,6 M15,3 L15,6 M9,18 L9,21 M15,18 L15,21 M3,9 L6,9 M3,15 L6,15 M18,9 L21,9 M18,15 L21,15";
            case "gpu": return "M3,5 L21,5 L21,17 L3,17 Z M3,3 L3,21 M7,17 L7,20 L16,20 L16,17 M8,8 L14,8 L16,10 L16,13 L14,15 L8,15 L6,13 L6,10 Z M11,8 L11,15 M6,11.5 L16,11.5 M18,8 L19,8 M18,12 L19,12";
            case "memory": return "M3,7 L21,7 L21,16 L3,16 Z M6,10 L9,10 L9,13 L6,13 Z M12,10 L15,10 L15,13 L12,13 Z M5,16 L5,19 M8,16 L8,19 M11,16 L11,19 M14,16 L14,19 M17,16 L17,19 M20,16 L20,19";
            case "storage": return "M5,3 L19,3 L19,21 L5,21 Z M9,6 L15,6 L17,8 L17,12 L15,14 L9,14 L7,12 L7,8 Z M12,10 L12,11 M8,18 L12,18 M16,18 L16.1,18";
            case "network": return "M8,3 L16,3 L16,9 L8,9 Z M12,9 L12,14 M5,14 L19,14 M5,14 L5,17 M19,14 L19,17 M2,17 L8,17 L8,21 L2,21 Z M16,17 L22,17 L22,21 L16,21 Z";
            case "fan": return "M11,10 C6,6 11,1 15,4 C17,6 15,9 13,11 M14,11 C20,8 24,14 20,17 C18,19 15,16 13,13 M11,14 C11,20 4,21 3,17 C2,14 7,12 10,12 M10,10 L14,10 L14,14 L10,14 Z";
            case "battery": return "M4,7 L19,7 L19,17 L4,17 Z M19,10 L22,10 L22,14 L19,14 M8,10 L8,14 M11,10 L11,14 M14,10 L14,14";
            case "power": return "M13,2 L5,14 L11,14 L10,22 L19,10 L13,10 Z";
            case "temperature": return "M10,14 L10,5 C10,2 14,2 14,5 L14,14 C20,19 13,24 9,20 C7,18 8,16 10,14 M12,8 L12,18 M17,6 L20,6 M17,10 L20,10";
            default: return "M3,18 C1,7 9,1 17,5 C22,8 23,14 21,18 M12,14 L17,9 M6,16 L6.1,16 M6,10 L6.1,10 M12,7 L12.1,7 M18,16 L18.1,16";
        }
    }
    static void draw(Canvas canvas, String metric, RectF bounds, Paint stroke) {
        String icon = icon(metric);
        Path path = paths.get(icon);
        if (path == null) { path = SvgPathParser.parse(outline(icon)); paths.put(icon, path); }
        canvas.save();
        canvas.translate(bounds.left, bounds.top);
        canvas.scale(bounds.width() / 24f, bounds.height() / 24f);
        stroke.setStyle(Paint.Style.STROKE);
        stroke.setStrokeWidth(1.7f);
        stroke.setStrokeCap(Paint.Cap.ROUND);
        stroke.setStrokeJoin(Paint.Join.ROUND);
        stroke.setColor(0xFFA8B5BC);
        canvas.drawPath(path, stroke);
        canvas.restore();
    }
}
