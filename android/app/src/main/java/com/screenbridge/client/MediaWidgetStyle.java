package com.screenbridge.client;

import org.json.JSONObject;
import java.io.IOException;
import java.util.List;

final class MediaWidgetStyle {
    final String fontFamily, alignment, colorMode, innerColorMode, centerColorMode,
        centerMetric, centerLabel, outerLabel, legendPosition, caption;
    final int fontWeight, borderColor, centerColor;
    final boolean hasCenterColor;
    final List<MediaWidget.Threshold> innerThresholds, centerThresholds;
    final float fontSize, graphicSize, graphicX, graphicY, borderWidth, borderRadius;
    final double innerMaximum;

    MediaWidgetStyle(JSONObject value, String kind, boolean hasThresholds) throws IOException {
        boolean legacy = value == null;
        if (value == null) value = new JSONObject();
        fontFamily = choice(value, "fontFamily", "system", "system|sans|mono|serif");
        fontWeight = value.optInt("fontWeight", 550);
        if (fontWeight != 400 && fontWeight != 550 && fontWeight != 700)
            throw new IOException("Invalid widget font weight");
        float defaultSize;
        switch (kind) {
            case "ring": defaultSize = 0.20f; break;
            case "dual-ring": defaultSize = 0.17f; break;
            case "arc": defaultSize = 0.26f; break;
            case "bar": defaultSize = 0.28f; break;
            case "chart": defaultSize = 0.24f; break;
            case "text": defaultSize = 0.34f; break;
            default: defaultSize = 0.46f;
        }
        fontSize = MediaWidget.number(value, "fontSize", defaultSize, 0.04f, 0.90f);
        alignment = choice(value, "alignment", "left", "left|center|right");
        graphicSize = MediaWidget.number(value, "graphicSize", 1, 0.25f, 1);
        graphicX = MediaWidget.number(value, "graphicX", 0, -0.6f, 0.6f);
        graphicY = MediaWidget.number(value, "graphicY", 0, -0.6f, 0.6f);
        borderColor = MediaWidget.color(value, "borderColor", "#3c5356");
        borderWidth = MediaWidget.number(value, "borderWidth", 1, 1, 12);
        borderRadius = MediaWidget.number(value, "borderRadius", 11, 0, 80);
        colorMode = choice(value, "colorMode", legacy && hasThresholds ? "threshold" : "fixed", "fixed|threshold");
        innerColorMode = choice(value, "innerColorMode", "fixed", "fixed|threshold");
        centerColorMode = choice(value, "centerColorMode", "fixed", "fixed|threshold");
        hasCenterColor = !value.optString("centerColor", "").isEmpty();
        centerColor = hasCenterColor ? MediaWidget.color(value, "centerColor", "#f1f5f6") : 0;
        innerThresholds = MediaWidget.readThresholds(value, "innerThresholds");
        centerThresholds = MediaWidget.readThresholds(value, "centerThresholds");
        centerMetric = text(value, "centerMetric");
        centerLabel = text(value, "centerLabel");
        outerLabel = text(value, "outerLabel");
        legendPosition = choice(value, "legendPosition", "bottom", "top|bottom|left|right");
        caption = text(value, "caption");
        innerMaximum = value.optDouble("innerMaximum", 100);
        if (!Double.isFinite(innerMaximum) || innerMaximum <= 0 || innerMaximum > 1000000000)
            throw new IOException("Invalid inner ring range");
    }

    private static String choice(JSONObject value, String key, String fallback, String pattern) throws IOException {
        String result = value.optString(key, fallback);
        if (!result.matches(pattern)) throw new IOException("Invalid widget style: " + key);
        return result;
    }

    private static String text(JSONObject value, String key) throws IOException {
        String result = value.optString(key, "");
        if (result.length() > 80) throw new IOException("Invalid widget label");
        return result;
    }
}
