package com.screenbridge.client;

import android.graphics.Color;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.IOException;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

final class MediaWidget {
    final MediaWidgetStyle style;
    final String id;
    final String kind;
    final String metric;
    final String secondaryMetric;
    final String title;
    final String secondaryTitle;
    final String text;
    final float centerX;
    final float centerY;
    final float width;
    final float height;
    final double minimum;
    final double maximum;
    final float strokeWidth;
    final float innerStrokeWidth;
    final boolean showTitle;
    final boolean showLegend;
    final boolean showBorder;
    final int color;
    final int secondaryColor;
    final int trackColor;
    final int textColor;
    final List<Threshold> thresholds;

    private MediaWidget(JSONObject value) throws IOException {
        id = value.optString("id", "");
        kind = value.optString("kind", "value");
        metric = value.optString("metric", "cpu.usage");
        secondaryMetric = value.optString("secondaryMetric", "");
        title = value.optString("title", "");
        secondaryTitle = value.optString("secondaryTitle", "");
        text = value.optString("text", "");
        if (!id.matches("[0-9a-f]{32}")
            || !kind.matches("value|ring|dual-ring|arc|bar|chart|text")
            || metric.length() > 80 || secondaryMetric.length() > 80
            || title.length() > 80 || secondaryTitle.length() > 80
            || text.length() > 300) {
            throw new IOException("Invalid media panel widget");
        }
        centerX = number(value, "centerX", 0.5f, -1f, 2f);
        centerY = number(value, "centerY", 0.5f, -1f, 2f);
        width = number(value, "width", 0.35f, 0.04f, 2f);
        height = kind.equals("ring") || kind.equals("dual-ring") ? width
            : kind.equals("arc") ? width * 105 / 200
            : number(value, "height", 0.22f, 0.04f, 2f);
        minimum = value.optDouble("minimum", 0);
        maximum = value.optDouble("maximum", 100);
        if (!Double.isFinite(minimum) || !Double.isFinite(maximum)
            || maximum <= minimum) {
            throw new IOException("Invalid widget value range");
        }
        strokeWidth = number(value, "strokeWidth", 0.09f, 0.01f, 0.45f);
        innerStrokeWidth = number(
            value, "innerStrokeWidth", 0.07f, 0.01f, 0.45f);
        showTitle = value.optBoolean("showTitle", true);
        showLegend = value.optBoolean("showLegend", true);
        showBorder = value.optBoolean("showBorder", false);
        color = color(value, "color", "#34d6c4");
        secondaryColor = color(value, "secondaryColor", "#9bc4d5");
        trackColor = color(value, "trackColor", "#334147");
        textColor = color(value, "textColor", "#f1f5f6");
        thresholds = readThresholds(value, "thresholds");
        style = new MediaWidgetStyle(value.optJSONObject("style"), kind, !thresholds.isEmpty());
    }

    static List<Threshold> readThresholds(JSONObject value, String key) throws IOException {
        List<Threshold> thresholds = new ArrayList<>();
        JSONArray array = value.optJSONArray(key);
        if (value.has(key) && array == null) {
            throw new IOException("Invalid widget color thresholds: " + key);
        }
        if (array != null) {
            if (array.length() > 8) {
                throw new IOException("Too many widget color thresholds");
            }
            for (int index = 0; index < array.length(); index++) {
                JSONObject entry = array.optJSONObject(index);
                if (entry == null || !Double.isFinite(entry.optDouble("value"))) {
                    throw new IOException("Invalid widget color threshold");
                }
                thresholds.add(new Threshold(
                    entry.optDouble("value"),
                    color(entry, "color", "#ffcc66")));
            }
            thresholds.sort((left, right) -> Double.compare(left.value, right.value));
        }
        return thresholds;
    }

    static MediaWidget from(JSONObject value) throws IOException {
        if (value == null) {
            throw new IOException("Missing media panel widget");
        }
        return new MediaWidget(value);
    }

    boolean sameSource(MediaWidget other) {
        return other != null && id.equals(other.id) && kind.equals(other.kind)
            && metric.equals(other.metric)
            && secondaryMetric.equals(other.secondaryMetric);
    }

    int colorFor(double value) {
        return resolveColor(value, color, style.colorMode, thresholds);
    }

    int innerColorFor(double value) {
        return resolveColor(value, secondaryColor, style.innerColorMode, style.innerThresholds);
    }

    int centerColorFor(double value) {
        return resolveColor(value, style.hasCenterColor ? style.centerColor : textColor,
            style.centerColorMode, style.centerThresholds);
    }

    private static int resolveColor(double value, int result, String mode, List<Threshold> thresholds) {
        if (!mode.equals("threshold") || !Double.isFinite(value)) return result;
        for (Threshold threshold : thresholds) {
            if (value >= threshold.value) {
                result = threshold.color;
            }
        }
        return result;
    }

    double fraction(double value) {
        return Double.isFinite(value)
            ? Math.max(0, Math.min(1, (value - minimum) / (maximum - minimum)))
            : 0;
    }

    static String format(String metric, double value) {
        if (!Double.isFinite(value)) {
            return "—";
        }
        String unit = metric.endsWith("temperature") ? " °C"
            : metric.endsWith("usage") ? "%"
            : metric.endsWith("power") ? " W"
            : metric.endsWith("clock") ? " MHz"
            : metric.startsWith("memory.") ? " GB"
            : metric.startsWith("network.") ? " Mbps" : "";
        String number = metric.startsWith("network.")
            || metric.startsWith("memory.") && !metric.endsWith("usage")
                ? String.format(Locale.ROOT, "%.1f", value)
                : String.format(Locale.ROOT, "%.0f", value);
        return number + unit;
    }

    static float number(
        JSONObject value, String name, float fallback, float min, float max
    ) {
        double number = value.optDouble(name, fallback);
        return Double.isFinite(number)
            ? (float) Math.max(min, Math.min(max, number)) : fallback;
    }

    static int color(JSONObject value, String name, String fallback)
        throws IOException {
        String color = value.optString(name, fallback);
        if (!color.matches("#[0-9a-fA-F]{6}")) {
            throw new IOException("Invalid widget color");
        }
        return Color.parseColor(color);
    }

    static final class Threshold {
        final double value;
        final int color;

        Threshold(double value, int color) {
            this.value = value;
            this.color = color;
        }
    }
}
