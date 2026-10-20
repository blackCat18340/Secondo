package com.screenbridge.client;

import android.content.Context;
import android.graphics.ImageDecoder;
import android.graphics.Matrix;
import android.graphics.drawable.Animatable;
import android.graphics.drawable.Drawable;
import android.media.MediaPlayer;
import android.net.Uri;
import android.view.View;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.VideoView;

import org.json.JSONObject;

import java.io.File;
import java.io.IOException;
import java.util.ArrayList;
import java.util.List;

/**
 * Draws a media panel composition: any number of stickers over an optional
 * covering background, bottom layer first.
 *
 * <p>Each layer is positioned by its centre and sized as a share of the
 * panel <em>width</em>; the height comes from the decoded asset's own
 * proportions. Turning the panel therefore moves and rescales layers but
 * never stretches them.
 */
final class MediaPanelView extends FrameLayout {
    private final List<Placed> placed = new ArrayList<>();
    private boolean active;
    private MediaWidgetView widgetView;

    MediaPanelView(Context context) {
        super(context);
        setBackgroundColor(0xff000000);
        setVisibility(View.INVISIBLE);
    }

    /**
     * Replaces everything on the panel. Paths line up with
     * {@code layout.layers} by index.
     */
    void showLayout(MediaPanelStore.Layout layout, List<String> paths)
        throws IOException {
        clearLayers();
        setBackgroundColor(layout.backgroundColor);
        if (layout.layers.size() != paths.size()) {
            throw new IOException("The media panel layout is incomplete");
        }
        for (int index = 0; index < layout.layers.size(); index++) {
            MediaPanelStore.Layer layer = layout.layers.get(index);
            placed.add(addLayer(layer, new File(paths.get(index))));
        }
        if (!layout.widgets.isEmpty()) {
            widgetView = new MediaWidgetView(getContext());
            widgetView.setWidgets(layout.widgets);
            addView(widgetView, new LayoutParams(1, 1));
        }
        active = true;
        setVisibility(View.VISIBLE);
        requestLayout();
    }

    boolean isActive() {
        return active;
    }

    void updateMetrics(JSONObject values) {
        if (active && widgetView != null) {
            widgetView.updateMetrics(values);
        }
    }

    void hideMedia() {
        active = false;
        clearLayers();
        setVisibility(View.INVISIBLE);
    }

    private Placed addLayer(MediaPanelStore.Layer layer, File file)
        throws IOException {
        if (layer.mime.startsWith("image/")) {
            Drawable drawable = ImageDecoder.decodeDrawable(
                ImageDecoder.createSource(file)
            );
            ImageView view = new ImageView(getContext());
            // A covering layer scales itself from its fit mode and focal
            // point; a sticker's box already matches its own shape, so it
            // simply fills that box.
            view.setScaleType(layer.cover
                ? ImageView.ScaleType.MATRIX
                : ImageView.ScaleType.FIT_XY);
            view.setImageDrawable(drawable);
            applyEffects(view, layer);
            addView(view, new LayoutParams(1, 1));
            if (drawable instanceof Animatable) {
                ((Animatable) drawable).start();
            }
            float ratio = drawable.getIntrinsicWidth() > 0
                && drawable.getIntrinsicHeight() > 0
                ? drawable.getIntrinsicWidth()
                    / (float) drawable.getIntrinsicHeight()
                : 1f;
            return new Placed(layer, view, ratio);
        }
        if (!layer.mime.startsWith("video/")) {
            throw new IOException("Unsupported media panel file type");
        }
        VideoView view = new VideoView(getContext());
        view.setOnPreparedListener(player -> {
            player.setLooping(true);
            player.setVolume(0f, 0f);
            player.setVideoScalingMode(
                MediaPlayer.VIDEO_SCALING_MODE_SCALE_TO_FIT_WITH_CROPPING
            );
            view.start();
        });
        view.setVideoURI(Uri.fromFile(file));
        applyEffects(view, layer);
        addView(view, new LayoutParams(1, 1));
        view.start();
        // A video reports its size only once prepared, so assume the panel's
        // own shape until then; cover layers never use the ratio anyway.
        return new Placed(layer, view, 0f);
    }

    /**
     * Rotation turns about the view centre, which is the same anchor the
     * layout uses, so the geometry needs no correction.
     */
    private static void applyEffects(View view, MediaPanelStore.Layer layer) {
        view.setAlpha(layer.opacity);
        view.setRotation(layer.rotation);
    }

    private void clearLayers() {
        for (Placed entry : placed) {
            if (entry.view instanceof ImageView) {
                ImageView image = (ImageView) entry.view;
                Drawable drawable = image.getDrawable();
                if (drawable instanceof Animatable) {
                    ((Animatable) drawable).stop();
                }
                image.setImageDrawable(null);
            } else if (entry.view instanceof VideoView) {
                ((VideoView) entry.view).stopPlayback();
            }
        }
        placed.clear();
        widgetView = null;
        removeAllViews();
    }

    @Override
    protected void onLayout(
        boolean changed,
        int left,
        int top,
        int right,
        int bottom
    ) {
        int width = right - left;
        int height = bottom - top;
        if (width <= 0 || height <= 0) {
            return;
        }
        for (Placed entry : placed) {
            MediaPanelStore.Layer layer = entry.layer;
            if (layer.cover) {
                entry.view.layout(0, 0, width, height);
                applyCoverMatrix(entry, width, height);
                continue;
            }
            float ratio = entry.ratio > 0
                ? entry.ratio
                : width / (float) height;
            // Sized against the short edge, which does not change when the
            // device turns, so a sticker keeps its physical size.
            int shortEdge = Math.min(width, height);
            int layerWidth = Math.max(1, Math.round(layer.width * shortEdge));
            int layerHeight = Math.max(1, Math.round(layerWidth / ratio));
            int centerX = Math.round(layer.centerX * width);
            int centerY = Math.round(layer.centerY * height);
            int x = centerX - layerWidth / 2;
            int y = centerY - layerHeight / 2;
            entry.view.layout(x, y, x + layerWidth, y + layerHeight);
        }
        if (widgetView != null) {
            widgetView.layout(0, 0, width, height);
        }
    }

    /**
     * Scales a covering layer into the panel by its fit mode and slides it
     * so the chosen focal point stays in view when cropping. This is the
     * behaviour a panel showing a single image has always had.
     */
    private static void applyCoverMatrix(Placed entry, int width, int height) {
        if (!(entry.view instanceof ImageView)) {
            // A covering video already crops through the scaling mode.
            return;
        }
        ImageView view = (ImageView) entry.view;
        Drawable drawable = view.getDrawable();
        if (drawable == null) {
            return;
        }
        float sourceWidth = drawable.getIntrinsicWidth();
        float sourceHeight = drawable.getIntrinsicHeight();
        if (sourceWidth <= 0 || sourceHeight <= 0) {
            return;
        }
        float scaleX;
        float scaleY;
        if ("fill".equals(entry.layer.fit)) {
            scaleX = width / sourceWidth;
            scaleY = height / sourceHeight;
        } else {
            float scale = "fit".equals(entry.layer.fit)
                ? Math.min(width / sourceWidth, height / sourceHeight)
                : Math.max(width / sourceWidth, height / sourceHeight);
            scaleX = scale;
            scaleY = scale;
        }
        Matrix matrix = new Matrix();
        matrix.setScale(scaleX, scaleY);
        matrix.postTranslate(
            (width - sourceWidth * scaleX) * entry.layer.centerX,
            (height - sourceHeight * scaleY) * entry.layer.centerY
        );
        view.setImageMatrix(matrix);
    }

    private static final class Placed {
        final MediaPanelStore.Layer layer;
        final View view;

        /** Source width divided by height; 0 when not known yet. */
        final float ratio;

        Placed(MediaPanelStore.Layer layer, View view, float ratio) {
            this.layer = layer;
            this.view = view;
            this.ratio = ratio;
        }
    }
}
