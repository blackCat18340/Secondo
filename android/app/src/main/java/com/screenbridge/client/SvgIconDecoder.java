package com.screenbridge.client;

import android.content.res.Resources;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RectF;
import android.graphics.drawable.BitmapDrawable;
import android.graphics.drawable.Drawable;

import org.xmlpull.v1.XmlPullParser;
import org.xmlpull.v1.XmlPullParserFactory;

import java.io.FileInputStream;
import java.io.IOException;
import java.io.ByteArrayInputStream;
import java.io.InputStream;
import java.util.Locale;

final class SvgIconDecoder {
    private SvgIconDecoder() {
    }

    static Drawable decode(Resources resources, String file) throws IOException {
        try (FileInputStream input = new FileInputStream(file)) {
            return decode(resources, input);
        }
    }

    static Drawable decode(Resources resources, byte[] data) throws IOException {
        try (ByteArrayInputStream input = new ByteArrayInputStream(data)) {
            return decode(resources, input);
        }
    }

    private static Drawable decode(Resources resources, InputStream input) throws IOException {
        try {
            XmlPullParser parser = XmlPullParserFactory
                .newInstance()
                .newPullParser();
            parser.setInput(input, "UTF-8");
            Bitmap bitmap = Bitmap.createBitmap(
                512,
                512,
                Bitmap.Config.ARGB_8888
            );
            Canvas canvas = new Canvas(bitmap);
            Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
            float viewX = 0f;
            float viewY = 0f;
            float viewWidth = 512f;
            float viewHeight = 512f;
            boolean rootReady = false;
            int event;
            while ((event = parser.next()) != XmlPullParser.END_DOCUMENT) {
                if (event != XmlPullParser.START_TAG) {
                    continue;
                }
                String name = parser.getName().toLowerCase(Locale.ROOT);
                if (name.equals("svg")) {
                    float[] viewBox = numbers(attribute(parser, "viewBox"));
                    if (viewBox.length == 4
                        && viewBox[2] > 0f
                        && viewBox[3] > 0f) {
                        viewX = viewBox[0];
                        viewY = viewBox[1];
                        viewWidth = viewBox[2];
                        viewHeight = viewBox[3];
                    } else {
                        viewWidth = dimension(attribute(parser, "width"), 512f);
                        viewHeight = dimension(attribute(parser, "height"), 512f);
                    }
                    float scale = Math.min(
                        512f / Math.max(1f, viewWidth),
                        512f / Math.max(1f, viewHeight)
                    );
                    canvas.translate(
                        (512f - viewWidth * scale) / 2f - viewX * scale,
                        (512f - viewHeight * scale) / 2f - viewY * scale
                    );
                    canvas.scale(scale, scale);
                    rootReady = true;
                    continue;
                }
                if (!rootReady) {
                    continue;
                }
                Path path = path(parser, name);
                if (path == null) {
                    continue;
                }
                String fill = attribute(parser, "fill");
                if (fill.isEmpty()) {
                    fill = "#ffffff";
                }
                if (!fill.equalsIgnoreCase("none")) {
                    configurePaint(
                        paint,
                        Paint.Style.FILL,
                        fill,
                        attribute(parser, "fill-opacity"),
                        1f
                    );
                    canvas.drawPath(path, paint);
                }
                String stroke = attribute(parser, "stroke");
                if (!stroke.isEmpty()
                    && !stroke.equalsIgnoreCase("none")) {
                    configurePaint(
                        paint,
                        Paint.Style.STROKE,
                        stroke,
                        attribute(parser, "stroke-opacity"),
                        dimension(attribute(parser, "stroke-width"), 1f)
                    );
                    canvas.drawPath(path, paint);
                }
            }
            return new BitmapDrawable(resources, bitmap);
        } catch (Exception error) {
            throw new IOException("Unable to decode SVG icon", error);
        }
    }

    private static Path path(XmlPullParser parser, String name) {
        Path result = new Path();
        switch (name) {
            case "path":
                return SvgPathParser.parse(
                    attribute(parser, "d")
                );
            case "circle": {
                float cx = number(attribute(parser, "cx"), 0f);
                float cy = number(attribute(parser, "cy"), 0f);
                float radius = number(attribute(parser, "r"), 0f);
                result.addCircle(cx, cy, radius, Path.Direction.CW);
                return result;
            }
            case "ellipse": {
                float cx = number(attribute(parser, "cx"), 0f);
                float cy = number(attribute(parser, "cy"), 0f);
                float rx = number(attribute(parser, "rx"), 0f);
                float ry = number(attribute(parser, "ry"), 0f);
                result.addOval(
                    new RectF(cx - rx, cy - ry, cx + rx, cy + ry),
                    Path.Direction.CW
                );
                return result;
            }
            case "rect": {
                float x = number(attribute(parser, "x"), 0f);
                float y = number(attribute(parser, "y"), 0f);
                float width = number(attribute(parser, "width"), 0f);
                float height = number(attribute(parser, "height"), 0f);
                float radius = number(attribute(parser, "rx"), 0f);
                result.addRoundRect(
                    new RectF(x, y, x + width, y + height),
                    radius,
                    radius,
                    Path.Direction.CW
                );
                return result;
            }
            case "line":
                result.moveTo(
                    number(attribute(parser, "x1"), 0f),
                    number(attribute(parser, "y1"), 0f)
                );
                result.lineTo(
                    number(attribute(parser, "x2"), 0f),
                    number(attribute(parser, "y2"), 0f)
                );
                return result;
            case "polyline":
            case "polygon": {
                float[] points = numbers(attribute(parser, "points"));
                if (points.length < 4 || points.length % 2 != 0) {
                    return null;
                }
                result.moveTo(points[0], points[1]);
                for (int index = 2; index < points.length; index += 2) {
                    result.lineTo(points[index], points[index + 1]);
                }
                if (name.equals("polygon")) {
                    result.close();
                }
                return result;
            }
            default:
                return null;
        }
    }

    private static void configurePaint(
        Paint paint,
        Paint.Style style,
        String color,
        String opacity,
        float width
    ) {
        paint.setStyle(style);
        paint.setStrokeWidth(width);
        paint.setStrokeCap(Paint.Cap.ROUND);
        paint.setStrokeJoin(Paint.Join.ROUND);
        int parsed = color(color);
        float alpha = Math.max(0f, Math.min(1f, number(opacity, 1f)));
        paint.setColor((parsed & 0x00FFFFFF)
            | (Math.round(Color.alpha(parsed) * alpha) << 24));
    }

    private static int color(String value) {
        String normalized = value.trim().toLowerCase(Locale.ROOT);
        if (normalized.equals("currentcolor")) {
            return Color.WHITE;
        }
        if (normalized.equals("white")) {
            return Color.WHITE;
        }
        if (normalized.equals("black")) {
            return Color.BLACK;
        }
        try {
            return Color.parseColor(normalized);
        } catch (IllegalArgumentException ignored) {
            return Color.WHITE;
        }
    }

    private static String attribute(XmlPullParser parser, String name) {
        String value = parser.getAttributeValue(null, name);
        return value == null ? "" : value.trim();
    }

    private static float dimension(String value, float fallback) {
        return number(
            value.replace("px", "").replace("pt", ""),
            fallback
        );
    }

    private static float number(String value, float fallback) {
        try {
            return value == null || value.isEmpty()
                ? fallback
                : Float.parseFloat(value.trim());
        } catch (NumberFormatException ignored) {
            return fallback;
        }
    }

    private static float[] numbers(String value) {
        if (value == null || value.isBlank()) {
            return new float[0];
        }
        String[] parts = value.trim().split("[\\s,]+");
        float[] result = new float[parts.length];
        try {
            for (int index = 0; index < parts.length; index++) {
                result[index] = Float.parseFloat(parts[index]);
            }
            return result;
        } catch (NumberFormatException ignored) {
            return new float[0];
        }
    }
}
