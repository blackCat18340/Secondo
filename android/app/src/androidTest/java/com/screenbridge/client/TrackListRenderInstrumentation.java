package com.screenbridge.client;

import android.app.Activity;
import android.app.Instrumentation;
import android.content.Context;
import android.content.res.Configuration;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.RectF;
import android.os.Bundle;
import android.os.SystemClock;
import android.view.MotionEvent;
import android.view.View;
import org.json.JSONArray;
import org.json.JSONObject;
import java.io.File;
import java.io.FileOutputStream;
import java.lang.reflect.Field;
import java.util.HashMap;
import java.util.Map;

public final class TrackListRenderInstrumentation extends Instrumentation {
    private int clicks;
    private String selected = "";
    private Throwable failure;
    private boolean monitorAudit;

    @Override public void onCreate(Bundle arguments) {
        monitorAudit = arguments != null && "true".equals(arguments.getString("monitorAudit"));
        super.onCreate(arguments); start();
    }
    @Override public void onStart() {
        Bundle result = new Bundle();
        runOnMainSync(() -> {
            try { verify(); }
            catch (Throwable error) { failure = error; }
        });
        if (failure == null) {
            result.putString("result", "PASS: compact unframed navigation, centered Home / Previous / dots / Next, touch targets, page changes and cancellation; circular scroll ball, thumb drag without track selection, direct swipe with inertia, rounded viewport and artwork pixels, native rendering (EN/ZH, portrait/landscape, large text), tap, scroll retention, cancellation, automatic pagination and duplicate protection.");
            result.putString("screenshots", getTargetContext().getExternalFilesDir(null).getAbsolutePath());
            finish(Activity.RESULT_OK, result);
        } else {
            result.putString("result", failure.toString()); finish(Activity.RESULT_CANCELED, result);
        }
    }
    private void verify() throws Exception {
        // The deck first, so its pictures exist even if a later check throws.
        renderDeck(1080, 2400, "deck-portrait");
        renderDeck(2400, 1080, "deck-landscape");
        for (boolean english : new boolean[] { true, false }) {
            render(english, 2400, 1080, 1, "landscape");
            render(english, 1080, 2400, 1, "portrait");
            render(english, 1080, 1920, 2, "large-text");
        }
        verifyRoundedClipping();
        DeckPlaybackRenderChecks.run(this);
        DeckNavigationRenderChecks.run(this);
        if (monitorAudit) DeckMonitorRenderChecks.run(this);
    }

    /**
     * Draw the deck itself, so a change to a key can be looked at before it
     * ships. The now-playing key, a long title for the scrolling, and four
     * pages so the navigation has something to navigate.
     */
    private void renderDeck(int width, int height, String name) throws Exception {
        VirtualDeckView view = new VirtualDeckView(getTargetContext(), new VirtualDeckView.EventSink() {
            public void send(String id, String event, boolean active) { }
            public void sendLevel(String id, int level) { }
            public void sendColor(String id, String colour) { }
            public void sendTrack(String id, String row) { }
        });
        JSONObject nowPlaying = new JSONObject().put("id", "now").put("column", 0).put("row", 0)
            .put("columnSpan", 3).put("rowSpan", 2).put("action", "spotify").put("value", "nowPlaying");
        JSONObject plain = new JSONObject().put("id", "plain").put("column", 0).put("row", 2)
            .put("columnSpan", 1).put("rowSpan", 1).put("action", "hotkey").put("title", "Mute")
            .put("icon", "micoff").put("showTitle", true);
        JSONArray pages = new JSONArray();
        for (int page = 0; page < 4; page++) {
            JSONArray keys = new JSONArray();
            if (page == 0) keys.put(nowPlaying).put(plain);
            pages.put(new JSONObject().put("id", "page-" + page).put("buttons", keys));
        }
        JSONObject layout = new JSONObject().put("version", 3).put("columns", 3).put("rows", 3)
            .put("orientation", width > height ? "landscape" : "portrait")
            .put("displayLanguage", "zh-TW").put("pages", pages);
        view.showLayout(VirtualDeckLayout.from(layout), new HashMap<>());

        // A cover to stand in for the album art.
        Bitmap cover = Bitmap.createBitmap(300, 300, Bitmap.Config.ARGB_8888);
        Canvas canvas = new Canvas(cover);
        canvas.drawColor(0xFF7A3B2E);
        Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
        paint.setColor(0xFFE8C27F);
        canvas.drawCircle(150, 150, 90, paint);
        java.io.ByteArrayOutputStream raw = new java.io.ByteArrayOutputStream();
        cover.compress(Bitmap.CompressFormat.PNG, 100, raw);
        String encoded = android.util.Base64.encodeToString(raw.toByteArray(), android.util.Base64.NO_WRAP);

        view.applyState("now", true, true,
            "What'd I Miss - Original Broadway Cast Recording",
            "Daveed Diggs, Leslie Odom Jr., Lin-Manuel Miranda",
            "", encoded, "", -1, 0.37, null, null);
        view.measure(View.MeasureSpec.makeMeasureSpec(width, View.MeasureSpec.EXACTLY),
            View.MeasureSpec.makeMeasureSpec(height, View.MeasureSpec.EXACTLY));
        view.layout(0, 0, width, height);
        save(view, width, height, name + ".png");
        cover.recycle();
    }

    private void verifyRoundedClipping() throws Exception {
        VirtualDeckView owner = new VirtualDeckView(getTargetContext(), new VirtualDeckView.EventSink() {
            public void send(String id, String event, boolean active) { }
            public void sendLevel(String id, int level) { }
            public void sendColor(String id, String colour) { }
            public void sendTrack(String id, String row) { }
        });
        String url = "https://i.scdn.co/image/rounded-fixture";
        @SuppressWarnings("unchecked") Map<String, Bitmap> covers = (Map<String, Bitmap>) fieldStatic(VirtualDeckTrackList.class, "COVERS");
        Bitmap cover = Bitmap.createBitmap(96, 96, Bitmap.Config.ARGB_8888); cover.eraseColor(Color.MAGENTA); covers.put(url, cover);
        JSONObject key = new JSONObject().put("id", "rounding").put("control", "trackList")
            .put("column", 0).put("row", 0)
            .put("trackCoverSize", 40).put("trackFontSize", 18).put("trackShowArtist", true);
        VirtualDeckLayout.Button button = VirtualDeckLayout.from(new JSONObject().put("version", 3)
            .put("columns", 3).put("rows", 3)
            .put("pages", new JSONArray().put(new JSONObject().put("id", "main").put("buttons", new JSONArray().put(key)))))
            .defaultProfile().pages.get(0).buttons.get(0);
        VirtualDeckTrackList face = new VirtualDeckTrackList(owner, true);
        JSONArray rows = new JSONArray();
        for (int i = 0; i < 5; i++) rows.put(new JSONObject().put("id", "row-" + i)
            .put("imageUrl", url).put("current", true).put("playing", true));
        face.update(new JSONObject().put("rows", rows));
        Bitmap bitmap = Bitmap.createBitmap(600, 600, Bitmap.Config.ARGB_8888);
        for (float cell : new float[] { 96, 192 }) {
            RectF bounds = new RectF(10, 10, 590, 590);
            Canvas canvas = new Canvas(bitmap); bitmap.eraseColor(Color.TRANSPARENT); face.draw(canvas, bounds, cell, button);
            RectF art = (RectF) field(face, "art");
            // The last rendered row may be partially below the viewport; use the first row's centre instead.
            RectF viewport = (RectF) field(face, "viewport");
            float coverSize = art.width(), rowHeight = (Float) field(face, "rowHeight");
            float contentPadding = (Float) field(face, "contentPadding");
            float border = Math.max(1, cell * VirtualDeckStyle.BORDER_RATIO);
            if (Math.abs(viewport.top - bounds.top - border) > .1f
                || Math.abs(viewport.bottom - bounds.bottom + border) > .1f)
                throw new AssertionError("Scroll viewport has a square inset clipping edge inside the frame");
            int artX = (int) art.left, artY = (int) (viewport.top + contentPadding + (rowHeight - coverSize) / 2);
            if (bitmap.getPixel(artX, artY) == Color.MAGENTA
                || bitmap.getPixel(artX + (int) coverSize / 2, artY + (int) coverSize / 2) != Color.MAGENTA)
                throw new AssertionError("Artwork was not rendered with rounded corners");
            Field offset = face.getClass().getDeclaredField("offset"); offset.setAccessible(true);
            offset.setFloat(face, rowHeight / 4);
            bitmap.eraseColor(Color.TRANSPARENT); face.draw(canvas, bounds, cell, button);
            int left = (int) Math.ceil(viewport.left), right = (int) Math.floor(viewport.right) - 1;
            int top = (int) Math.ceil(viewport.top), bottom = (int) Math.floor(viewport.bottom) - 1;
            for (int[] point : new int[][] { { left, top }, { right, top }, { left, bottom }, { right, bottom } })
                if (Color.alpha(bitmap.getPixel(point[0], point[1])) > 10)
                    throw new AssertionError("Scrolled list exposed a square viewport corner");
            offset.setFloat(face, rowHeight * .7f);
            bitmap.eraseColor(Color.TRANSPARENT); face.draw(canvas, bounds, cell, button);
            float croppedTop = Math.max(viewport.top,
                viewport.top + contentPadding + (rowHeight - coverSize) / 2 - rowHeight * .7f);
            float croppedBottom = Math.min(viewport.bottom,
                viewport.top + contentPadding + (rowHeight + coverSize) / 2 - rowHeight * .7f);
            if (croppedBottom > croppedTop + 4) {
                int cropX = (int) Math.ceil(art.left), cropY = (int) Math.ceil(croppedTop);
                int centerX = (int) (art.left + coverSize / 2), centerY = (int) ((croppedTop + croppedBottom) / 2);
                if (bitmap.getPixel(cropX, cropY) == Color.MAGENTA
                    || bitmap.getPixel(centerX, centerY) != Color.MAGENTA)
                    throw new AssertionError("Partly visible artwork regained a square corner or lost its visible centre");
            }
            offset.setFloat(face, 0);
        }
        bitmap.recycle(); face.cancel(); owner.disconnect();
    }

    private Object fieldStatic(Class<?> type, String name) throws Exception {
        Field field = type.getDeclaredField(name); field.setAccessible(true); return field.get(null);
    }
    private void render(boolean english, int width, int height, float fontScale, String name) throws Exception {
        Configuration configuration = new Configuration(getTargetContext().getResources().getConfiguration());
        configuration.fontScale = fontScale;
        Context context = getTargetContext().createConfigurationContext(configuration);
        VirtualDeckView view = new VirtualDeckView(context, new VirtualDeckView.EventSink() {
            public void send(String id, String event, boolean active) { throw new AssertionError("List sent a key press"); }
            public void sendLevel(String id, int level) { throw new AssertionError("List sent a fader value"); }
            public void sendColor(String id, String colour) { throw new AssertionError("List sent a colour"); }
            public void sendTrack(String id, String row) { clicks++; selected = row; }
        });
        JSONObject button = new JSONObject().put("id", "songs").put("column", 0).put("row", 0)
            .put("columnSpan", 3).put("rowSpan", 3).put("control", "trackList").put("action", "spotify").put("value", "trackList")
            .put("trackFontSize", 18).put("trackCoverSize", 40).put("trackShowArtist", true);
        JSONObject layout = new JSONObject().put("version", 3).put("columns", 3).put("rows", 3)
            .put("orientation", width > height ? "landscape" : "portrait").put("displayLanguage", english ? "en-US" : "zh-TW")
            .put("pages", new JSONArray().put(new JSONObject().put("id", "main").put("buttons", new JSONArray().put(button))));
        view.showLayout(VirtualDeckLayout.from(layout), new HashMap<>());
        JSONObject state = new JSONObject(); JSONArray rows = new JSONArray();
        String[] titles = { "Midnight City", "Instant Crush", "Intro", "A Moment Apart", "Something About Us", "Nightcall" };
        String[] artists = { "M83", "Daft Punk · Julian Casablancas", "The xx", "ODESZA", "Daft Punk", "Kavinsky" };
        Field coversField = VirtualDeckTrackList.class.getDeclaredField("COVERS"); coversField.setAccessible(true);
        @SuppressWarnings("unchecked") Map<String, Bitmap> covers = (Map<String, Bitmap>) coversField.get(null);
        for (int i = 0; i < 40; i++) {
            String image = "https://i.scdn.co/image/native-fixture-" + i;
            Bitmap cover = Bitmap.createBitmap(96, 96, Bitmap.Config.ARGB_8888);
            Canvas canvas = new Canvas(cover); Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
            canvas.drawColor(new int[] { 0xFF176285, 0xFF8E4357, 0xFF445538, 0xFF846E3E }[i % 4]);
            paint.setColor(0x88F0E0D1); canvas.drawCircle(54, 48, 28, paint);
            paint.setColor(0xAA141C23); paint.setStrokeWidth(13); canvas.drawLine(0, 83, 96, 21, paint);
            covers.put(image, cover);
            rows.put(new JSONObject().put("id", "song-" + i).put("title", titles[i % 6]).put("artist", artists[i % 6])
                .put("imageUrl", image).put("current", i == 0).put("playing", i == 0).put("next", i == 1).put("enabled", true));
        }
        state.put("contextId", "playlist-a").put("rows", rows).put("hasMore", true);
        view.applyState("songs", false, true, "", "", "", "", "", -1, -1, null, state);
        view.measure(View.MeasureSpec.makeMeasureSpec(width, View.MeasureSpec.EXACTLY), View.MeasureSpec.makeMeasureSpec(height, View.MeasureSpec.EXACTLY));
        view.layout(0, 0, width, height);
        save(view, width, height, "tracks-" + (english ? "en-" : "zh-") + name + ".png");
        Field listsField = VirtualDeckView.class.getDeclaredField("trackLists"); listsField.setAccessible(true);
        @SuppressWarnings("unchecked") Map<String, VirtualDeckTrackList> lists = (Map<String, VirtualDeckTrackList>) listsField.get(view);
        VirtualDeckTrackList face = lists.get("songs");
        RectF viewport = (RectF) field(face, "viewport");
        float rowHeight = (Float) field(face, "rowHeight");
        float x = viewport.centerX(), y = viewport.top + rowHeight / 2;
        int before = clicks;
        RectF ball = (RectF) field(face, "scrollBall");
        if (Math.abs(ball.width() - ball.height()) > .1f) throw new AssertionError("Scroll ball is not circular");
        float ballX = ball.centerX(), ballY = ball.centerY();
        touch(view, MotionEvent.ACTION_DOWN, ballX, ballY);
        touch(view, MotionEvent.ACTION_MOVE, ballX, viewport.centerY());
        touch(view, MotionEvent.ACTION_UP, ballX, viewport.centerY());
        if (clicks != before || (Float) field(face, "offset") < 100) throw new AssertionError("Thumb drag played a song or did not scroll");
        Field resetOffset = face.getClass().getDeclaredField("offset"); resetOffset.setAccessible(true); resetOffset.setFloat(face, 0);
        save(view, width, height, "tracks-" + (english ? "en-" : "zh-") + name + ".png");
        touch(view, MotionEvent.ACTION_DOWN, x, y); touch(view, MotionEvent.ACTION_UP, x, y);
        if (clicks != before + 1 || !selected.equals("song-0")) throw new AssertionError("Tap selected wrong track");
        touch(view, MotionEvent.ACTION_DOWN, x, y + rowHeight);
        touch(view, MotionEvent.ACTION_MOVE, x, y + rowHeight - 100);
        touch(view, MotionEvent.ACTION_CANCEL, x, y);
        if (clicks != before + 1 || (Float) field(face, "offset") < 1) throw new AssertionError("Scroll played a song or did not move");
        android.widget.OverScroller inertialScroll = (android.widget.OverScroller) field(face, "scroller");
        long down = SystemClock.uptimeMillis();
        timedTouch(view, MotionEvent.ACTION_DOWN, x, viewport.centerY() + 100, down, down);
        timedTouch(view, MotionEvent.ACTION_MOVE, x, viewport.centerY(), down, down + 16);
        timedTouch(view, MotionEvent.ACTION_UP, x, viewport.centerY() - 100, down, down + 32);
        if (inertialScroll.isFinished() || clicks != before + 1) throw new AssertionError("Direct swipe lost inertia or selected a track");
        face.cancel();
        float offset = (Float) field(face, "offset");
        rows.getJSONObject(0).put("playing", false);
        view.applyState("songs", false, true, "", "", "", "", "", -1, -1, null, state);
        if (Math.abs((Float) field(face, "offset") - offset) > .1f) throw new AssertionError("State refresh reset scrolling");
        touch(view, MotionEvent.ACTION_DOWN, x, y); touch(view, MotionEvent.ACTION_CANCEL, x, y); touch(view, MotionEvent.ACTION_UP, x, y);
        if (clicks != before + 1) throw new AssertionError("Cancelled touch selected a song");
        Field position = face.getClass().getDeclaredField("offset"); position.setAccessible(true);
        float max = (Float) field(face, "maximum"); position.setFloat(face, max);
        save(view, width, height, "tracks-" + (english ? "en-" : "zh-") + name + "-bottom.png");
        if (!selected.equals("more") || clicks != before + 2) throw new AssertionError("Scrolling to the bottom did not request one page");
        save(view, width, height, "tracks-" + (english ? "en-" : "zh-") + name + "-bottom.png");
        view.applyState("songs", false, true, "", "", "", "", "", -1, -1, null, state);
        save(view, width, height, "tracks-" + (english ? "en-" : "zh-") + name + "-bottom.png");
        if (clicks != before + 2) throw new AssertionError("Drawing or refreshing the same page requested it again");
        rows.put(new JSONObject().put("id", "next-page").put("title", "Another song").put("artist", "Artist"));
        view.applyState("songs", false, true, "", "", "", "", "", -1, -1, null, state);
        save(view, width, height, "tracks-" + (english ? "en-" : "zh-") + name + "-bottom.png");
        if (clicks != before + 3 || !selected.equals("more")) throw new AssertionError("The next page could not be requested");
        state.put("hasMore", false);
        view.applyState("songs", false, true, "", "", "", "", "", -1, -1, null, state);
        save(view, width, height, "tracks-" + (english ? "en-" : "zh-") + name + "-bottom.png");
        if (clicks != before + 3) throw new AssertionError("Pagination continued past the last page");
        saveEdge(view, viewport, "tracks-" + (english ? "en-" : "zh-") + name + "-bottom-edge.png");
        state.put("contextId", "playlist-b");
        view.applyState("songs", false, true, "", "", "", "", "", -1, -1, null, state);
        if ((Float) field(face, "offset") != 0) throw new AssertionError("A new playback context retained the old scroll position");
        view.disconnect();
    }
    private Object field(Object value, String name) throws Exception {
        Field field = value.getClass().getDeclaredField(name); field.setAccessible(true); return field.get(value);
    }
    private void saveEdge(View view, RectF viewport, String name) throws Exception {
        float margin = Math.max(8, 4 * view.getResources().getDisplayMetrics().density);
        Bitmap bitmap = Bitmap.createBitmap((int) Math.ceil(viewport.width() + 2 * margin),
            (int) Math.ceil(Math.min(240, viewport.height()) + 2 * margin), Bitmap.Config.ARGB_8888);
        Canvas canvas = new Canvas(bitmap);
        canvas.translate(-viewport.left + margin, -viewport.top + margin);
        view.draw(canvas);
        try (FileOutputStream stream = new FileOutputStream(new File(getTargetContext().getExternalFilesDir(null), name))) {
            bitmap.compress(Bitmap.CompressFormat.PNG, 100, stream);
        }
        bitmap.recycle();
    }
    private void touch(View view, int action, float x, float y) {
        long now = SystemClock.uptimeMillis();
        timedTouch(view, action, x, y, now, now);
    }
    private void timedTouch(View view, int action, float x, float y, long down, long now) {
        MotionEvent event = MotionEvent.obtain(down, now, action, x, y, 0); view.onTouchEvent(event); event.recycle();
    }
    private void save(View view, int width, int height, String name) throws Exception {
        Bitmap bitmap = Bitmap.createBitmap(width, height, Bitmap.Config.ARGB_8888); view.draw(new Canvas(bitmap));
        File output = new File(getTargetContext().getExternalFilesDir(null), name);
        try (FileOutputStream stream = new FileOutputStream(output)) { bitmap.compress(Bitmap.CompressFormat.PNG, 100, stream); }
        bitmap.recycle();
    }
}
