package com.screenbridge.client;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RectF;
import android.graphics.Typeface;
import android.os.Build;
import android.text.Layout;
import android.text.StaticLayout;
import android.text.TextPaint;
import android.view.View;
import org.json.JSONObject;
import java.util.ArrayDeque;
import java.util.Collections;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

final class MediaWidgetView extends View {
    private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final RectF oval = new RectF();
    private final RectF graphic = new RectF();
    private final RectF frame = new RectF();
    private final Path path = new Path();
    private final Map<String, ArrayDeque<Double>> history = new HashMap<>();
    private List<MediaWidget> widgets = Collections.emptyList();
    private JSONObject metrics = new JSONObject();
    private MediaWidgetStyle style;

    MediaWidgetView(Context context) {
        super(context);
        setImportantForAccessibility(IMPORTANT_FOR_ACCESSIBILITY_NO);
    }

    void setWidgets(List<MediaWidget> widgets) {
        this.widgets = widgets;
        metrics = new JSONObject();
        history.clear();
        invalidate();
    }

    void updateMetrics(JSONObject values) {
        metrics = values;
        for (MediaWidget widget : widgets) {
            if (!widget.kind.equals("chart")) continue;
            ArrayDeque<Double> points = history.get(widget.id);
            if (points == null) {
                points = new ArrayDeque<>();
                history.put(widget.id, points);
            }
            points.addLast(metric(widget.metric));
            while (points.size() > 60) points.removeFirst();
        }
        invalidate();
    }

    private double metric(String key) { return metrics.optDouble(key, Double.NaN); }

    @Override
    protected void onDraw(Canvas canvas) {
        super.onDraw(canvas);
        float edge = Math.min(getWidth(), getHeight());
        for (MediaWidget widget : widgets) {
            float width = widget.width * edge, height = widget.height * edge;
            int saved = canvas.save();
            canvas.translate(widget.centerX * getWidth() - width / 2,
                widget.centerY * getHeight() - height / 2);
            drawWidget(canvas, widget, width, height);
            canvas.restoreToCount(saved);
        }
    }

    private static boolean round(MediaWidget widget) {
        return widget.kind.equals("ring") || widget.kind.equals("dual-ring");
    }

    private void graphicBox(MediaWidget widget, float width, float height) {
        float gw = width * style.graphicSize, gh = height * style.graphicSize;
        float y = (height - gh) / 2;
        if (round(widget)) {
            gw = gh = Math.min(width, height) * style.graphicSize;
            y = (height - gh) / 2;
        } else if (widget.kind.equals("bar")) {
            gw *= 0.9f;
            gh = Math.max(1, Math.min(height * 0.3f,
                Math.min(width, height) * widget.strokeWidth * style.graphicSize));
            y = height * 0.72f - gh / 2;
        } else if (widget.kind.equals("chart")) {
            gw *= 0.9f;
            gh = height * 0.62f * style.graphicSize;
            y = height * 0.36f;
        }
        float x = (width - gw) / 2 + gw * style.graphicX;
        y += gh * style.graphicY;
        graphic.set(x, y, x + gw, y + gh);
    }

    private void drawWidget(Canvas canvas, MediaWidget widget, float width, float height) {
        style = widget.style;
        graphicBox(widget, width, height);
        frame.set(0, 0, width, height);
        boolean gauge = round(widget) || widget.kind.equals("arc");
        double value = metric(widget.metric), secondary = metric(widget.secondaryMetric);
        int color = widget.colorFor(value);
        int innerColor = widget.innerColorFor(secondary);
        float font = Math.min(width, height) * style.fontSize;
        RectF border = gauge ? graphic : frame;
        if (!gauge && (!widget.kind.equals("text") || widget.showBorder)) {
            fill(0xad0f191c);
            canvas.drawRoundRect(border, style.borderRadius, style.borderRadius, paint);
        }
        if (widget.showBorder) {
            stroke(style.borderColor, style.borderWidth);
            if (round(widget)) canvas.drawOval(graphic, paint);
            else canvas.drawRoundRect(border, style.borderRadius, style.borderRadius, paint);
        }
        int content = canvas.save();
        if (!gauge) canvas.clipRect(frame);
        if (widget.showTitle && !widget.kind.equals("text")) {
            float size = font * 0.36f;
            text(canvas, widget.title, border,
                gauge ? graphic.top - size * 0.85f : height * 0.10f,
                size, widget.textColor, gauge ? "center" : style.alignment, 700, true, false);
        }
        String formatted = MediaWidget.format(widget.metric, value);
        switch (widget.kind) {
            case "ring":
            case "dual-ring": {
                boolean dual = widget.kind.equals("dual-ring");
                float diameter = graphic.width();
                float thickness = diameter * widget.strokeWidth;
                float radius = diameter * (dual ? 73f / 150 : 0.48f) - thickness / 2;
                float cx = graphic.centerX(), cy = graphic.centerY();
                arc(canvas, cx, cy, radius, thickness, -90, 360,
                    widget.trackColor, color, widget.fraction(value));
                if (dual) {
                    float innerThickness = diameter * widget.innerStrokeWidth;
                    float innerRadius = Math.max(diameter * 0.02f, Math.min(diameter * 46 / 150,
                        radius - thickness / 2 - innerThickness / 2 - diameter * 4 / 150));
                    double innerFraction = Double.isFinite(secondary)
                        ? Math.max(0, Math.min(1, secondary / style.innerMaximum)) : 0;
                    arc(canvas, cx, cy, innerRadius, innerThickness, -90, 360,
                        widget.trackColor, innerColor, innerFraction);
                    String centerMetric = style.centerMetric.isEmpty() ? widget.metric : style.centerMetric;
                    text(canvas, MediaWidget.format(centerMetric, metric(centerMetric)), graphic,
                        cy - font * style.graphicSize * 0.12f, font * style.graphicSize * 0.61f,
                        widget.centerColorFor(metric(centerMetric)), "center");
                    text(canvas, style.centerLabel, graphic,
                        cy + font * style.graphicSize * 0.38f, font * style.graphicSize * 0.23f,
                        widget.textColor, "center");
                    if (widget.showLegend)
                        legend(canvas, widget, font * style.graphicSize * 0.28f,
                            formatted, MediaWidget.format(widget.secondaryMetric, secondary), color, innerColor);
                } else text(canvas, formatted, graphic, cy,
                    font * style.graphicSize * 0.7f, widget.textColor, "center");
                break;
            }
            case "arc": {
                float unit = graphic.width() / 200;
                float thickness = graphic.width() * widget.strokeWidth;
                arc(canvas, graphic.centerX(), graphic.top + 91 * unit, 85 * unit, thickness,
                    180, 180, widget.trackColor, color, widget.fraction(value));
                text(canvas, formatted, graphic, graphic.top + graphic.height() * 0.68f,
                    font * style.graphicSize * 0.62f, widget.textColor, "center");
                break;
            }
            case "bar": {
                float pad = graphic.height() / 2, cy = graphic.top + pad;
                stroke(widget.trackColor, graphic.height());
                canvas.drawLine(graphic.left + pad, cy, graphic.right - pad, cy, paint);
                if (widget.fraction(value) > 0) {
                    stroke(color, graphic.height());
                    canvas.drawLine(graphic.left + pad, cy, graphic.left + pad
                        + Math.max(0, graphic.width() - graphic.height()) * (float) widget.fraction(value), cy, paint);
                }
                text(canvas, formatted, frame, height * 0.30f, font, widget.textColor, style.alignment);
                break;
            }
            case "chart":
                drawChart(canvas, widget, color);
                text(canvas, formatted, frame, height * 0.23f, font, widget.textColor, style.alignment);
                break;
            case "text":
                if (widget.text.trim().equals("---")) {
                    stroke(widget.textColor, Math.max(1, font * 0.12f));
                    paint.setStrokeCap(Paint.Cap.BUTT);
                    canvas.drawLine(0, height / 2, width, height / 2, paint);
                } else {
                    text(canvas, widget.text, frame, height / 2, font, widget.textColor,
                        style.alignment, style.fontWeight, true, true);
                }
                break;
            default:
                text(canvas, formatted, frame, height / 2, font, widget.textColor, style.alignment);
                break;
        }
        if (!style.caption.isEmpty()) {
            float size = font * 0.32f;
            text(canvas, style.caption, border, gauge ? graphic.bottom + size : height * 0.90f,
                size, widget.textColor, gauge ? "center" : style.alignment, 400, true, false);
        }
        canvas.restoreToCount(content);
    }

    private void legend(Canvas canvas, MediaWidget widget, float size,
        String outerValue, String innerValue, int color, int innerColor) {
        String[] labels = { style.outerLabel.isEmpty() ? widget.title : style.outerLabel, widget.secondaryTitle };
        String[] values = { outerValue, innerValue };
        configureText(size, 550, color);
        float width = 0;
        for (int i = 0; i < 2; i++)
            width = Math.max(width, paint.measureText(labels[i] + "  " + values[i]) + size * 1.3f);
        width = Math.min(Math.max(width, size * 2), graphic.width());
        float rowHeight = size * 1.45f;
        float x = graphic.left + (graphic.width() - width) / 2;
        float y = graphic.bottom + size * 0.8f;
        if (style.legendPosition.equals("top")) y = graphic.top - rowHeight * 2 - size * 0.8f;
        if (style.legendPosition.equals("left") || style.legendPosition.equals("right")) {
            x = style.legendPosition.equals("left") ? graphic.left - width - size : graphic.right + size;
            y = graphic.centerY() - rowHeight;
        }
        RectF area = new RectF(x + size * 0.9f, y, x + width, y + rowHeight * 2);
        for (int i = 0; i < 2; i++) {
            int rowColor = i == 0 ? color : innerColor;
            float cy = y + rowHeight * (i + 0.5f);
            fill(rowColor);
            canvas.drawCircle(x + size * 0.3f, cy, size * 0.275f, paint);
            text(canvas, labels[i] + "  " + values[i], area, cy,
                size, rowColor, "left", 550, false, false);
        }
    }

    private void drawChart(Canvas canvas, MediaWidget widget, int color) {
        ArrayDeque<Double> points = history.get(widget.id);
        if (points == null || points.size() < 2) return;
        float thickness = Math.max(1, graphic.width() * widget.strokeWidth);
        float top = graphic.top + thickness / 2, bottom = graphic.bottom - thickness / 2;
        path.reset();
        int index = 0;
        boolean segment = false;
        float previousX = 0, previousY = 0;
        for (double value : points) {
            float x = graphic.left + index++ * graphic.width() / (points.size() - 1);
            float y = bottom - (bottom - top) * (float) widget.fraction(value);
            if (!Double.isFinite(value)) { segment = false; continue; }
            if (!segment) { path.moveTo(x, y); segment = true; }
            else {
                float dx = (x - previousX) / 3;
                path.cubicTo(previousX + dx, previousY, x - dx, y, x, y);
            }
            previousX = x; previousY = y;
        }
        stroke(color, thickness);
        canvas.drawPath(path, paint);
    }

    private void arc(Canvas canvas, float cx, float cy, float radius,
        float thickness, float start, float sweep, int track, int color, double fraction) {
        if (radius <= 0) return;
        oval.set(cx - radius, cy - radius, cx + radius, cy + radius);
        stroke(track, thickness);
        canvas.drawArc(oval, start, sweep, false, paint);
        if (fraction > 0) {
            stroke(color, thickness);
            canvas.drawArc(oval, start, sweep * (float) fraction, false, paint);
        }
    }

    private void configureText(float size, int weight, int color) {
        fill(color);
        paint.setTextAlign(Paint.Align.LEFT);
        String family;
        switch (style.fontFamily) {
            case "mono": family = "monospace"; break;
            case "serif": family = "serif"; break;
            default: family = weight == 550 ? "sans-serif-medium" : "sans-serif";
        }
        Typeface face = Typeface.create(family, Typeface.NORMAL);
        paint.setTypeface(Build.VERSION.SDK_INT >= 28 ? Typeface.create(face, weight, false)
            : Typeface.create(face, weight == 700 ? Typeface.BOLD : Typeface.NORMAL));
        paint.setTextSize(Math.max(1, size));
    }

    private void text(Canvas canvas, String value, RectF area, float cy,
        float size, int color, String alignment) {
        text(canvas, value, area, cy, size, color, alignment, style.fontWeight, true, false);
    }

    private void text(Canvas canvas, String value, RectF area, float cy,
        float size, int color, String alignment, int weight, boolean padding, boolean multiline) {
        if (value.isEmpty()) return;
        configureText(size, weight, color);
        float pad = padding && !alignment.equals("center") ? size * 0.32f : 0;
        float maxWidth = Math.max(1, area.width() - pad * 2);
        if (multiline) {
            Layout.Alignment align = alignment.equals("center") ? Layout.Alignment.ALIGN_CENTER
                : alignment.equals("right") ? Layout.Alignment.ALIGN_OPPOSITE : Layout.Alignment.ALIGN_NORMAL;
            StaticLayout layout = StaticLayout.Builder.obtain(value, 0, value.length(),
                new TextPaint(paint), Math.max(1, (int) maxWidth)).setAlignment(align).setIncludePad(false).build();
            int saved = canvas.save();
            canvas.translate(area.left + pad, cy - layout.getHeight() / 2f);
            layout.draw(canvas);
            canvas.restoreToCount(saved);
            return;
        }
        float measured = paint.measureText(value);
        if (measured > maxWidth) paint.setTextSize(paint.getTextSize() * maxWidth / measured);
        paint.setTextAlign(alignment.equals("right") ? Paint.Align.RIGHT
            : alignment.equals("center") ? Paint.Align.CENTER : Paint.Align.LEFT);
        float x = alignment.equals("right") ? area.right - pad
            : alignment.equals("center") ? area.centerX() : area.left + pad;
        canvas.drawText(value, x, cy - (paint.ascent() + paint.descent()) / 2, paint);
    }

    private void fill(int color) { paint.setStyle(Paint.Style.FILL); paint.setColor(color); }
    private void stroke(int color, float width) {
        paint.setStyle(Paint.Style.STROKE); paint.setStrokeWidth(Math.max(1, width));
        paint.setStrokeCap(Paint.Cap.ROUND); paint.setColor(color);
    }
}
