package com.screenbridge.client;

import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.LinearGradient;
import android.graphics.Paint;
import android.graphics.RectF;
import android.graphics.Shader;
import java.util.Locale;

final class VirtualDeckColorPicker {
    private static final int[] HUES = { Color.RED, Color.YELLOW, Color.GREEN,
        Color.CYAN, Color.BLUE, Color.MAGENTA, Color.RED };

    static final class Geometry {
        final float font, unit;
        final RectF palette, bar;
        Geometry(RectF bounds) {
            unit = Math.min(bounds.width(), bounds.height());
            float pad = unit * .065f;
            font = Math.max(9, unit * .06f);
            float barHeight = Math.max(8, unit * .06f);
            bar = new RectF(bounds.left + pad, bounds.bottom - pad - barHeight,
                bounds.right - pad, bounds.bottom - pad);
            palette = new RectF(bounds);
        }
    }

    static void draw(Canvas canvas, RectF bounds, int rgb, float[] hsv, String title, Paint paint, Paint stroke) {
        Geometry geometry = new Geometry(bounds);
        paint.setStyle(Paint.Style.FILL);
        paint.setShader(null);
        paint.setAlpha(255);
        float radius = geometry.unit * .1f;
        paint.setShader(new LinearGradient(bounds.left, 0, bounds.right, 0, HUES, null, Shader.TileMode.CLAMP));
        canvas.drawRoundRect(bounds, radius, radius, paint);
        paint.setShader(new LinearGradient(0, bounds.top, 0, bounds.bottom,
            0x00FFFFFF, Color.WHITE, Shader.TileMode.CLAMP));
        canvas.drawRoundRect(bounds, radius, radius, paint);
        paint.setShader(null);
        paint.setColor(Color.argb(Math.round((1 - hsv[2]) * 255), 0, 0, 0));
        canvas.drawRoundRect(bounds, radius, radius, paint);
        paint.setColor(Color.WHITE);
        paint.setTextAlign(Paint.Align.CENTER);
        paint.setTextSize(geometry.font);
        String caption = title.isEmpty() ? hex(rgb) : title;
        while (paint.measureText(caption) > bounds.width() - geometry.unit * .17f && caption.length() > 1)
            caption = caption.substring(0, caption.length() - 2) + "…";
        float captionWidth = paint.measureText(caption);
        float captionTop = bounds.top + geometry.unit * .04f;
        float captionHeight = paint.descent() - paint.ascent();
        paint.setColor(0xB4000000);
        canvas.drawRoundRect(bounds.centerX() - captionWidth / 2 - geometry.font * .5f, captionTop,
            bounds.centerX() + captionWidth / 2 + geometry.font * .5f,
            captionTop + captionHeight + geometry.font * .4f, geometry.font * .4f, geometry.font * .4f, paint);
        paint.setColor(Color.WHITE);
        canvas.drawText(caption, bounds.centerX(), captionTop + geometry.font * .2f - paint.ascent(), paint);
        float x = bounds.left + hsv[0] / 360 * bounds.width();
        float y = bounds.top + (1 - hsv[1]) * bounds.height();
        float markerRadius = Math.max(4, geometry.unit * .023f);
        stroke.setStrokeWidth(4);
        stroke.setColor(Color.BLACK);
        paint.setColor(rgb);
        canvas.drawCircle(x, y, markerRadius, paint);
        canvas.drawCircle(x, y, markerRadius, stroke);
        stroke.setStrokeWidth(2);
        stroke.setColor(Color.WHITE);
        canvas.drawCircle(x, y, markerRadius, stroke);
        int bright = Color.HSVToColor(new float[] { hsv[0], hsv[1], 1 });
        paint.setShader(new LinearGradient(geometry.bar.left, 0, geometry.bar.right, 0,
            Color.BLACK, bright, Shader.TileMode.CLAMP));
        canvas.drawRoundRect(geometry.bar, geometry.bar.height() / 2, geometry.bar.height() / 2, paint);
        paint.setShader(null);
        stroke.setStrokeWidth(1);
        stroke.setColor(0xFF50565A);
        canvas.drawRoundRect(geometry.bar, geometry.bar.height() / 2, geometry.bar.height() / 2, stroke);
        float thumb = geometry.bar.left + hsv[2] * geometry.bar.width();
        paint.setColor(Color.WHITE);
        RectF handle = new RectF(thumb - 3, geometry.bar.top - 3, thumb + 3, geometry.bar.bottom + 3);
        canvas.drawRoundRect(handle, 2, 2, paint);
        stroke.setColor(Color.BLACK);
        canvas.drawRoundRect(handle, 2, 2, stroke);
    }

    static int hit(RectF bounds, float x, float y) {
        Geometry g = new Geometry(bounds);
        RectF barHit = new RectF(g.bar);
        barHit.inset(0, -Math.max(6, bounds.height() * .035f));
        if (barHit.contains(x, y)) return 2;
        return bounds.contains(x, y) ? 1 : 0;
    }

    static int select(RectF bounds, float[] hsv, float x, float y, int region) {
        Geometry g = new Geometry(bounds);
        if (region == 2) hsv[2] = Math.max(0, Math.min(1, (x - g.bar.left) / g.bar.width()));
        else {
            hsv[0] = Math.max(0, Math.min(1, (x - bounds.left) / bounds.width())) * 360;
            hsv[1] = 1 - Math.max(0, Math.min(1, (y - bounds.top) / bounds.height()));
        }
        return Color.HSVToColor(hsv);
    }

    static String hex(int rgb) { return String.format(Locale.ROOT, "#%06X", rgb & 0xFFFFFF); }
    static int temperature(double kelvin) {
        double t = Math.max(1000, Math.min(40000, kelvin)) / 100;
        double r = t <= 66 ? 255 : 329.698727446 * Math.pow(t - 60, -.1332047592);
        double g = t <= 66 ? 99.4708025861 * Math.log(t) - 161.1195681661
            : 288.1221695283 * Math.pow(t - 60, -.0755148492);
        double b = t >= 66 ? 255 : t <= 19 ? 0 : 138.5177312231 * Math.log(t - 10) - 305.0447927307;
        return Color.rgb((int) Math.round(Math.max(0, Math.min(255, r))),
            (int) Math.round(Math.max(0, Math.min(255, g))), (int) Math.round(Math.max(0, Math.min(255, b))));
    }
}
