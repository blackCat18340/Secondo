package com.screenbridge.client;

import android.content.Context;
import android.graphics.Path;
import android.graphics.RectF;

import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.util.HashMap;
import java.util.Locale;
import java.util.Map;

/**
 * The deck's icons, from the same file the desktop draws.
 *
 * <p>These used to be hand-written Canvas calls here and Segoe Fluent Icons
 * code points on Windows: two sets of artwork for one set of names, so the
 * same key looked like two different buttons depending on which screen it was
 * on. The check that was supposed to catch it only compared the names.
 *
 * <p>Now both sides read assets/deck-icons.json, which is Phosphor Icons in
 * the fill weight (MIT). Segoe Fluent could not be the shared source whatever
 * we did with it: Microsoft's own documentation says "you may not ship it to
 * another platform".
 */
final class DeckIcons {
    /** The grid every drawing is laid out on. */
    private static final float DESIGN = 256f;

    /**
     * How much of the icon's nominal size the ink actually takes.
     *
     * <p>Measured from the drawings these replaced: a play triangle ran to
     * 0.62 of the half-size and a pause bar to 0.65, so the ink was about
     * two thirds of the space the icon was given. Fitting the ink to the
     * whole of it instead made every key look like it was shouting. The
     * desktop uses the same fraction.
     */
    static final float INK_RATIO = 0.65f;

    private static Map<String, String> drawings;
    private static final Map<String, Path> PARSED = new HashMap<>();

    private DeckIcons() {
    }

    static synchronized void load(Context context) {
        if (drawings != null) {
            return;
        }
        drawings = new HashMap<>();
        try (InputStream in = context.getAssets().open("deck-icons.json")) {
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buffer = new byte[8192];
            int read;
            while ((read = in.read(buffer)) > 0) {
                out.write(buffer, 0, read);
            }
            JSONObject icons = new JSONObject(out.toString("UTF-8"))
                .getJSONObject("icons");
            for (java.util.Iterator<String> names = icons.keys(); names.hasNext(); ) {
                String name = names.next();
                drawings.put(name, icons.optString(name, ""));
            }
        } catch (Exception ignored) {
            // A deck with no icons still has its labels; it is not worth
            // taking the view down for.
        }
    }

    /** The drawing for a name, on its own 256 grid, or null. */
    static synchronized Path path(String icon) {
        if (drawings == null || icon == null) {
            return null;
        }
        String name = icon.toLowerCase(Locale.ROOT);
        Path cached = PARSED.get(name);
        if (cached != null) {
            return cached;
        }
        String data = drawings.get(name);
        if (data == null || data.isEmpty()) {
            return null;
        }
        Path path = SvgPathParser.parse(data);
        // A path with a coordinate that is not a number takes the whole
        // process down inside Skia, with no Java stack to show for it. One
        // bad drawing is worth a missing icon, not a dead app.
        RectF bounds = new RectF();
        path.computeBounds(bounds, true);
        if (!finite(bounds) || bounds.width() <= 0 && bounds.height() <= 0) {
            android.util.Log.w("ScreenBridge", "deck icon '" + name + "' is not drawable");
            return null;
        }
        PARSED.put(name, path);
        return path;
    }

    /**
     * A drawing of a given ink height, sitting on a baseline.
     *
     * <p>Fitting by the longer edge centres the ink, which is right inside a
     * key and wrong on a row of navigation marks: a house is wider than it is
     * tall, so fitting it that way left it short and floating above the line
     * the chevrons sit on. Here the height is the height asked for and the
     * bottom is where it is put, whatever the drawing's proportions.
     */
    static Path onBaseline(String icon, float centreX, float bottomY, float height) {
        Path shape = path(icon);
        if (shape == null || height <= 0) {
            return null;
        }
        Path drawn = new Path(shape);
        RectF ink = new RectF();
        drawn.computeBounds(ink, true);
        if (ink.height() <= 0) {
            return null;
        }
        float scale = height / ink.height();
        android.graphics.Matrix matrix = new android.graphics.Matrix();
        matrix.setTranslate(-ink.centerX(), -ink.bottom);
        matrix.postScale(scale, scale);
        matrix.postTranslate(centreX, bottomY);
        drawn.transform(matrix);
        return drawn;
    }

    private static boolean finite(RectF bounds) {
        return !Float.isNaN(bounds.left) && !Float.isInfinite(bounds.left)
            && !Float.isNaN(bounds.top) && !Float.isInfinite(bounds.top)
            && !Float.isNaN(bounds.right) && !Float.isInfinite(bounds.right)
            && !Float.isNaN(bounds.bottom) && !Float.isInfinite(bounds.bottom);
    }

    /**
     * Fits a drawing into a square of {@code size} centred on the key.
     *
     * <p>Fitted to the ink rather than to the 256 square, because none of
     * these shapes fills its square and a play triangle set by the square
     * reads smaller than the pause bars beside it. The desktop fits the same
     * way.
     */
    static synchronized Path fitted(String icon, float cx, float cy, float size) {
        // Under the same lock as the cache. The cached path is a handle on a
        // native object, and copying one while another thread is reading it
        // crashes inside Skia with nothing on the Java side to show for it.
        Path shape = path(icon);
        if (shape == null) {
            return null;
        }
        // Its own bounds, not a shared one: two threads measuring into the
        // same rectangle hand each other a torn result, and a scale computed
        // from that is a NaN that takes the process down inside Skia with no
        // Java stack to show for it.
        Path drawn = new Path(shape);
        RectF ink = new RectF();
        drawn.computeBounds(ink, true);
        float side = Math.max(ink.width(), ink.height());
        if (side <= 0) {
            return null;
        }
        float scale = size * INK_RATIO / side;
        if (!(scale > 0) || Float.isInfinite(scale)) {
            return null;
        }
        android.graphics.Matrix matrix = new android.graphics.Matrix();
        matrix.setTranslate(-ink.centerX(), -ink.centerY());
        matrix.postScale(scale, scale);
        matrix.postTranslate(cx, cy);
        drawn.transform(matrix);
        return drawn;
    }
}
