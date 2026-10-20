package com.screenbridge.client;

import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RectF;
import android.graphics.Typeface;
import android.text.TextUtils;
import android.text.TextPaint;
import android.view.MotionEvent;
import android.view.VelocityTracker;
import android.view.ViewConfiguration;
import android.widget.OverScroller;
import org.json.JSONArray;
import org.json.JSONObject;
import java.net.HttpURLConnection;
import java.net.URL;
import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

final class VirtualDeckTrackList {
    private static final int INK = 0xFFF0F3F5, MUTED = 0xFF97A4AA, GREEN = 0xFF1DD760;
    private static final ExecutorService ARTWORK = Executors.newFixedThreadPool(3);
    private static final Map<String, Bitmap> COVERS = Collections.synchronizedMap(new LinkedHashMap<String, Bitmap>(128, .75f, true) {
        @Override protected boolean removeEldestEntry(Map.Entry<String, Bitmap> entry) { return size() > 128; }
    });
    private static final Set<String> FETCHING = ConcurrentHashMap.newKeySet();
    private static final Map<String, Long> RETRY_AFTER = new ConcurrentHashMap<>();
    private final VirtualDeckView owner;
    private final VirtualDeckListGesture gesture;
    // Long enough to read as a movement, short enough not to be a wait.
    private static final int SETTLE_MS = 220;
    private final OverScroller scroller;
    private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final TextPaint text = new TextPaint(Paint.ANTI_ALIAS_FLAG);
    private final RectF viewport = new RectF();
    private final RectF art = new RectF();
    private final RectF visibleArt = new RectF();
    private final RectF scrollBall = new RectF();
    private final RectF scrollHit = new RectF();
    private final Path viewportClip = new Path();
    private final Path artworkClip = new Path();
    private final ArrayList<JSONObject> rows = new ArrayList<>();
    private final boolean english;
    private float offset, rowHeight, maximum;
    // A lift of the finger leaves the list between two songs; this is the
    // cue to settle onto one.
    private boolean settling;
    private float contentPadding;
    private float scrollGrab;
    private boolean draggingScroll;
    private boolean more;
    private String message = "loading";
    private String lastError = "";
    private String pressed = "";
    private String requestedPage = "";
    private String contextId = "";
    private VelocityTracker velocity;

    VirtualDeckTrackList(VirtualDeckView owner, boolean english) {
        this.owner = owner; this.english = english;
        gesture = new VirtualDeckListGesture(ViewConfiguration.get(owner.getContext()).getScaledTouchSlop());
        scroller = new OverScroller(owner.getContext());
    }
    void update(JSONObject state) {
        String context = state.optString("contextId", "");
        if (!contextId.equals(context)) {
            cancel(); offset = 0; requestedPage = ""; contextId = context;
        }
        rows.clear();
        JSONArray source = state.optJSONArray("rows");
        if (source != null) for (int i = 0; i < source.length(); i++) {
            JSONObject row = source.optJSONObject(i);
            if (row != null) rows.add(row);
        }
        more = state.optBoolean("hasMore", false);
        message = state.optString("message", "");
        String error = state.optString("error", "");
        if (!lastError.isEmpty() && error.isEmpty()) requestedPage = "";
        if (!error.isEmpty()) more = false;
        if (!error.isEmpty() && !error.equals(lastError))
            android.widget.Toast.makeText(owner.getContext(), error, android.widget.Toast.LENGTH_LONG).show();
        lastError = error;
        owner.invalidate();
    }
    void draw(Canvas canvas, RectF bounds, float cell, VirtualDeckLayout.Button button) {
        float density = owner.getResources().getDisplayMetrics().density;
        float scale = cell / 96f;
        float font = Math.max(12 * density * owner.getResources().getConfiguration().fontScale, button.trackFontSize * scale);
        float cover = Math.max(24 * density, button.trackCoverSize * scale);
        float padding = Math.max(4 * density, 8 * scale);
        contentPadding = padding;
        float border = Math.max(1, cell * VirtualDeckStyle.BORDER_RATIO);
        viewport.set(bounds); viewport.inset(border, border);
        rowHeight = Math.max(48 * density, Math.max(cover + 8 * scale, font * (button.trackShowArtist ? 2.4f : 1.6f)));
        maximum = rows.isEmpty() ? 0 : Math.max(0, rows.size() * rowHeight + 2 * padding - viewport.height());
        if (scroller.computeScrollOffset()) {
            offset = scroller.getCurrY(); owner.postInvalidateOnAnimation();
        } else if (settling) {
            // A row is a row: a list left halfway through one reads as two
            // half songs, and the song you meant to tap is the one cut off
            // by the edge. Settle onto the nearest row instead.
            settling = false;
            float target = settleTarget(offset, rowHeight, maximum);
            if (Math.abs(target - offset) > .5f) {
                scroller.startScroll(0, Math.round(offset), 0, Math.round(target - offset), SETTLE_MS);
                owner.postInvalidateOnAnimation();
            } else {
                offset = target;
            }
        }
        offset = Math.max(0, Math.min(maximum, offset));
        float diameter = Math.max(12 * density, 12 * scale);
        float scrollInset = diameter / 2 + 2 * scale;
        float scrollTop = viewport.top + scrollInset;
        float scrollBottom = Math.max(scrollTop, viewport.bottom - scrollInset);
        float scrollY = scrollTop + (maximum > 0 ? offset / maximum : 0) * (scrollBottom - scrollTop);
        float scrollX = viewport.right - scrollInset;
        scrollBall.set(scrollX - diameter / 2, scrollY - diameter / 2, scrollX + diameter / 2, scrollY + diameter / 2);
        scrollHit.set(viewport.right - Math.max(24 * density, diameter + 8 * scale), viewport.top, viewport.right, viewport.bottom);
        float radius = Math.max(0, cell * VirtualDeckStyle.CORNER_RATIO
            - border);
        viewportClip.rewind();
        viewportClip.addRoundRect(viewport, radius, radius, Path.Direction.CW);
        int saved = canvas.save(); canvas.clipPath(viewportClip);
        int start = Math.max(0, (int) ((offset - padding) / rowHeight));
        int end = Math.min(rows.size(), (int) ((offset + viewport.height() - padding) / rowHeight) + 1);
        for (int i = start; i < end; i++) {
            JSONObject row = rows.get(i);
            float y = viewport.top + padding + i * rowHeight - offset;
            boolean enabled = row.optBoolean("enabled", true);
            boolean playing = row.optBoolean("current", false) && row.optBoolean("playing", false);
            if (playing) {
                paint.setColor(0x1C1DD760);
                canvas.drawRoundRect(viewport.left + padding, y + 2 * scale, viewport.right - padding, y + rowHeight - 2 * scale, 5 * scale, 5 * scale, paint);
            }
            if (pressed.equals(row.optString("id")) && !gesture.isScrolling()) {
                paint.setColor(0x202B8EAB); canvas.drawRoundRect(viewport.left + padding, y, viewport.right - padding, y + rowHeight, 4 * scale, 4 * scale, paint);
            }
            art.set(viewport.left + padding + 6 * scale, y + (rowHeight - cover) / 2, viewport.left + padding + 6 * scale + cover, y + (rowHeight + cover) / 2);
            visibleArt.set(art);
            if (visibleArt.intersect(viewport)) {
                artworkClip.rewind();
                artworkClip.addRoundRect(visibleArt, 4 * scale, 4 * scale, Path.Direction.CW);
                int artworkSaved = canvas.save(); canvas.clipPath(artworkClip);
                paint.setColor(0xFF262F32); canvas.drawRoundRect(art, 4 * scale, 4 * scale, paint);
                Bitmap image = cover(row.optString("imageUrl", ""));
                paint.setAlpha(enabled ? 255 : 100);
                if (image != null) canvas.drawBitmap(image, null, art, paint);
                else {
                    paint.setColor(MUTED); paint.setStrokeWidth(Math.max(1, cover * .04f));
                    canvas.drawLine(art.centerX(), art.centerY() - cover * .18f, art.centerX(), art.centerY() + cover * .15f, paint);
                    canvas.drawLine(art.centerX(), art.centerY() - cover * .18f, art.centerX() + cover * .16f, art.centerY() - cover * .23f, paint);
                    canvas.drawOval(art.centerX() - cover * .13f, art.centerY() + cover * .08f,
                        art.centerX() + cover * .01f, art.centerY() + cover * .19f, paint);
                }
                canvas.restoreToCount(artworkSaved);
            }
            float left = art.right + 8 * scale;
            float width = Math.max(0, (maximum > 0 ? scrollHit.left : viewport.right - padding) - left - 6 * scale);
            text.setTextAlign(Paint.Align.LEFT);
            text.setTextSize(font); text.setColor(playing ? GREEN : INK); text.setAlpha(enabled ? 255 : 100);
            text.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
            boolean second = button.trackShowArtist && !row.optString("artist", "").isEmpty();
            float baseline = y + rowHeight / 2 - (text.ascent() + text.descent()) / 2 - (second ? font * .45f : 0);
            canvas.drawText(TextUtils.ellipsize(row.optString("title", ""), text, width, TextUtils.TruncateAt.END).toString(), left, baseline, text);
            if (second) {
                text.setTextSize(Math.max(10 * density, font * .78f)); text.setColor(MUTED); text.setTypeface(Typeface.DEFAULT);
                canvas.drawText(TextUtils.ellipsize(row.optString("artist", ""), text, width, TextUtils.TruncateAt.END).toString(), left, baseline + font * 1.15f, text);
            }
        }
        if (rows.isEmpty() && !message.isEmpty()) {
            text.setColor(MUTED); text.setTextSize(font); text.setTextAlign(Paint.Align.LEFT);
            String caption = caption(message);
            canvas.drawText(TextUtils.ellipsize(caption, text, viewport.width() - 2 * padding, TextUtils.TruncateAt.END).toString(), viewport.left + padding, viewport.top - text.ascent() + padding, text);
        }
        if (maximum > 0) {
            paint.setColor(draggingScroll ? INK : MUTED);
            canvas.drawCircle(scrollBall.centerX(), scrollBall.centerY(), diameter / 2, paint);
        }
        canvas.restoreToCount(saved);
        if (more && !rows.isEmpty() && viewport.height() > 0) {
            if (maximum - offset > Math.max(rowHeight * 2, viewport.height() * .5f)) requestedPage = "";
            else {
                String page = button.id + ":" + contextId + ":" + rows.size() + ":" + rows.get(0).optString("id") + ":" + rows.get(rows.size() - 1).optString("id");
                if (!page.equals(requestedPage)) {
                    requestedPage = page;
                    owner.requestTrackPage(button.id);
                }
            }
        }
    }
    String touch(MotionEvent event) {
        if (draggingScroll) {
            switch (event.getActionMasked()) {
                case MotionEvent.ACTION_MOVE: moveScrollBall(event.getY() - scrollGrab); break;
                case MotionEvent.ACTION_UP:
                    moveScrollBall(event.getY() - scrollGrab);
                    draggingScroll = false; settling = true;
                    owner.postInvalidateOnAnimation();
                    break;
                case MotionEvent.ACTION_POINTER_DOWN:
                case MotionEvent.ACTION_CANCEL: cancel(); break;
            }
            owner.invalidate(); return "";
        }
        switch (event.getActionMasked()) {
            case MotionEvent.ACTION_DOWN:
                cancel();
                if (maximum > 0 && scrollHit.contains(event.getX(), event.getY())) {
                    draggingScroll = true; settling = false;
                    float distance = event.getY() - scrollBall.centerY();
                    scrollGrab = Math.abs(distance) <= Math.max(scrollBall.width(), 24 * owner.getResources().getDisplayMetrics().density) / 2
                        ? distance : 0;
                    moveScrollBall(event.getY() - scrollGrab);
                    break;
                }
                scroller.forceFinished(true);
                if (velocity != null) velocity.recycle();
                velocity = VelocityTracker.obtain(); velocity.addMovement(event);
                pressed = hit(event.getX(), event.getY()); gesture.begin(event.getX(), event.getY(), pressed); break;
            case MotionEvent.ACTION_MOVE:
                if (velocity != null) velocity.addMovement(event);
                offset = Math.max(0, Math.min(maximum, offset + gesture.move(event.getX(), event.getY()))); break;
            case MotionEvent.ACTION_POINTER_DOWN:
            case MotionEvent.ACTION_CANCEL: cancel(); break;
            case MotionEvent.ACTION_UP:
                boolean scrolling = gesture.isScrolling();
                String selected = gesture.release(event.getX(), event.getY(), hit(event.getX(), event.getY()));
                pressed = "";
                // A slow drag ends with no fling to wait for, so it settles
                // from here.
                if (scrolling) settling = true;
                if (velocity != null) {
                    velocity.addMovement(event); velocity.computeCurrentVelocity(1000);
                    if (scrolling) {
                        scroller.fling(0, Math.round(offset), 0, Math.round(-velocity.getYVelocity()),
                            0, 0, 0, Math.round(maximum));
                        settling = true;
                    }
                    velocity.recycle(); velocity = null;
                }
                owner.postInvalidateOnAnimation(); return selected;
        }
        owner.invalidate(); return "";
    }
    // Where a list left between two songs belongs: on a row boundary, so
    // nothing is half shown at the top edge.
    //
    // The end of the list is the exception. There is no row boundary past
    // it, and rounding down there would cut the last song off instead --
    // so resting flush against the end counts as a place to settle, and
    // whichever of the two the finger left it nearer to wins.
    static float settleTarget(float offset, float rowHeight, float maximum) {
        if (rowHeight <= 0 || maximum <= 0) return 0;
        float row = Math.max(0, Math.min(maximum, Math.round(offset / rowHeight) * rowHeight));
        float here = Math.max(0, Math.min(maximum, offset));
        return Math.abs(maximum - here) < Math.abs(row - here) ? maximum : row;
    }

    void cancel() {
        draggingScroll = false; settling = false;
        gesture.cancel(); pressed = ""; scroller.forceFinished(true);
        if (velocity != null) { velocity.recycle(); velocity = null; }
    }
    private void moveScrollBall(float centerY) {
        float inset = viewport.right - scrollBall.centerX();
        float top = viewport.top + inset;
        float travel = viewport.height() - 2 * inset;
        offset = travel > 0 ? Math.max(0, Math.min(1, (centerY - top) / travel)) * maximum : 0;
    }
    private String hit(float x, float y) {
        if (!viewport.contains(x, y) || rowHeight <= 0) return "";
        float position = y - viewport.top + offset - contentPadding;
        if (position < 0) return "";
        int index = (int) (position / rowHeight);
        if (index < 0 || index >= rows.size()) return "";
        JSONObject row = rows.get(index);
        return row.optBoolean("enabled", true) ? row.optString("id", "") : "";
    }
    private String caption(String code) {
        switch (code) {
            case "disconnected": return english ? "Connect Spotify" : "請連接 Spotify";
            case "idle": return english ? "Start playback on this PC" : "電腦上的 Spotify 尚未播放";
            case "loading": return english ? "Loading tracks…" : "載入歌曲…";
            case "unavailable": return english ? "Track list unavailable" : "無法讀取歌曲清單";
            case "rateLimited": return english ? "Spotify is rate limiting requests. Retrying automatically." : "Spotify 暫時限制請求，稍後自動重試";
            case "quotaExceeded": return english ? "Spotify API quota exhausted. Local playback controls remain available." : "Spotify API 配額已用完。本機播放控制仍可使用。";
            default: return english ? "No tracks" : "沒有歌曲";
        }
    }
    private Bitmap cover(String address) {
        if (!(address.startsWith("https://i.scdn.co/") || address.startsWith("https://mosaic.scdn.co/")
            || address.startsWith("https://image-cdn-ak.spotifycdn.com/"))) return null;
        Bitmap cached = COVERS.get(address);
        if (cached != null) return cached;
        if (!address.startsWith("https://") || RETRY_AFTER.getOrDefault(address, 0L) > System.currentTimeMillis() || !FETCHING.add(address)) return null;
        ARTWORK.execute(() -> {
            HttpURLConnection connection = null;
            try {
                URL url = new URL(address);
                String host = url.getHost();
                if (!(host.endsWith(".scdn.co") || host.endsWith(".spotifycdn.com"))) return;
                connection = (HttpURLConnection) url.openConnection(); connection.setConnectTimeout(5000); connection.setReadTimeout(5000);
                connection.setInstanceFollowRedirects(false);
                if (connection.getResponseCode() != 200) throw new java.io.IOException("Artwork unavailable");
                ByteArrayOutputStream data = new ByteArrayOutputStream();
                try (InputStream input = connection.getInputStream()) {
                    byte[] block = new byte[4096]; int count;
                    while ((count = input.read(block)) != -1) {
                        if (data.size() + count > 512 * 1024) throw new java.io.IOException("Artwork too large");
                        data.write(block, 0, count);
                    }
                }
                byte[] bytes = data.toByteArray();
                BitmapFactory.Options dimensions = new BitmapFactory.Options(); dimensions.inJustDecodeBounds = true;
                BitmapFactory.decodeByteArray(bytes, 0, bytes.length, dimensions);
                if (dimensions.outWidth <= 0 || dimensions.outHeight <= 0 || dimensions.outWidth > 8192 || dimensions.outHeight > 8192) return;
                BitmapFactory.Options decode = new BitmapFactory.Options(); decode.inSampleSize = 1;
                while (dimensions.outWidth / decode.inSampleSize > 192 || dimensions.outHeight / decode.inSampleSize > 192) decode.inSampleSize *= 2;
                Bitmap bitmap = BitmapFactory.decodeByteArray(bytes, 0, bytes.length, decode);
                if (bitmap != null) { COVERS.put(address, bitmap); owner.postInvalidate(); }
            } catch (Exception error) {
                if (RETRY_AFTER.size() >= 256) RETRY_AFTER.clear();
                RETRY_AFTER.put(address, System.currentTimeMillis() + 60000);
            }
            finally { FETCHING.remove(address); if (connection != null) connection.disconnect(); }
        });
        return null;
    }
}
