package com.screenbridge.client;

import android.app.Instrumentation;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.RectF;
import android.os.SystemClock;
import android.util.Base64;
import android.view.MotionEvent;
import android.view.View;
import org.json.JSONArray;
import org.json.JSONObject;
import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.lang.reflect.Field;
import java.util.Map;

final class DeckPlaybackRenderChecks {
    static void run(Instrumentation test) throws Exception {
        for (boolean english : new boolean[] {true, false}) {
            render(test, english, 2400, 1080);
            render(test, english, 1080, 2400);
        }
    }
    private static void render(Instrumentation test, boolean english, int width, int height) throws Exception {
        final int[] press = {0}, level = {-1};
        VirtualDeckView view = new VirtualDeckView(test.getTargetContext(), new VirtualDeckView.EventSink() {
            public void send(String id, String event, boolean active) { press[0]++; }
            public void sendLevel(String id, int value) { level[0] = value; }
            public void sendColor(String id, String color) { }
            public void sendTrack(String id, String row) { }
        });
        JSONObject now = key("now", 0, 0, 3, 2, "spotifynow").put("value", "nowplaying");
        JSONObject play = key("play", 1, 2, 1, 1, "pause").put("toggle", true);
        JSONObject previous = key("previous", 0, 2, 1, 1, "previous");
        JSONObject next = key("next", 2, 2, 1, 1, "next");
        JSONObject list = key("songs", 3, 0, 3, 3, "spotifynow").put("control", "trackList");
        JSONObject playlist = key("playlist", 6, 0, 1, 1, "playlist").put("toggle", true);
        JSONArray buttons = new JSONArray().put(now).put(play).put(previous).put(next).put(list).put(playlist);
        JSONObject main = new JSONObject().put("id", "main").put("buttons", buttons);
        JSONObject layout = new JSONObject().put("version", 3).put("displayLanguage", english ? "en-US" : "zh-TW")
            .put("columns", 8).put("rows", 3).put("pages", new JSONArray().put(main)
                .put(new JSONObject().put("id", "other").put("buttons", new JSONArray())));
        view.showLayout(VirtualDeckLayout.from(layout), java.util.Collections.emptyMap());
        Bitmap art = Bitmap.createBitmap(120, 120, Bitmap.Config.ARGB_8888); art.eraseColor(0xFF806A33);
        Canvas cover = new Canvas(art); android.graphics.Paint paint = new android.graphics.Paint();
        paint.setColor(0xFFFFDE91); cover.drawCircle(60, 52, 32, paint);
        ByteArrayOutputStream data = new ByteArrayOutputStream(); art.compress(Bitmap.CompressFormat.PNG, 100, data);
        String image = Base64.encodeToString(data.toByteArray(), Base64.NO_WRAP);
        String title = english ? "Something About Us — Live from Paris" : "關於我們的故事 — 巴黎現場演出";
        view.applyState("now", true, true, title, "Daft Punk", "spotifynow", image, "", -1, .42, null, null);
        view.applyState("play", true, true, "", "", "pause", "", "", -1, -1, null, null);
        view.applyState("playlist", true, true, "", "", "playlist", image, "", -1, -1, null, null);
        JSONArray rows = new JSONArray();
        for (int i=0; i<12; i++) rows.put(new JSONObject().put("id", "track-"+i)
            .put("title", i == 0 ? "Something About Us" : "Digital Love "+i).put("artist", "Daft Punk")
            .put("current", i==0).put("playing", i==0));
        view.applyState("songs", false, true, "", "", "", "", "", -1, -1, null,
            new JSONObject().put("contextId", "music").put("rows", rows));
        view.measure(View.MeasureSpec.makeMeasureSpec(width, View.MeasureSpec.EXACTLY), View.MeasureSpec.makeMeasureSpec(height, View.MeasureSpec.EXACTLY));
        view.layout(0, 0, width, height);
        Bitmap output = Bitmap.createBitmap(width, height, Bitmap.Config.ARGB_8888); view.draw(new Canvas(output));
        @SuppressWarnings("unchecked") Map<String, RectF> bars = (Map<String, RectF>) field(view, "seekBars");
        RectF bar = bars.get("now");
        if (bar == null || bar.width() < width * .2) throw new AssertionError("Progress bar is not below the entire music tile");
        touch(view, MotionEvent.ACTION_DOWN, bar.left + bar.width()*.2f, bar.centerY());
        touch(view, MotionEvent.ACTION_MOVE, bar.left + bar.width()*.75f, bar.centerY());
        touch(view, MotionEvent.ACTION_UP, bar.left + bar.width()*.75f, bar.centerY());
        if (level[0] != 75 || press[0] != 0) throw new AssertionError("Scrub did not send 75% or triggered play/pause");
        @SuppressWarnings("unchecked") Map<String, Object> states = (Map<String, Object>) field(view, "keyStates");
        Object originalImage = field(states.get("now"), "image");
        view.applyState("now", true, true, title, "Daft Punk", "spotifynow", "", "", -1, .45, null, null);
        if (field(states.get("now"), "image") != originalImage) throw new AssertionError("Same-track metadata erased cover");
        RectF home = (RectF) field(view, "navHome");
        RectF forward = (RectF) field(view, "navNext");
        if (Math.abs((home.left + forward.right) / 2 - width / 2f) > 1)
            throw new AssertionError("The navigation controls themselves are not centred");
        if (Math.abs(forward.bottom - height) > 1)
            throw new AssertionError("Navigation is not docked to the bottom edge");
        java.lang.reflect.Method activate = VirtualDeckView.class.getDeclaredMethod("activate", VirtualDeckLayout.Button.class, String.class);
        activate.setAccessible(true);
        activate.invoke(view, viewLayout(view).defaultProfile().pages.get(0).buttons.get(1), "press");
        if (!(Boolean) field(states.get("play"), "active")) throw new AssertionError("Spotify control guessed a paused state before host response");
        view.applyState("playlist", true, true, "", "", "spotifyrepeat", "", "", -1, -1, null, null);
        activate.invoke(view, viewLayout(view).defaultProfile().pages.get(0).buttons.get(5), "press");
        if (!(Boolean) field(states.get("playlist"), "active")) throw new AssertionError("Repeat click flashes OFF while waiting for single-track repeat");
        view.applyState("playlist", true, true, "", "", "repeatone", "", "", -1, -1, null, null);
        if (!(Boolean) field(states.get("playlist"), "active")) throw new AssertionError("Single-track repeat is not ON");
        view.applyState("play", false, true, "", "", "play", "", "", -1, -1, null, null);
        if ((Boolean) field(states.get("play"), "active")) throw new AssertionError("Host paused state not applied");
        view.applyState("play", true, true, "", "", "pause", "", "", -1, -1, null, null);
        view.draw(new Canvas(output));
        File file = new File(test.getTargetContext().getExternalFilesDir(null), "music-"+(english?"en":"zh")+"-"+(width>height?"landscape":"portrait")+".png");
        try (FileOutputStream stream = new FileOutputStream(file)) { output.compress(Bitmap.CompressFormat.PNG, 100, stream); }
        output.recycle(); art.recycle(); view.disconnect();
    }
    private static VirtualDeckLayout viewLayout(VirtualDeckView view) throws Exception { return (VirtualDeckLayout) field(view, "layout"); }
    private static JSONObject key(String id, int col, int row, int cols, int rows, String icon) throws Exception {
        return new JSONObject().put("id", id).put("column", col).put("row", row).put("columnSpan", cols).put("rowSpan", rows)
            .put("icon", icon).put("action", "spotify");
    }
    private static Object field(Object target, String name) throws Exception { Field f=target.getClass().getDeclaredField(name); f.setAccessible(true); return f.get(target); }
    private static void touch(VirtualDeckView view, int action, float x, float y) {
        long now=SystemClock.uptimeMillis(); MotionEvent event=MotionEvent.obtain(now, now, action, x, y, 0); view.dispatchTouchEvent(event); event.recycle();
    }
}
