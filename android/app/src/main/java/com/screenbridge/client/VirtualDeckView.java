package com.screenbridge.client;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.LinearGradient;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RectF;
import android.graphics.Shader;
import android.graphics.ImageDecoder;
import android.graphics.Insets;
import android.graphics.drawable.AnimatedImageDrawable;
import android.graphics.drawable.Drawable;
import android.graphics.drawable.BitmapDrawable;
import android.util.Base64;
import android.os.SystemClock;
import android.view.HapticFeedbackConstants;
import android.view.MotionEvent;
import android.view.View;
import android.view.WindowInsets;

import java.util.HashMap;
import java.util.Locale;
import java.util.Map;
import java.util.ArrayDeque;
import java.io.File;
import java.io.IOException;
import org.json.JSONArray;
import org.json.JSONObject;

final class VirtualDeckView extends View {
    private static final long TOGGLE_CONFIRMATION_TIMEOUT_MS = 2500;

    interface EventSink {
        void send(String buttonId, String event, boolean active);

        /** Where a knob or fader was dragged to, 0 to 100. */
        void sendLevel(String buttonId, int level);
        void sendColor(String buttonId, String color);
        void sendTrack(String buttonId, String trackId);
        default void sendView(String pageId) { send(pageId, "view", false); }
    }

    private final EventSink sink;
    private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint stroke = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Path path = new Path();
    private final RectF bounds = new RectF();
    private final RectF imageBounds = new RectF();
    private final RectF panelBounds = new RectF();
    private final Map<String, Boolean> toggleStates = new HashMap<>();
    private final Map<String, PendingToggleState> pendingToggleStates =
        new HashMap<>();
    private final android.graphics.Path clipPath = new android.graphics.Path();
    private final Map<String, Drawable> images =
        new HashMap<>();
    /** Windows-reported state, which overrides the local toggle when present. */
    private final Map<String, KeyState> keyStates = new HashMap<>();
    private final Map<String, Integer> selectedColors = new HashMap<>();
    private final Map<String, float[]> colorSelections = new HashMap<>();
    private VirtualDeckLayout.Button draggingColor;
    private int colorRegion;
    private final Map<String, VirtualDeckTrackList> trackLists = new HashMap<>();
    private VirtualDeckTrackList scrollingTracks;
    private String scrollingTrackButton = "";

    /** A key's real state as Windows sees it. */
    private static final class KeyState {
        boolean stateKnown = true;
        boolean pending;
        final boolean active;
        final boolean enabled;
        final String title;
        final String subtitle;
        final String icon;
        final Integer color;
        final Drawable image;
        final double progress;
        final MonitorState monitor;

        KeyState(
            boolean active,
            boolean enabled,
            String title,
            String subtitle,
            String icon,
            Integer color,
            Drawable image,
            double progress,
            MonitorState monitor
        ) {
            this.active = active;
            this.enabled = enabled;
            this.title = title;
            this.subtitle = subtitle;
            this.icon = icon;
            this.color = color;
            this.image = image;
            this.progress = progress;
            this.monitor = monitor;
        }
    }

    private static final class PendingToggleState {
        final boolean active;
        final long expiresAt;

        PendingToggleState(boolean active, long expiresAt) {
            this.active = active;
            this.expiresAt = expiresAt;
        }
    }

    private static final class MonitorState {
        final String metric;
        final String visualization;
        final Double value;
        final double minimum;
        final double maximum;
        final String unit;
        final String label;
        final int decimals;
        final float[] history;
        final int trackColor;

        MonitorState(JSONObject value) {
            metric = value.optString("metric", "");
            visualization = value.optString("visualization", "text");
            this.value = finite(value, "value");
            minimum = value.optDouble("minimum", 0);
            maximum = value.optDouble("maximum", 100);
            unit = value.optString("unit", "");
            label = value.optString("label", "");
            decimals = Math.max(0, Math.min(3, value.optInt("decimals", 0)));
            history = array(value.optJSONArray("history"));
            Integer parsed = parseStateColor(value.optString("trackColor", ""));
            trackColor = parsed == null ? 0xFF2B393F : parsed;
        }

        private static Double finite(JSONObject source, String key) {
            if (source.isNull(key)) return null;
            double value = source.optDouble(key, Double.NaN);
            return Double.isFinite(value) ? value : null;
        }

        private static float[] array(JSONArray source) {
            if (source == null) return new float[0];
            int count = Math.min(60, source.length());
            float[] values = new float[count];
            int offset = source.length() - count;
            for (int index = 0; index < count; index++) {
                values[index] = (float) source.optDouble(offset + index, Double.NaN);
            }
            return values;
        }
    }

    void requestTrackPage(String buttonId) {
        sink.sendTrack(buttonId, "more");
    }

    void applyState(
        String buttonId,
        boolean active,
        boolean enabled,
        String title,
        String subtitle,
        String icon,
        String iconData,
        String color,
        double level,
        double progress,
        JSONObject monitor,
        JSONObject tracks
    ) {
        applyState(buttonId, active, enabled, title, subtitle, icon, iconData,
            color, level, progress, monitor, tracks, true, "confirmed");
    }

    void applyState(JSONObject state) {
        String quality = state.optString("quality", "confirmed");
        boolean enabled = state.optBoolean("enabled", true);
        applyState(state.optString("buttonId", ""), state.optBoolean("active", false), enabled,
            state.optString("title", ""), state.optString("subtitle", ""), state.optString("icon", ""),
            state.optString("iconData", ""), state.optString("color", ""), state.optDouble("level", -1),
            state.optDouble("progress", -1), state.optJSONObject("monitor"), state.optJSONObject("trackList"),
            enabled && state.optBoolean("stateKnown", true) && quality.equals("confirmed"), quality);
    }

    void applyState(String buttonId, boolean active, boolean enabled, String title,
        String subtitle, String icon, String iconData, String color, double level,
        double progress, JSONObject monitor, JSONObject tracks, boolean stateKnown, String quality) {
        if (tracks != null) trackLists.computeIfAbsent(buttonId,
            ignored -> new VirtualDeckTrackList(this, layout == null || layout.english)).update(tracks);
        releaseScrub(buttonId, progress);
        Drawable image = decodeStateImage(iconData);
        KeyState prior = keyStates.get(buttonId);
        if (image == null && prior != null && prior.title.equals(title) && prior.subtitle.equals(subtitle)) image = prior.image;
        if (image != null) {
            image.setCallback(this);
        }
        KeyState previous = keyStates.put(
            buttonId,
            new KeyState(
                active,
                enabled,
                title == null ? "" : title,
                subtitle == null ? "" : subtitle,
                icon == null ? "" : icon,
                parseStateColor(color),
                image,
                progress,
                monitor == null ? null : new MonitorState(monitor)
            )
        );
        keyStates.get(buttonId).stateKnown = stateKnown;
        keyStates.get(buttonId).pending = quality.equals("pending");
        if (previous != null && previous.image != null && previous.image != image) {
            previous.image.setCallback(null);
        }
        PendingToggleState pending = pendingToggleStates.get(buttonId);
        if (pending != null && stateKnown
            && (pending.active == active
                || SystemClock.uptimeMillis() >= pending.expiresAt)) {
            pendingToggleStates.remove(buttonId);
        }
        toggleStates.put(buttonId, active);
        if (Double.isFinite(level) && level >= 0
            && (draggingDial == null || !draggingDial.id.equals(buttonId)))
            levels.put(buttonId, (float) Math.max(0, Math.min(1, level)));
        else if (!enabled && (draggingDial == null || !draggingDial.id.equals(buttonId)))
            levels.put(buttonId, -1f);
        Integer rgb = parseStateColor(color);
        if (rgb != null && (draggingColor == null || !draggingColor.id.equals(buttonId))) {
            selectedColors.put(buttonId, rgb);
            float[] actual = new float[3];
            Color.colorToHSV(rgb, actual);
            float[] held = selectionFor(buttonId, rgb);
            if (actual[1] > 0) held[0] = actual[0];
            if (actual[2] > 0) held[1] = actual[1];
            held[2] = actual[2];
        }
        invalidate();
    }

    private Drawable decodeStateImage(String encoded) {
        if (encoded == null || encoded.isEmpty()
            || encoded.length() > 2 * 1024 * 1024) {
            return null;
        }
        try {
            byte[] bytes = Base64.decode(encoded, Base64.DEFAULT);
            int first = 0;
            while (first < bytes.length
                && Character.isWhitespace((char) bytes[first])) {
                first++;
            }
            if (first < bytes.length && bytes[first] == '<') {
                return SvgIconDecoder.decode(getResources(), bytes);
            }
            android.graphics.Bitmap bitmap =
                android.graphics.BitmapFactory.decodeByteArray(
                    bytes,
                    0,
                    bytes.length
                );
            return bitmap == null
                ? null
                : new BitmapDrawable(getResources(), bitmap);
        } catch (IllegalArgumentException | IOException ignored) {
            return null;
        }
    }

    void switchProfile(String profileId) {
        VirtualDeckLayout active = layout;
        if (active == null) {
            return;
        }
        VirtualDeckLayout.Profile next = active.profileFor(profileId);
        if (next == null || next == profile) {
            return;
        }
        profile = next;
        pageIndex = 0;
        pageHistory.clear();
        pressedButton = null;
        reportView();
        invalidate();
    }

    private static Integer parseStateColor(String value) {
        try {
            String normalized = value == null ? "" : value.trim();
            return normalized.matches("#[0-9a-fA-F]{6}")
                ? 0xFF000000 | Integer.parseInt(normalized.substring(1), 16)
                : null;
        } catch (NumberFormatException ignored) {
            return null;
        }
    }
    private final float density;
    private VirtualDeckLayout layout;
    private VirtualDeckLayout.Profile profile;
    private static final long DOUBLE_PRESS_WINDOW_MS = 280L;
    private static final long LONG_PRESS_MS = 600L;

    private final Map<String, Float> levels = new HashMap<>();
    private final VirtualDeckLevelPreview volumePreview = new VirtualDeckLevelPreview();
    private VirtualDeckLayout.Button draggingDial;
    private float dialStart;
    private long lastColorSentAt;
    private long lastLevelSentAt;
    private int lastLevelSent = -1;
    private String lastLevelId = "";
    private String lastColorSent = "";
    private final Map<String, Long> marqueeSince = new HashMap<>();
    private final Map<String, String> marqueeText = new HashMap<>();
    /**
     * Where each now-playing key drew its progress bar, so the place that can
     * be dragged is exactly the place that was drawn.
     */
    private final Map<String, RectF> seekBars = new HashMap<>();
    /** The position under the finger, which the bar shows until it lands. */
    private final Map<String, Float> seekPreview = new HashMap<>();
    private VirtualDeckLayout.Button draggingSeek;
    private final Map<String, Long> scrubbedAt = new HashMap<>();
    private final ArrayDeque<Integer> pageHistory = new ArrayDeque<>();
    /** Invisible hit bounds for the compact navigation row. */
    private final RectF navHome = new RectF();
    private final RectF navDots = new RectF();
    private final RectF navPrevious = new RectF();
    private final RectF navNext = new RectF();
    private int navPressed = -1;
    private int navigationBottomInset;
    private float navigationGlyphY;
    private VirtualDeckLayout.Button pendingTap;
    private Runnable pendingTapRunnable;
    private Runnable longPressRunnable;
    private boolean pressConsumed;
    private int pageIndex;
    private VirtualDeckLayout.Button pressedButton;
    private float downX;
    private float downY;
    private long downTime;

    VirtualDeckView(Context context, EventSink sink) {
        super(context);
        this.sink = sink;
        density = getResources().getDisplayMetrics().density;
        paint.setTypeface(android.graphics.Typeface.create(
            "sans-serif-medium",
            android.graphics.Typeface.NORMAL
        ));
        stroke.setStyle(Paint.Style.STROKE);
        stroke.setStrokeCap(Paint.Cap.ROUND);
        stroke.setStrokeJoin(Paint.Join.ROUND);
        setBackgroundColor(VirtualDeckStyle.DECK_BACKGROUND);
        setContentDescription("ScreenBridge Virtual Deck");
        setImportantForAccessibility(IMPORTANT_FOR_ACCESSIBILITY_YES);
        setLayerType(View.LAYER_TYPE_HARDWARE, null);
        setVisibility(INVISIBLE);
    }

    /**
     * Decodes each key image once and keeps it for the session: a deck
     * redraws on every touch, and decoding there would stutter.
     */
    void showLayout(
        VirtualDeckLayout value,
        java.util.Map<String, String> imagePaths
    ) {
        recycleImages();
        for (java.util.Map.Entry<String, String> entry
                : imagePaths.entrySet()) {
            try {
                VirtualDeckLayout.Asset asset = value.assets.stream()
                    .filter(candidate -> candidate.id.equals(entry.getKey()))
                    .findFirst()
                    .orElse(null);
                Drawable image = asset != null
                    && asset.mime.equals("image/svg+xml")
                        ? SvgIconDecoder.decode(
                            getResources(),
                            entry.getValue()
                        )
                        : ImageDecoder.decodeDrawable(
                            ImageDecoder.createSource(
                                new File(entry.getValue())
                            )
                        );
                image.setCallback(this);
                if (image instanceof AnimatedImageDrawable animated) {
                    animated.setRepeatCount(
                        AnimatedImageDrawable.REPEAT_INFINITE
                    );
                    animated.start();
                }
                images.put(entry.getKey(), image);
            } catch (IOException ignored) {
            }
        }
        clearKeyStates();
        layout = value;
        profile = value.defaultProfile();
        pageIndex = 0;
        pageHistory.clear();
        pressedButton = null;
        toggleStates.clear();
        pendingToggleStates.clear();
        setVisibility(VISIBLE);
        reportView();
        invalidate();
    }

    private void recycleImages() {
        for (Drawable image : images.values()) {
            if (image instanceof AnimatedImageDrawable animated) {
                animated.stop();
            }
            image.setCallback(null);
        }
        images.clear();
    }

    void disconnect() {
        recycleImages();
        clearKeyStates();
        layout = null;
        profile = null;
        pressedButton = null;
        pageHistory.clear();
        toggleStates.clear();
        pendingToggleStates.clear();
        setVisibility(INVISIBLE);
        invalidate();
    }

    private void clearKeyStates() {
        for (KeyState state : keyStates.values()) {
            if (state.image != null) {
                state.image.setCallback(null);
            }
        }
        keyStates.clear();
        for (VirtualDeckTrackList list : trackLists.values()) list.cancel();
        trackLists.clear();
        scrollingTracks = null;
        scrollingTrackButton = "";
        selectedColors.clear();
        colorSelections.clear();
        levels.clear();
        volumePreview.clear();
        draggingColor = null;
        draggingDial = null;
    }

    @Override
    protected void onDraw(Canvas canvas) {
        super.onDraw(canvas);
        VirtualDeckLayout active = layout;
        VirtualDeckLayout.Profile activeProfile = profile;
        if (active == null
            || activeProfile == null
            || activeProfile.pages.isEmpty()) {
            return;
        }

        Grid grid = grid(active);
        paint.setColor(VirtualDeckStyle.DECK_BACKGROUND);
        canvas.drawRect(0, 0, getWidth(), getHeight(), paint);
        float panelPadding = grid.cellWidth
            * VirtualDeckStyle.PANEL_PADDING_RATIO;
        panelBounds.set(
            grid.left - panelPadding,
            grid.top - panelPadding,
            grid.left + active.columns * grid.cellWidth
                + (active.columns - 1) * grid.gap + panelPadding,
            grid.top + active.rows * grid.cellHeight
                + (active.rows - 1) * grid.gap + panelPadding
        );
        float panelRadius = grid.cellWidth
            * VirtualDeckStyle.PANEL_CORNER_RATIO;
        paint.setColor(withAlpha(
            active.frameColor,
            Math.round(active.panelOpacity * 255f)
        ));
        canvas.drawRoundRect(panelBounds, panelRadius, panelRadius, paint);
        stroke.setStrokeWidth(Math.max(dp(1), grid.cellWidth * 0.006f));
        stroke.setColor(0x40000000);
        canvas.drawRoundRect(panelBounds, panelRadius, panelRadius, stroke);
        java.util.List<VirtualDeckLayout.Button> visible =
            visibleButtons(activeProfile);
        if (!active.hideEmptyKeys) {
            for (int row = 0; row < active.rows; row++) {
                for (int column = 0; column < active.columns; column++) {
                    if (!cellOccupied(visible, column, row)) {
                        drawEmptyButton(canvas, grid, column, row);
                    }
                }
            }
        }
        for (VirtualDeckLayout.Button button : visible) {
            drawButton(canvas, grid, button, button == pressedButton);
        }

        if (activeProfile.pages.size() > 1) {
            drawNavigation(canvas);
        }
    }

    /** A single, unframed row: Home, Previous, page indicators, Next. */
    private void drawNavigation(Canvas canvas) {
        layoutNavigation();
        drawNavigationHome(canvas, navHome, navPressed == 0);
        drawNavigationChevron(canvas, navPrevious, true, navPressed == 1);
        int dots = Math.min(9, profile.pages.size());
        int start = Math.min(Math.max(0, pageIndex - dots / 2), profile.pages.size() - dots);
        float x = navDots.centerX() - (dots - 1) * dp(6) / 2;
        paint.setStyle(Paint.Style.FILL);
        for (int index = 0; index < dots; index++) {
            boolean current = index + start == pageIndex;
            paint.setColor(current ? VirtualDeckStyle.NAVIGATION_PRESSED : VirtualDeckStyle.NAVIGATION_DOT);
            canvas.drawCircle(x + index * dp(6), navigationGlyphY, dp(current ? 2f : 1.5f), paint);
        }
        drawNavigationChevron(canvas, navNext, false, navPressed == 2);
    }

    /** The small glyphs keep 48dp hit targets without any visible containers. */
    private void layoutNavigation() {
        float size = dp(VirtualDeckStyle.NAVIGATION_TARGET);
        float gap = dp(8);
        int dots = profile == null ? 0 : Math.min(9, profile.pages.size());
        float indicators = Math.max(dp(24), (dots - 1) * dp(6) + dp(4));
        float total = size * 3 + gap * 3 + indicators;
        float left = (getWidth() - total) / 2f;
        float bottom = getHeight() - navigationBottomInset;
        float top = bottom - size;
        navigationGlyphY = bottom - dp(VirtualDeckStyle.NAVIGATION_BASELINE_FROM_EDGE);
        navHome.set(left, top, left + size, top + size);
        navPrevious.set(navHome.right + gap, top, navHome.right + gap + size, top + size);
        navDots.set(navPrevious.right + gap, top, navPrevious.right + gap + indicators, top + size);
        navNext.set(navDots.right + gap, top, navDots.right + gap + size, top + size);
    }

    @Override
    public WindowInsets onApplyWindowInsets(WindowInsets insets) {
        Insets cutout = insets.getInsets(WindowInsets.Type.displayCutout());
        int barBottom = insets.isVisible(WindowInsets.Type.navigationBars())
            ? insets.getInsets(WindowInsets.Type.navigationBars()).bottom : 0;
        int bottom = Math.max(cutout.bottom, barBottom);
        if (navigationBottomInset != bottom) {
            navigationBottomInset = bottom;
            invalidate();
        }
        return super.onApplyWindowInsets(insets);
    }

    private void drawNavigationHome(Canvas canvas, RectF at, boolean pressed) {
        float x = at.centerX(), y = navigationGlyphY;
        android.graphics.Path home = new android.graphics.Path();
        home.moveTo(x - dp(8), y - dp(1));
        home.lineTo(x, y - dp(8)); home.lineTo(x + dp(8), y - dp(1));
        home.moveTo(x - dp(6), y - dp(2)); home.lineTo(x - dp(6), y + dp(7));
        home.lineTo(x - dp(2), y + dp(7)); home.lineTo(x - dp(2), y + dp(2));
        home.lineTo(x + dp(2), y + dp(2)); home.lineTo(x + dp(2), y + dp(7));
        home.lineTo(x + dp(6), y + dp(7)); home.lineTo(x + dp(6), y - dp(2));
        stroke.setStyle(Paint.Style.STROKE);
        stroke.setColor(pressed ? VirtualDeckStyle.NAVIGATION_PRESSED : VirtualDeckStyle.NAVIGATION_ICON);
        stroke.setStrokeWidth(dp(1.5f)); stroke.setStrokeCap(Paint.Cap.ROUND);
        canvas.drawPath(home, stroke);
        stroke.setStrokeCap(Paint.Cap.BUTT);
    }

    private void drawNavigationChevron(Canvas canvas, RectF at, boolean back, boolean pressed) {
        float reach = dp(5);
        float cx = at.centerX() + (back ? reach * 0.45f : -reach * 0.45f);
        float cy = navigationGlyphY;
        stroke.setColor(pressed ? VirtualDeckStyle.NAVIGATION_PRESSED : VirtualDeckStyle.NAVIGATION_ICON);
        stroke.setStrokeWidth(dp(1.5f));
        stroke.setStyle(Paint.Style.STROKE);
        stroke.setStrokeCap(Paint.Cap.ROUND);
        float tip = back ? cx - reach : cx + reach;
        canvas.drawLine(tip, cy, cx, cy - reach, stroke);
        canvas.drawLine(tip, cy, cx, cy + reach, stroke);
        stroke.setStrokeCap(Paint.Cap.BUTT);
    }

    /** Which control a touch landed on, or -1. */
    private int navigationAt(float x, float y) {
        VirtualDeckLayout.Profile activeProfile = profile;
        if (activeProfile == null || activeProfile.pages.size() <= 1) return -1;
        layoutNavigation();
        if (navHome.contains(x, y)) return 0;
        if (navPrevious.contains(x, y)) return 1;
        if (navNext.contains(x, y)) return 2;
        return -1;
    }

    private void useNavigation(int control) {
        VirtualDeckLayout.Profile activeProfile = profile;
        if (activeProfile == null || activeProfile.pages.isEmpty()) return;
        int count = activeProfile.pages.size();
        if (control == 0) {
            // Home clears the history too: after it, Back has nowhere to go.
            pageIndex = 0;
            pageHistory.clear();
        } else {
            pageIndex = control == 2
                ? (pageIndex + 1) % count
                : (pageIndex - 1 + count) % count;
            pageHistory.clear();
        }
        performHapticFeedback(HapticFeedbackConstants.KEYBOARD_TAP);
        reportView();
        invalidate();
    }

    private void reportView() {
        if (layout != null && layout.reportVisibility && profile != null && !profile.pages.isEmpty())
            sink.sendView(profile.pages.get(pageIndex).id);
    }

    /**
     * The current page plus every pinned key from the others, so a control
     * marked pinned stays reachable whichever page is open. A pinned key is
     * skipped when the current page already occupies its cell.
     */
    private java.util.List<VirtualDeckLayout.Button> visibleButtons(
        VirtualDeckLayout.Profile active
    ) {
        VirtualDeckLayout.Page page = active.pages.get(pageIndex);
        java.util.List<VirtualDeckLayout.Button> visible =
            new java.util.ArrayList<>(page.buttons);
        for (int index = 0; index < active.pages.size(); index++) {
            if (index == pageIndex) {
                continue;
            }
            for (VirtualDeckLayout.Button button : active.pages.get(index).buttons) {
                if (button.pinned && !occupied(visible, button)) {
                    visible.add(button);
                }
            }
        }
        return visible;
    }

    private static boolean occupied(
        java.util.List<VirtualDeckLayout.Button> placed,
        VirtualDeckLayout.Button candidate
    ) {
        for (VirtualDeckLayout.Button button : placed) {
            boolean columnsOverlap =
                candidate.column < button.column + button.columnSpan
                    && button.column < candidate.column + candidate.columnSpan;
            boolean rowsOverlap =
                candidate.row < button.row + button.rowSpan
                    && button.row < candidate.row + candidate.rowSpan;
            if (columnsOverlap && rowsOverlap) {
                return true;
            }
        }
        return false;
    }

    private static boolean cellOccupied(
        java.util.List<VirtualDeckLayout.Button> buttons,
        int column,
        int row
    ) {
        for (VirtualDeckLayout.Button button : buttons) {
            if (column >= button.column
                && column < button.column + button.columnSpan
                && row >= button.row
                && row < button.row + button.rowSpan) {
                return true;
            }
        }
        return false;
    }

    private void drawEmptyButton(
        Canvas canvas,
        Grid grid,
        int column,
        int row
    ) {
        float left = grid.left + column * (grid.cellWidth + grid.gap);
        float top = grid.top + row * (grid.cellHeight + grid.gap);
        bounds.set(
            left,
            top,
            left + grid.cellWidth,
            top + grid.cellHeight
        );
        VirtualDeckLayout active = layout;
        float keyScale = active == null
            ? VirtualDeckStyle.DEFAULT_KEY_SCALE
            : active.keyScale;
        float inset = grid.cellWidth * (1f - keyScale) * 0.5f;
        bounds.inset(inset, inset);
        float cell = Math.min(grid.cellWidth, grid.cellHeight);
        float radius = cell * VirtualDeckStyle.CORNER_RATIO;
        paint.setColor(0x50000000);
        RectF shadowBounds = new RectF(bounds);
        shadowBounds.offset(
            0,
            Math.max(dp(1), cell * VirtualDeckStyle.SHADOW_OFFSET_RATIO)
        );
        canvas.drawRoundRect(shadowBounds, radius, radius, paint);
        paint.setShader(new LinearGradient(
            0,
            bounds.top,
            0,
            bounds.bottom,
            VirtualDeckStyle.FACE_TOP,
            VirtualDeckStyle.FACE_BOTTOM,
            Shader.TileMode.CLAMP
        ));
        paint.setAlpha(255);
        canvas.drawRoundRect(bounds, radius, radius, paint);
        paint.setShader(null);
        stroke.setStrokeWidth(Math.max(
            1f,
            cell * VirtualDeckStyle.BORDER_RATIO
        ));
        stroke.setColor(VirtualDeckStyle.FACE_BORDER);
        canvas.drawRoundRect(bounds, radius, radius, stroke);
    }

    private void drawButton(
        Canvas canvas,
        Grid grid,
        VirtualDeckLayout.Button button,
        boolean pressed
    ) {
        buttonBounds(grid, button, bounds);
        float cell = Math.min(grid.cellWidth, grid.cellHeight);
        float scale = Math.min(
            1.35f,
            1f + (Math.min(button.columnSpan, button.rowSpan) - 1) * 0.22f
        );
        float visualUnit = cell * scale;
        float radius = cell * VirtualDeckStyle.CORNER_RATIO;
        KeyState state = keyStates.get(button.id);
        boolean toggled = effectiveToggleState(button.id, state);
        boolean enabled = state == null || state.enabled;
        boolean knownToggle = !pendingToggleStates.containsKey(button.id)
            && state != null && state.enabled && state.stateKnown;
        boolean mode = "mode".equals(button.colorMode);
        int accent = state != null && state.color != null
            ? state.color
            : toggled && button.activeColor != null
                ? button.activeColor
                : button.color;
        if ("color".equals(button.control)) accent = selectedColors.getOrDefault(button.id, accent);
        boolean colored = "color".equals(button.control) || "temperature".equals(button.colorMode);
        if ("temperature".equals(button.colorMode))
            accent = VirtualDeckColorPicker.temperature(button.minimum
                + levels.getOrDefault(button.id, .5f) * (button.maximum - button.minimum));
        if ("color".equals(button.control) || "trackList".equals(button.control)) pressed = false;

        int top;
        int bottom;
        int border;
        if (!enabled) {
            top = VirtualDeckStyle.DISABLED_TOP;
            bottom = VirtualDeckStyle.DISABLED_BOTTOM;
            border = VirtualDeckStyle.DISABLED_BORDER;
        } else if (button.toggle && knownToggle) {
            top = toggled
                ? VirtualDeckStyle.TOGGLE_ON_TOP
                : VirtualDeckStyle.TOGGLE_OFF_TOP;
            bottom = toggled
                ? VirtualDeckStyle.TOGGLE_ON_BOTTOM
                : VirtualDeckStyle.TOGGLE_OFF_BOTTOM;
            border = toggled
                ? VirtualDeckStyle.TOGGLE_ON_BORDER
                : VirtualDeckStyle.TOGGLE_OFF_BORDER;
        } else if (pressed) {
            top = VirtualDeckStyle.PRESSED_TOP;
            bottom = VirtualDeckStyle.PRESSED_BOTTOM;
            border = VirtualDeckStyle.PRESSED_BORDER;
        } else if (toggled) {
            top = VirtualDeckStyle.ACTIVE_TOP;
            bottom = VirtualDeckStyle.ACTIVE_BOTTOM;
            border = VirtualDeckStyle.ACTIVE_BORDER;
        } else {
            top = VirtualDeckStyle.FACE_TOP;
            bottom = VirtualDeckStyle.FACE_BOTTOM;
            border = VirtualDeckStyle.FACE_BORDER;
        }

        int saved = canvas.save();
        if (colored && enabled) border = accent;
        if (pressed) {
            canvas.scale(
                VirtualDeckStyle.PRESSED_SCALE,
                VirtualDeckStyle.PRESSED_SCALE,
                bounds.centerX(),
                bounds.centerY()
            );
        }

        if ((button.toggle && knownToggle || colored) && enabled) {
            int glowColor = colored ? accent : toggled
                ? VirtualDeckStyle.TOGGLE_ON_BORDER
                : VirtualDeckStyle.TOGGLE_OFF_BORDER;
            float glowUnit = Math.max(dp(1), cell * 0.012f);
            for (int layer = 4; layer >= 1; layer--) {
                int alpha = 12 + (4 - layer) * 10;
                stroke.setColor((glowColor & 0x00FFFFFF) | (alpha << 24));
                stroke.setStrokeWidth(borderWidthForGlow(cell, layer, glowUnit));
                canvas.drawRoundRect(bounds, radius, radius, stroke);
            }
        }

        paint.setColor(0x50000000);
        RectF shadowBounds = new RectF(bounds);
        shadowBounds.offset(
            0,
            Math.max(dp(1), cell * VirtualDeckStyle.SHADOW_OFFSET_RATIO)
        );
        canvas.drawRoundRect(shadowBounds, radius, radius, paint);
        paint.setShader(new LinearGradient(
            0,
            bounds.top,
            0,
            bounds.bottom,
            top,
            bottom,
            Shader.TileMode.CLAMP
        ));
        paint.setAlpha(255);
        canvas.drawRoundRect(bounds, radius, radius, paint);
        paint.setShader(null);

        float borderWidth = Math.max(
            1f,
            cell * VirtualDeckStyle.BORDER_RATIO
        );

        boolean hasTitle = button.hasVisibleTitle()
            && (state == null || state.monitor == null);
        // A display key always shows what it is displaying.
        hasTitle = hasTitle
            || (state != null && state.progress >= 0 && !state.title.isEmpty());
        float iconSize = visualUnit * (hasTitle
            ? VirtualDeckStyle.ICON_WITH_TITLE_RATIO
            : VirtualDeckStyle.ICON_RATIO);
        float titleSpace = hasTitle
            ? visualUnit * VirtualDeckStyle.TITLE_BASELINE_RATIO * 2f
            : 0f;
        float centerX = bounds.centerX();
        float centerY = bounds.centerY() - titleSpace * 0.25f;
        VirtualDeckLayout active = layout;
        String icon = state != null && !state.icon.isEmpty()
            ? state.icon
            : toggled && !button.activeIcon.isEmpty()
                ? button.activeIcon
                : button.icon;
        Drawable image = state != null && state.image != null
            ? state.image
            : active == null ? null : imageFor(active, icon);
        if ("trackList".equals(button.control)) {
            trackLists.computeIfAbsent(button.id,
                ignored -> new VirtualDeckTrackList(this, active == null || active.english)).draw(canvas, bounds, cell, button);
            stroke.setStrokeWidth(borderWidth); stroke.setColor(border);
            canvas.drawRoundRect(bounds, radius, radius, stroke);
            canvas.restoreToCount(saved); return;
        } else if ("color".equals(button.control)) {
            int paletteLayer = enabled ? -1 : canvas.saveLayerAlpha(bounds, 97);
            VirtualDeckColorPicker.draw(canvas, bounds, accent, selectionFor(button.id, accent),
                button.showTitle ? button.title : "", paint, stroke);
            if (paletteLayer >= 0) canvas.restoreToCount(paletteLayer);
            stroke.setStrokeWidth(borderWidth);
            stroke.setColor(border);
            canvas.drawRoundRect(bounds, radius, radius, stroke);
            canvas.restoreToCount(saved);
            return;
        } else if (!"key".equals(button.control)) {
            Float held = levels.get(button.id);
            KeyState reading = keyStates.get(button.id);
            drawDial(canvas, button, bounds, accent, cell,
                volumePreview.resolve(button.id, held != null ? held : enabled ? .5f : -1f,
                    SystemClock.uptimeMillis(), reading != null && reading.stateKnown && !reading.pending, enabled));
            if (hasTitle) {
                paint.setStyle(Paint.Style.FILL);
                paint.setColor(VirtualDeckStyle.TITLE_COLOR);
                paint.setTextAlign(Paint.Align.CENTER);
                paint.setTextSize(visualUnit * VirtualDeckStyle.TITLE_RATIO);
                canvas.drawText(
                    button.title,
                    bounds.centerX(),
                    bounds.bottom - cell * 0.12f,
                    paint
                );
            }
            stroke.setStrokeWidth(borderWidth);
            stroke.setColor(border);
            canvas.drawRoundRect(bounds, radius, radius, stroke);
            canvas.restoreToCount(saved);
            return;
        }
        if (state != null && state.monitor != null) {
            drawMonitor(canvas, state.monitor, bounds, accent, enabled);
        } else if (state != null && (state.progress >= 0
            || "spotify".equalsIgnoreCase(button.action) && "nowplaying".equalsIgnoreCase(button.value))) {
            RectF inner = new RectF(bounds);
            inner.inset(borderWidth, borderWidth);
            drawDisplayRow(canvas, inner, state, image, accent, cell,
                button.columnSpan > button.rowSpan, button.columnSpan == 1 && button.rowSpan == 1, button.id);
            stroke.setStrokeWidth(borderWidth);
            stroke.setColor(border);
            canvas.drawRoundRect(bounds, radius, radius, stroke);
            canvas.restoreToCount(saved);
            return;
        } else if (image != null) {
            float imageSize = Math.min(
                Math.min(bounds.width(), bounds.height()) - borderWidth * 2f,
                iconSize
            );
            imageBounds.set(
                centerX - imageSize / 2f,
                centerY - imageSize / 2f,
                centerX + imageSize / 2f,
                centerY + imageSize / 2f
            );
            drawKeyImage(
                canvas,
                image,
                imageBounds,
                Math.max(0, radius - borderWidth)
            );
        } else {
            drawIcon(
                canvas,
                icon,
                centerX,
                centerY,
                iconSize,
                toggled ? accent : 0xFFF2F5F7
            );
        }

        if (titleSpace > 0f) {
            paint.setColor(enabled
                ? VirtualDeckStyle.TITLE_COLOR
                : VirtualDeckStyle.DISABLED_CONTENT_COLOR);
            paint.setTextAlign(Paint.Align.CENTER);
            paint.setTextSize(visualUnit * VirtualDeckStyle.TITLE_RATIO);
            paint.setTypeface(android.graphics.Typeface.create(
                "sans-serif-medium",
                android.graphics.Typeface.NORMAL
            ));
            boolean hasSubtitle = state != null
                && state.progress >= 0
                && !state.subtitle.isEmpty();
            float titleBaseline = bounds.bottom
                - cell * VirtualDeckStyle.TITLE_BASELINE_RATIO
                - (state != null && state.progress >= 0 ? cell * 0.09f : 0f)
                - (hasSubtitle ? cell * 0.13f : 0f);
            float textInset = cell * 0.10f;
            drawFittedText(
                canvas,
                state != null && !state.title.isEmpty()
                    ? state.title
                    : button.title,
                bounds.left + textInset,
                bounds.right - textInset,
                titleBaseline,
                paint,
                button.id + "#title"
            );
            if (hasSubtitle) {
                paint.setColor(withAlpha(VirtualDeckStyle.TITLE_COLOR, 0xC8));
                paint.setTextSize(
                    visualUnit * VirtualDeckStyle.TITLE_RATIO * 0.84f);
                drawFittedText(
                    canvas,
                    state.subtitle,
                    bounds.left + textInset,
                    bounds.right - textInset,
                    titleBaseline + cell * 0.13f,
                    paint,
                    button.id + "#subtitle"
                );
            }
        }
        if (state != null && state.progress >= 0) {
            // How far through the track, the way every deck plugin shows it.
            float inset = cell * 0.10f;
            float thickness = Math.max(dp(2), cell * 0.03f);
            float barBottom = bounds.bottom - inset * 0.6f;
            float left = bounds.left + inset;
            float right = bounds.right - inset;
            rememberSeekBar(button.id, left, barBottom - thickness, right, barBottom);
            paint.setStyle(Paint.Style.FILL);
            paint.setColor(withAlpha(VirtualDeckStyle.TITLE_COLOR, 0x55));
            canvas.drawRect(left, barBottom - thickness, right, barBottom, paint);
            float done = left + (right - left)
                * shownProgress(button.id, state.progress);
            paint.setColor(state.active
                ? accent
                : withAlpha(VirtualDeckStyle.TITLE_COLOR, 0x9A));
            canvas.drawRect(left, barBottom - thickness, done, barBottom, paint);
        }
        if (mode) {
            paint.setShader(null);
            paint.setColor(border);
            paint.setTextSize(Math.max(dp(8), cell * .09f));
            paint.setTextAlign(Paint.Align.RIGHT);
            canvas.drawText("MODE", bounds.right - cell * .12f,
                bounds.top + cell * .09f - paint.ascent(), paint);
        }
        stroke.setStrokeWidth(borderWidth);
        stroke.setColor(border);
        canvas.drawRoundRect(bounds, radius, radius, stroke);
        canvas.restoreToCount(saved);
    }

    /// A wide key reads as a tile: cover on the left, text and position
    /// beside it. Stretched full bleed, a 2 x 1 cover is mostly crop.
    private void drawDisplayRow(Canvas canvas, RectF bounds, KeyState state, Drawable image,
        int accent, float cell, boolean wide, boolean compact, String keyId) {
        float pad = cell * VirtualDeckStyle.PLAYBACK_PADDING;
        String artist = compact ? "" : state.subtitle;
        float titleSize = cell * (compact ? .14f : VirtualDeckStyle.PLAYBACK_TITLE);
        float artistSize = cell * VirtualDeckStyle.PLAYBACK_ARTIST;
        float seekHeight = cell * VirtualDeckStyle.PLAYBACK_SEEK_TARGET;
        float titleHeight = titleSize * 1.35f;
        float artistHeight = artist.isEmpty() ? 0 : artistSize * 1.4f + cell * .015f;
        float textHeight = titleHeight + artistHeight;
        float available = bounds.height() - pad * 2 - (state.progress >= 0 ? seekHeight + cell * .08f : 0);
        float thumb = Math.max(1, wide
            ? Math.min(Math.min(bounds.height() - cell * .55f, bounds.width() * .28f), cell * VirtualDeckStyle.PLAYBACK_COVER)
            : Math.min(Math.min(bounds.width() - pad * 2, cell * (compact ? .4f : 1.1f)), available - textHeight - cell * .08f));
        float centre = bounds.top + pad + available / 2;
        float coverTop = wide ? centre - thumb / 2 : centre - (thumb + cell * .08f + textHeight) / 2;
        float coverLeft = wide ? bounds.left + pad : bounds.centerX() - thumb / 2;
        imageBounds.set(coverLeft, coverTop, coverLeft + thumb, coverTop + thumb);
        float coverRadius = cell * .09f;
        if (image != null) {
            image.setAlpha(255);
            drawKeyImage(canvas, image, imageBounds, coverRadius);
        } else {
            paint.setStyle(Paint.Style.FILL);
            paint.setColor(withAlpha(VirtualDeckStyle.TITLE_COLOR, 0x24));
            canvas.drawRoundRect(imageBounds, coverRadius, coverRadius, paint);
            drawIcon(canvas, state.icon.isEmpty() ? "spotifynow" : state.icon,
                imageBounds.centerX(), imageBounds.centerY(), thumb * .52f, accent);
        }
        float left = wide ? imageBounds.right + pad * .9f : bounds.left + pad;
        float right = bounds.right - pad;
        float textTop = wide ? centre - textHeight / 2 : imageBounds.bottom + cell * .08f;
        paint.setStyle(Paint.Style.FILL);
        paint.setTextAlign(wide ? Paint.Align.LEFT : Paint.Align.CENTER);
        paint.setTypeface(android.graphics.Typeface.create("sans-serif-medium", android.graphics.Typeface.NORMAL));
        paint.setColor(VirtualDeckStyle.TITLE_COLOR);
        paint.setTextSize(titleSize);
        float baseline = textTop + titleHeight / 2 - (paint.ascent() + paint.descent()) / 2;
        drawFittedText(canvas, state.title, left, right, baseline, paint, keyId + "#title");
        if (!artist.isEmpty()) {
            paint.setColor(withAlpha(VirtualDeckStyle.TITLE_COLOR, 0xC8));
            paint.setTypeface(android.graphics.Typeface.create("sans-serif", android.graphics.Typeface.NORMAL));
            paint.setTextSize(artistSize);
            baseline = textTop + titleHeight + cell * .015f + artistSize * 1.4f / 2
                - (paint.ascent() + paint.descent()) / 2;
            drawFittedText(canvas, artist, left, right, baseline, paint, keyId + "#subtitle");
        }
        if (state.progress >= 0) {
            float thickness = cell * VirtualDeckStyle.PLAYBACK_TRACK;
            float thumbSize = cell * VirtualDeckStyle.PLAYBACK_THUMB;
            float y = bounds.bottom - pad - seekHeight / 2;
            left = bounds.left + pad;
            rememberSeekBar(keyId, left, y - seekHeight / 2, right, y + seekHeight / 2);
            paint.setColor(withAlpha(VirtualDeckStyle.TITLE_COLOR, 0x59));
            canvas.drawRoundRect(new RectF(left, y - thickness / 2, right, y + thickness / 2),
                thickness / 2, thickness / 2, paint);
            float done = left + (right - left) * shownProgress(keyId, state.progress);
            paint.setColor(state.active ? VirtualDeckStyle.PLAYBACK_ACCENT
                : withAlpha(VirtualDeckStyle.TITLE_COLOR, 0x9A));
            canvas.drawRoundRect(new RectF(left, y - thickness / 2, done, y + thickness / 2),
                thickness / 2, thickness / 2, paint);
            paint.setColor(0xFFFFFFFF);
            canvas.drawCircle(Math.max(left + thumbSize / 2, Math.min(right - thumbSize / 2, done)), y,
                thumbSize / 2, paint);
        }
        paint.setTextAlign(Paint.Align.CENTER);
    }

    /**
     * Draw a line of text inside a key, scrolling it when it does not fit.
     *
     * <p>A track name was drawn straight onto the canvas with no width to
     * respect, so a long one ran out past the edge of the key and over its
     * neighbour. Cutting it short with an ellipsis keeps it inside but loses
     * the end of the name, which on a now-playing key is usually the part
     * worth reading, so a line that does not fit scrolls instead: it waits a
     * moment, travels, and waits again at the end before starting over.
     *
     * <p>The clip is what guarantees the key's bounds are kept whatever the
     * text does. Each line animates from its own start time, so two lines on
     * one key do not march in lockstep.
     */
    private void drawFittedText(
        Canvas canvas,
        String text,
        float left,
        float right,
        float baseline,
        Paint paint,
        String key
    ) {
        if (text == null || text.isEmpty() || right <= left) return;
        float width = right - left;
        float needed = paint.measureText(text);
        Paint.Align align = paint.getTextAlign();
        if (needed <= width) {
            marqueeSince.remove(key);
            float x = align == Paint.Align.CENTER ? (left + right) / 2f
                : align == Paint.Align.RIGHT ? right : left;
            canvas.drawText(text, x, baseline, paint);
            return;
        }

        long now = SystemClock.uptimeMillis();
        if (!text.equals(marqueeText.get(key))) {
            marqueeText.put(key, text);
            marqueeSince.remove(key);
        }
        Long since = marqueeSince.get(key);
        if (since == null) {
            since = now;
            marqueeSince.put(key, now);
        }

        float travel = needed - width;
        long pause = 1200L;
        long moving = (long) (travel / dp(0.035f));
        long cycle = pause * 2 + moving;
        long at = (now - since) % cycle;
        float offset = at < pause ? 0f
            : at > pause + moving ? travel
            : travel * (at - pause) / (float) moving;

        int saved = canvas.save();
        canvas.clipRect(left, baseline + paint.ascent() - dp(2),
            right, baseline + paint.descent() + dp(2));
        Paint.Align was = paint.getTextAlign();
        paint.setTextAlign(Paint.Align.LEFT);
        canvas.drawText(text, left - offset, baseline, paint);
        paint.setTextAlign(was);
        canvas.restoreToCount(saved);
        postInvalidateOnAnimation();
    }

    /**
     * Give the bar back to the track once the seek has actually landed.
     *
     * <p>Spotify keeps reporting the old position for a moment after a seek,
     * so dropping the dragged position as soon as any state arrives would
     * snap the bar backwards and then forwards again. It is held until a
     * reading agrees with it, or until long enough has passed that the seek
     * plainly did not take.
     */
    private void releaseScrub(String buttonId, double progress) {
        Float dragged = seekPreview.get(buttonId);
        if (dragged == null || (draggingSeek != null
            && buttonId.equals(draggingSeek.id))) {
            return;
        }
        Long since = scrubbedAt.get(buttonId);
        boolean landed = Math.abs(progress - dragged) < 0.05;
        boolean waited = since == null
            || SystemClock.uptimeMillis() - since > 5000L;
        if (landed || waited) {
            seekPreview.remove(buttonId);
            scrubbedAt.remove(buttonId);
        }
    }

    private void rememberSeekBar(String keyId, float left, float top,
        float right, float bottom) {
        RectF at = seekBars.get(keyId);
        if (at == null) {
            at = new RectF();
            seekBars.put(keyId, at);
        }
        at.set(left, top, right, bottom);
    }

    /** The dragged position while a scrub is in progress, else the real one. */
    private float shownProgress(String keyId, double progress) {
        Float dragged = seekPreview.get(keyId);
        return dragged != null
            ? dragged
            : (float) Math.max(0, Math.min(1, progress));
    }

    /**
     * The now-playing key whose progress bar is under this touch, or null.
     *
     * <p>Only the bar scrubs, not the whole key: a horizontal drag anywhere
     * else is how pages are turned, and a key that ate that gesture would
     * strand anyone on the page it sits on. The band accepted is taller than
     * the bar is drawn, because the bar is two pixels of line.
     */
    private VirtualDeckLayout.Button seekAt(VirtualDeckLayout.Button button, float x, float y) {
        if (button == null) return null;
        KeyState state = keyStates.get(button.id);
        if (state == null || state.progress < 0) return null;
        RectF bar = seekBars.get(button.id);
        if (bar == null) return null;
        float reach = dp(14);
        return x >= bar.left - reach && x <= bar.right + reach
            && y >= bar.top - reach && y <= bar.bottom + reach
            ? button
            : null;
    }

    private void scrubTo(float x) {
        RectF bar = seekBars.get(draggingSeek.id);
        if (bar == null || bar.width() <= 0) return;
        seekPreview.put(draggingSeek.id,
            Math.max(0f, Math.min(1f, (x - bar.left) / bar.width())));
        invalidate();
    }

    private void sendScrub(VirtualDeckLayout.Button scrubbed, boolean finalValue) {
        if (scrubbed == null) return;
        Float at = seekPreview.get(scrubbed.id);
        if (at == null) return;
        int level = Math.round(at * 100f);
        long now = SystemClock.uptimeMillis();
        if (!finalValue && now - lastLevelSentAt < 120) return;
        lastLevelSentAt = now;
        if (finalValue) scrubbedAt.put(scrubbed.id, now);
        sink.sendLevel(scrubbed.id, level);
    }

    /// A knob is a ring with a gap at the bottom and its number inside; a
    /// fader is a track with a handle. Both are dragged, not pressed.
    private void drawDial(
        Canvas canvas,
        VirtualDeckLayout.Button button,
        RectF area,
        int accent,
        float cell,
        float level
    ) {
        float value = Math.max(0f, Math.min(1f, level));
        boolean known = Float.isFinite(level) && level >= 0f;
        float lift = button.showTitle ? cell * 0.10f : 0f;
        paint.setStyle(Paint.Style.FILL);
        if ("fader".equals(button.control)) {
            boolean upright = button.rowSpan >= button.columnSpan;
            float pad = cell * 0.20f;
            float thickness = Math.max(dp(5), cell * 0.10f);
            float length = (upright ? area.height() : area.width())
                - pad * 2f - lift * 2f;
            float centreX = area.centerX();
            float centreY = area.centerY() - lift;
            float half = length / 2f;
            boolean temperature = "temperature".equals(button.colorMode);
            int warm = VirtualDeckColorPicker.temperature(button.minimum);
            int cool = VirtualDeckColorPicker.temperature(button.maximum);
            paint.setColor(withAlpha(VirtualDeckStyle.TITLE_COLOR, 0x3C));
            if (temperature) paint.setAlpha(255);
            if (temperature) paint.setShader(upright
                ? new LinearGradient(0, centreY + half, 0, centreY - half, warm, cool, Shader.TileMode.CLAMP)
                : new LinearGradient(centreX - half, 0, centreX + half, 0, warm, cool, Shader.TileMode.CLAMP));
            if (upright) {
                canvas.drawRoundRect(
                    centreX - thickness / 2f, centreY - half,
                    centreX + thickness / 2f, centreY + half,
                    thickness / 2f, thickness / 2f, paint);
                paint.setShader(null);
                if (!known) return;
                paint.setColor(accent);
                if (temperature) paint.setColor(Color.TRANSPARENT);
                canvas.drawRoundRect(
                    centreX - thickness / 2f, centreY + half - length * value,
                    centreX + thickness / 2f, centreY + half,
                    thickness / 2f, thickness / 2f, paint);
                float knob = centreY + half - length * value;
                paint.setColor(0xFFFFFFFF);
                canvas.drawRoundRect(
                    centreX - thickness * 1.05f, knob - thickness * 0.75f,
                    centreX + thickness * 1.05f, knob + thickness * 0.75f,
                    thickness * 0.4f, thickness * 0.4f, paint);
            } else {
                canvas.drawRoundRect(
                    centreX - half, centreY - thickness / 2f,
                    centreX + half, centreY + thickness / 2f,
                    thickness / 2f, thickness / 2f, paint);
                paint.setShader(null);
                if (!known) return;
                paint.setColor(accent);
                if (temperature) paint.setColor(Color.TRANSPARENT);
                canvas.drawRoundRect(
                    centreX - half, centreY - thickness / 2f,
                    centreX - half + length * value, centreY + thickness / 2f,
                    thickness / 2f, thickness / 2f, paint);
                float knob = centreX - half + length * value;
                paint.setColor(0xFFFFFFFF);
                canvas.drawRoundRect(
                    knob - thickness * 0.75f, centreY - thickness * 1.05f,
                    knob + thickness * 0.75f, centreY + thickness * 1.05f,
                    thickness * 0.4f, thickness * 0.4f, paint);
            }
            return;
        }

        float size = Math.min(area.width(), area.height()) * 0.66f;
        float thickness = Math.max(dp(3), size * 0.11f);
        float centreX = area.centerX();
        float centreY = area.centerY() - lift;
        RectF ring = new RectF(
            centreX - size / 2f + thickness / 2f,
            centreY - size / 2f + thickness / 2f,
            centreX + size / 2f - thickness / 2f,
            centreY + size / 2f - thickness / 2f);
        stroke.setStrokeWidth(thickness);
        stroke.setStrokeCap(Paint.Cap.ROUND);
        stroke.setColor(withAlpha(VirtualDeckStyle.TITLE_COLOR, 0x3C));
        canvas.drawArc(ring, 135f, 270f, false, stroke);
        if (value > 0f) {
            stroke.setColor(accent);
            canvas.drawArc(ring, 135f, 270f * value, false, stroke);
        }
        stroke.setStrokeCap(Paint.Cap.BUTT);
        paint.setColor(VirtualDeckStyle.TITLE_COLOR);
        paint.setTextAlign(Paint.Align.CENTER);
        paint.setTextSize(size * 0.30f);
        paint.setTypeface(android.graphics.Typeface.create(
            "sans-serif-medium", android.graphics.Typeface.NORMAL));
        canvas.drawText(
            known ? String.valueOf(Math.round(value * 100f)) : "—",
            centreX,
            centreY + size * 0.11f,
            paint);
    }

    private float borderWidthForGlow(float cell, int layer, float glowUnit) {
        return Math.max(dp(2), cell * VirtualDeckStyle.BORDER_RATIO)
            + glowUnit * layer * 2f;
    }

    private void drawMonitor(
        Canvas canvas,
        MonitorState monitor,
        RectF area,
        int accent,
        boolean enabled
    ) {
        int foreground = enabled ? accent : VirtualDeckStyle.DISABLED_CONTENT_COLOR;
        float unit = Math.min(area.width(), area.height());
        boolean compact = area.width() < area.height() * 1.35f;
        String kind = normalizeMonitorKind(monitor.visualization);
        drawMonitorHeader(canvas, monitor, area, unit);

        float valueY;
        float valueSize;
        if ("circle".equals(kind)) {
            float size = unit * 0.62f;
            float strokeWidth = Math.max(dp(3), unit * 0.05f);
            float radius = Math.max(1, (size - strokeWidth) / 2f);
            RectF circle = new RectF(
                area.centerX() - radius,
                area.top + area.height() * 0.60f - radius,
                area.centerX() + radius,
                area.top + area.height() * 0.60f + radius
            );
            stroke.setStyle(Paint.Style.STROKE);
            stroke.setStrokeCap(Paint.Cap.ROUND);
            stroke.setStrokeWidth(strokeWidth);
            stroke.setColor(monitor.trackColor);
            canvas.drawArc(circle, -90, 360, false, stroke);
            stroke.setColor(foreground);
            canvas.drawArc(
                circle,
                -90,
                360f * normalized(monitor.value, monitor.minimum, monitor.maximum),
                false,
                stroke
            );
            valueY = area.top + area.height() * 0.60f;
            valueSize = unit * 0.19f;
        } else if ("linear-bar".equals(kind)) {
            float height = Math.max(dp(4), unit * 0.055f);
            RectF track = new RectF(
                area.left + unit * 0.12f,
                area.top + area.height() * 0.75f,
                area.right - unit * 0.12f,
                area.top + area.height() * 0.75f + height
            );
            paint.setColor(monitor.trackColor);
            canvas.drawRoundRect(track, height / 2, height / 2, paint);
            track.right = track.left + track.width()
                * normalized(monitor.value, monitor.minimum, monitor.maximum);
            paint.setColor(foreground);
            canvas.drawRoundRect(track, height / 2, height / 2, paint);
            valueY = area.top + area.height() * 0.46f + unit * 0.065f;
            valueSize = unit * (compact ? 0.235f : 0.22f);
        } else if ("sparkline".equals(kind)) {
            RectF history = new RectF(
                area.left + unit * 0.10f,
                area.top + area.height() * 0.56f,
                area.right - unit * 0.10f,
                area.top + area.height() * 0.82f
            );
            drawHistory(canvas, monitor.history, history, foreground,
                monitor.minimum, monitor.maximum);
            valueY = area.top + area.height() * 0.42f + unit * 0.065f;
            valueSize = unit * (compact ? 0.205f : 0.20f);
        } else {
            valueY = area.top + area.height() * 0.54f + unit * 0.065f;
            valueSize = unit * (compact ? 0.28f : 0.25f);
        }

        paint.setTextAlign(Paint.Align.CENTER);
        paint.setTypeface(android.graphics.Typeface.create(
            "sans-serif-medium",
            android.graphics.Typeface.NORMAL
        ));
        paint.setColor(enabled ? 0xFFF2F5F7 : VirtualDeckStyle.DISABLED_CONTENT_COLOR);
        paint.setTextSize(valueSize);
        String value = formatMonitorValue(monitor.value, monitor.unit, monitor.decimals);
        if ("circle".equals(kind)) {
            float measured = paint.measureText(value), available = unit * .46f;
            if (measured > available) paint.setTextSize(Math.max(1f, valueSize * available / measured));
            valueY -= (paint.ascent() + paint.descent()) / 2;
        }
        canvas.drawText(value, area.centerX(), valueY, paint);
    }
    private static String normalizeMonitorKind(String value) {
        String kind = value == null ? "text" : value.toLowerCase(Locale.ROOT);
        if ("ring".equals(kind) || "circle".equals(kind)) return "circle";
        if ("bar".equals(kind) || "linear-bar".equals(kind)) return "linear-bar";
        if ("chart".equals(kind)) return "sparkline";
        if ("sparkline".equals(kind)) return kind;
        return "text";
    }

    private void drawMonitorHeader(Canvas canvas, MonitorState monitor, RectF area, float unit) {
        float iconSize = unit * .15f;
        paint.setTypeface(android.graphics.Typeface.create("sans-serif", android.graphics.Typeface.NORMAL));
        paint.setColor(0xFFA8B5BC);
        paint.setTextSize(unit * .095f);
        paint.setTextAlign(Paint.Align.LEFT);
        float available = area.width() - unit * .20f - iconSize - unit * .05f;
        float measured = paint.measureText(monitor.label);
        if (measured > available && measured > 0)
            paint.setTextSize(Math.max(dp(6), paint.getTextSize() * available / measured));
        String label = fitMonitorLabel(monitor.label, available);
        float width = iconSize + unit * .05f + paint.measureText(label);
        float left = area.centerX() - width / 2;
        VirtualDeckMonitorIdentity.draw(canvas, monitor.metric,
            new RectF(left, area.top + unit * .075f, left + iconSize, area.top + unit * .075f + iconSize), stroke);
        float baseline = area.top + unit * .15f - (paint.ascent() + paint.descent()) / 2;
        canvas.drawText(label, left + iconSize + unit * .05f, baseline, paint);
    }

    private String fitMonitorLabel(String label, float width) {
        if (paint.measureText(label) <= width) return label;
        int count = Math.max(0, paint.breakText(label, true, Math.max(1, width - paint.measureText("…")), null));
        // Avoid cutting a UTF-16 surrogate pair while trimming a custom label.
        if (count > 0 && Character.isHighSurrogate(label.charAt(count - 1))) count--;
        return label.substring(0, count) + "…";
    }

    private static String formatMonitorValue(Double value, String unit, int decimals) {
        return value == null
            ? "—"
            : String.format(Locale.ROOT, "%." + decimals + "f%s", value, unit);
    }

    private void drawHistory(
        Canvas canvas,
        float[] values,
        RectF area,
        int color,
        double minimum,
        double maximum
    ) {
        if (values.length < 2) return;
        path.reset();
        boolean started = false;
        for (int index = 0; index < values.length; index++) {
            if (!Float.isFinite(values[index])) continue;
            float x = area.left + area.width() * index / (values.length - 1f);
            float y = area.bottom - area.height()
                * normalized((double) values[index], minimum, maximum);
            if (!started) {
                path.moveTo(x, y);
                started = true;
            } else {
                path.lineTo(x, y);
            }
        }
        stroke.setStyle(Paint.Style.STROKE);
        stroke.setStrokeCap(Paint.Cap.ROUND);
        stroke.setStrokeJoin(Paint.Join.ROUND);
        stroke.setStrokeWidth(Math.max(dp(2), area.width() * 0.018f));
        stroke.setColor(color);
        canvas.drawPath(path, stroke);
    }

    private static float normalized(Double value, double minimum, double maximum) {
        if (value == null || !Double.isFinite(value) || maximum <= minimum) return 0;
        return (float) Math.max(0, Math.min(1, (value - minimum) / (maximum - minimum)));
    }

    private Drawable imageFor(
        VirtualDeckLayout active,
        String icon
    ) {
        VirtualDeckLayout.Asset asset = active.assetFor(icon);
        return asset == null ? null : images.get(asset.id);
    }

    /** Fits the picture inside the key without distorting its proportions. */
    /**
     * Fits the key image inside its icon box without cropping it.
     */
    private void drawKeyImage(
        Canvas canvas,
        Drawable image,
        RectF target,
        float radius
    ) {
        int saved = canvas.save();
        clipPath.reset();
        clipPath.addRoundRect(target, radius, radius, android.graphics.Path.Direction.CW);
        canvas.clipPath(clipPath);

        int intrinsicWidth = Math.max(1, image.getIntrinsicWidth());
        int intrinsicHeight = Math.max(1, image.getIntrinsicHeight());
        float scale = Math.min(
            target.width() / intrinsicWidth,
            target.height() / intrinsicHeight
        );
        int width = Math.max(1, Math.round(intrinsicWidth * scale));
        int height = Math.max(1, Math.round(intrinsicHeight * scale));
        float cx = target.centerX();
        float cy = target.centerY();
        image.setBounds(
            Math.round(cx - width / 2f),
            Math.round(cy - height / 2f),
            Math.round(cx + width / 2f),
            Math.round(cy + height / 2f)
        );
        image.draw(canvas);
        canvas.restoreToCount(saved);
    }

    @Override
    protected boolean verifyDrawable(Drawable who) {
        return images.containsValue(who) || super.verifyDrawable(who);
    }

    private void drawIcon(
        Canvas canvas,
        String icon,
        float cx,
        float cy,
        float size,
        int color
    ) {
        String name = icon == null ? "" : icon.toLowerCase(Locale.ROOT);
        stroke.setColor(color);
        stroke.setStrokeWidth(Math.max(dp(2.5f), size * 0.075f));
        stroke.setStyle(Paint.Style.STROKE);
        float half = size / 2f;
        path.reset();
        switch (name) {
            case "play":
            case "mediaplay":
                paint.setColor(color);
                path.moveTo(cx - half * 0.42f, cy - half * 0.62f);
                path.lineTo(cx + half * 0.65f, cy);
                path.lineTo(cx - half * 0.42f, cy + half * 0.62f);
                path.close();
                canvas.drawPath(path, paint);
                break;
            case "pause":
                paint.setColor(color);
                canvas.drawRoundRect(cx - half * 0.48f, cy - half * 0.65f,
                    cx - half * 0.10f, cy + half * 0.65f, dp(3), dp(3), paint);
                canvas.drawRoundRect(cx + half * 0.10f, cy - half * 0.65f,
                    cx + half * 0.48f, cy + half * 0.65f, dp(3), dp(3), paint);
                break;
            case "micoff":
                canvas.drawRoundRect(cx - half * 0.28f, cy - half * 0.70f,
                    cx + half * 0.28f, cy + half * 0.20f,
                    half * 0.28f, half * 0.28f, stroke);
                canvas.drawArc(cx - half * 0.55f, cy - half * 0.10f,
                    cx + half * 0.55f, cy + half * 0.62f,
                    0, 180, false, stroke);
                canvas.drawLine(cx, cy + half * 0.62f,
                    cx, cy + half * 0.85f, stroke);
                canvas.drawLine(cx - half * 0.78f, cy - half * 0.78f,
                    cx + half * 0.78f, cy + half * 0.78f, stroke);
                break;
            case "micon":
                paint.setColor(color);
                canvas.drawRoundRect(cx - half * 0.28f, cy - half * 0.70f,
                    cx + half * 0.28f, cy + half * 0.20f,
                    half * 0.28f, half * 0.28f, paint);
                canvas.drawArc(cx - half * 0.55f, cy - half * 0.10f,
                    cx + half * 0.55f, cy + half * 0.62f,
                    0, 180, false, stroke);
                canvas.drawLine(cx, cy + half * 0.62f,
                    cx, cy + half * 0.85f, stroke);
                canvas.drawLine(cx - half * 0.35f, cy + half * 0.85f,
                    cx + half * 0.35f, cy + half * 0.85f, stroke);
                break;
            case "mic":
            case "microphone":
                canvas.drawRoundRect(cx - half * 0.28f, cy - half * 0.70f,
                    cx + half * 0.28f, cy + half * 0.20f,
                    half * 0.28f, half * 0.28f, stroke);
                canvas.drawArc(cx - half * 0.55f, cy - half * 0.10f,
                    cx + half * 0.55f, cy + half * 0.62f,
                    0, 180, false, stroke);
                canvas.drawLine(cx, cy + half * 0.62f,
                    cx, cy + half * 0.85f, stroke);
                canvas.drawLine(cx - half * 0.35f, cy + half * 0.85f,
                    cx + half * 0.35f, cy + half * 0.85f, stroke);
                break;
            case "volume":
            case "volumeup":
            case "volumedown":
                paint.setColor(color);
                path.moveTo(cx - half * 0.72f, cy - half * 0.24f);
                path.lineTo(cx - half * 0.38f, cy - half * 0.24f);
                path.lineTo(cx, cy - half * 0.58f);
                path.lineTo(cx, cy + half * 0.58f);
                path.lineTo(cx - half * 0.38f, cy + half * 0.24f);
                path.lineTo(cx - half * 0.72f, cy + half * 0.24f);
                path.close();
                canvas.drawPath(path, paint);
                canvas.drawArc(cx - half * 0.05f, cy - half * 0.48f,
                    cx + half * 0.72f, cy + half * 0.48f,
                    -55, 110, false, stroke);
                break;
            case "folder":
                canvas.drawRoundRect(cx - half * 0.72f, cy - half * 0.36f,
                    cx + half * 0.72f, cy + half * 0.58f,
                    half * 0.12f, half * 0.12f, stroke);
                path.moveTo(cx - half * 0.62f, cy - half * 0.36f);
                path.lineTo(cx - half * 0.30f, cy - half * 0.66f);
                path.lineTo(cx + half * 0.05f, cy - half * 0.66f);
                path.lineTo(cx + half * 0.28f, cy - half * 0.36f);
                canvas.drawPath(path, stroke);
                break;
            case "launch":
            case "open":
                canvas.drawRoundRect(cx - half * 0.66f, cy - half * 0.66f,
                    cx + half * 0.42f, cy + half * 0.42f,
                    half * 0.12f, half * 0.12f, stroke);
                canvas.drawLine(cx - half * 0.05f, cy + half * 0.05f,
                    cx + half * 0.68f, cy - half * 0.68f, stroke);
                canvas.drawLine(cx + half * 0.26f, cy - half * 0.68f,
                    cx + half * 0.68f, cy - half * 0.68f, stroke);
                canvas.drawLine(cx + half * 0.68f, cy - half * 0.68f,
                    cx + half * 0.68f, cy - half * 0.26f, stroke);
                break;
            case "url":
            case "website":
                canvas.drawCircle(cx, cy, half * 0.72f, stroke);
                canvas.drawOval(cx - half * 0.35f, cy - half * 0.72f,
                    cx + half * 0.35f, cy + half * 0.72f, stroke);
                canvas.drawLine(cx - half * 0.70f, cy,
                    cx + half * 0.70f, cy, stroke);
                break;
            case "home":
                canvas.drawLine(cx - half * 0.78f, cy - half * 0.04f,
                    cx, cy - half * 0.74f, stroke);
                canvas.drawLine(cx, cy - half * 0.74f,
                    cx + half * 0.78f, cy - half * 0.04f, stroke);
                canvas.drawLine(cx - half * 0.54f, cy - half * 0.20f,
                    cx - half * 0.54f, cy + half * 0.66f, stroke);
                canvas.drawLine(cx + half * 0.54f, cy - half * 0.20f,
                    cx + half * 0.54f, cy + half * 0.66f, stroke);
                canvas.drawLine(cx - half * 0.54f, cy + half * 0.66f,
                    cx + half * 0.54f, cy + half * 0.66f, stroke);
                break;
            case "hotkey":
                canvas.drawRect(cx - half * 0.76f, cy - half * 0.44f,
                    cx + half * 0.76f, cy + half * 0.44f, stroke);
                canvas.drawLine(cx - half * 0.44f, cy - half * 0.14f,
                    cx + half * 0.44f, cy - half * 0.14f, stroke);
                canvas.drawLine(cx - half * 0.30f, cy + half * 0.18f,
                    cx + half * 0.30f, cy + half * 0.18f, stroke);
                break;
            case "lock":
                canvas.drawRect(cx - half * 0.52f, cy - half * 0.10f,
                    cx + half * 0.52f, cy + half * 0.62f, stroke);
                canvas.drawArc(cx - half * 0.34f, cy - half * 0.70f,
                    cx + half * 0.34f, cy + half * 0.02f,
                    180f, 180f, false, stroke);
                break;
            case "memory":
                canvas.drawRect(cx - half * 0.78f, cy - half * 0.44f,
                    cx + half * 0.78f, cy + half * 0.30f, stroke);
                canvas.drawRect(cx - half * 0.52f, cy - half * 0.20f,
                    cx - half * 0.14f, cy + half * 0.08f, stroke);
                canvas.drawRect(cx + half * 0.14f, cy - half * 0.20f,
                    cx + half * 0.52f, cy + half * 0.08f, stroke);
                canvas.drawLine(cx - half * 0.50f, cy + half * 0.30f,
                    cx - half * 0.50f, cy + half * 0.58f, stroke);
                canvas.drawLine(cx, cy + half * 0.30f,
                    cx, cy + half * 0.58f, stroke);
                canvas.drawLine(cx + half * 0.50f, cy + half * 0.30f,
                    cx + half * 0.50f, cy + half * 0.58f, stroke);
                break;
            case "sleep":
                // a crescent
                path.addArc(cx - half * 0.70f, cy - half * 0.70f,
                    cx + half * 0.70f, cy + half * 0.70f, 60f, 240f);
                path.addArc(cx - half * 0.34f, cy - half * 0.78f,
                    cx + half * 0.86f, cy + half * 0.62f, 300f, -240f);
                canvas.drawPath(path, stroke);
                break;
            case "displayoff":
                canvas.drawRoundRect(cx - half * 0.76f, cy - half * 0.58f,
                    cx + half * 0.76f, cy + half * 0.34f,
                    half * 0.12f, half * 0.12f, stroke);
                canvas.drawLine(cx - half * 0.30f, cy + half * 0.62f,
                    cx + half * 0.30f, cy + half * 0.62f, stroke);
                canvas.drawLine(cx - half * 0.58f, cy - half * 0.74f,
                    cx + half * 0.58f, cy + half * 0.50f, stroke);
                break;
            case "restart":
                canvas.drawArc(cx - half * 0.62f, cy - half * 0.62f,
                    cx + half * 0.62f, cy + half * 0.62f,
                    -40f, 290f, false, stroke);
                canvas.drawLine(cx + half * 0.48f, cy - half * 0.40f,
                    cx + half * 0.70f, cy - half * 0.04f, stroke);
                canvas.drawLine(cx + half * 0.48f, cy - half * 0.40f,
                    cx + half * 0.16f, cy - half * 0.30f, stroke);
                break;
            case "shutdown":
                canvas.drawArc(cx - half * 0.62f, cy - half * 0.52f,
                    cx + half * 0.62f, cy + half * 0.72f,
                    -60f, 300f, false, stroke);
                canvas.drawLine(cx, cy - half * 0.78f, cx, cy - half * 0.06f,
                    stroke);
                break;
            case "shuffle":
                canvas.drawLine(cx - half * 0.70f, cy - half * 0.38f,
                    cx + half * 0.44f, cy + half * 0.38f, stroke);
                canvas.drawLine(cx - half * 0.70f, cy + half * 0.38f,
                    cx + half * 0.44f, cy - half * 0.38f, stroke);
                canvas.drawLine(cx + half * 0.44f, cy - half * 0.38f,
                    cx + half * 0.16f, cy - half * 0.44f, stroke);
                canvas.drawLine(cx + half * 0.44f, cy + half * 0.38f,
                    cx + half * 0.16f, cy + half * 0.44f, stroke);
                break;
            case "switch":
                canvas.drawRoundRect(cx - half * 0.74f, cy - half * 0.34f,
                    cx + half * 0.74f, cy + half * 0.34f,
                    half * 0.34f, half * 0.34f, stroke);
                paint.setColor(color);
                canvas.drawCircle(cx + half * 0.36f, cy, half * 0.22f, paint);
                break;
            case "lightmode":
                Path palette = new Path();
                palette.moveTo(cx + half * 0.66f, cy + half * 0.05f);
                palette.cubicTo(cx + half * 0.92f, cy - half * 0.75f,
                    cx - half * 0.74f, cy - half * 0.94f, cx - half * 0.76f, cy);
                palette.cubicTo(cx - half * 0.78f, cy + half * 0.82f,
                    cx + half * 0.52f, cy + half * 0.89f, cx + half * 0.26f, cy + half * 0.37f);
                palette.cubicTo(cx + half * 0.08f, cy + half * 0.08f,
                    cx + half * 0.58f, cy + half * 0.34f, cx + half * 0.66f, cy + half * 0.05f);
                palette.close();
                canvas.drawPath(palette, stroke);
                canvas.drawCircle(cx - half * .46f, cy - half * .09f, half * .09f, paint);
                canvas.drawCircle(cx - half * .28f, cy - half * .43f, half * .09f, paint);
                canvas.drawCircle(cx + half * .12f, cy - half * .49f, half * .09f, paint);
                canvas.drawCircle(cx + half * .44f, cy - half * .22f, half * .09f, paint);
                break;
            case "brightness":
                canvas.drawCircle(cx, cy, half * 0.34f, stroke);
                for (int ray = 0; ray < 8; ray++) {
                    double angle = Math.PI * ray / 4.0;
                    float dx = (float) Math.cos(angle);
                    float dy = (float) Math.sin(angle);
                    canvas.drawLine(
                        cx + dx * half * 0.54f, cy + dy * half * 0.54f,
                        cx + dx * half * 0.78f, cy + dy * half * 0.78f,
                        stroke);
                }
                break;
            case "smarthome":
                // A bulb over its base, matching the Lightbulb glyph the desktop
                // side draws for the same icon name.
                canvas.drawCircle(cx, cy - half * 0.18f, half * 0.48f, stroke);
                canvas.drawLine(cx - half * 0.24f, cy + half * 0.36f,
                    cx + half * 0.24f, cy + half * 0.36f, stroke);
                canvas.drawLine(cx - half * 0.18f, cy + half * 0.58f,
                    cx + half * 0.18f, cy + half * 0.58f, stroke);
                break;
            case "settings":
                Path gear = new Path();
                for (int tooth = 0; tooth < 32; tooth++) {
                    double angle = Math.PI * tooth / 16;
                    float radius = half * (tooth % 4 == 0 || tooth % 4 == 3 ? .60f : .78f);
                    float gx = cx + (float) Math.cos(angle) * radius;
                    float gy = cy + (float) Math.sin(angle) * radius;
                    if (tooth == 0) gear.moveTo(gx, gy); else gear.lineTo(gx, gy);
                }
                gear.close();
                canvas.drawPath(gear, stroke);
                canvas.drawCircle(cx, cy, half * .23f, stroke);
                break;
            case "power":
            case "smartplug":
                // The power symbol: a ring broken at the top, with the stem
                // rising through the gap.
                canvas.drawArc(cx - half * 0.56f, cy - half * 0.44f,
                    cx + half * 0.56f, cy + half * 0.68f,
                    -60f, 300f, false, stroke);
                canvas.drawLine(cx, cy - half * 0.76f, cx, cy - half * 0.06f,
                    stroke);
                break;
            case "appvolume":
                canvas.drawRoundRect(cx - half * 0.78f, cy - half * 0.56f,
                    cx + half * 0.16f, cy + half * 0.40f,
                    half * 0.12f, half * 0.12f, stroke);
                canvas.drawArc(cx + half * 0.10f, cy - half * 0.44f,
                    cx + half * 0.58f, cy + half * 0.28f,
                    -70f, 140f, false, stroke);
                canvas.drawArc(cx + half * 0.26f, cy - half * 0.66f,
                    cx + half * 0.90f, cy + half * 0.50f,
                    -70f, 140f, false, stroke);
                break;
            case "display":
                canvas.drawRoundRect(cx - half * 0.80f, cy - half * 0.62f,
                    cx + half * 0.18f, cy + half * 0.18f,
                    half * 0.10f, half * 0.10f, stroke);
                canvas.drawRoundRect(cx - half * 0.18f, cy - half * 0.18f,
                    cx + half * 0.80f, cy + half * 0.62f,
                    half * 0.10f, half * 0.10f, stroke);
                break;
            case "signout":
                canvas.drawLine(cx - half * 0.20f, cy - half * 0.70f,
                    cx - half * 0.70f, cy - half * 0.70f, stroke);
                canvas.drawLine(cx - half * 0.70f, cy - half * 0.70f,
                    cx - half * 0.70f, cy + half * 0.70f, stroke);
                canvas.drawLine(cx - half * 0.70f, cy + half * 0.70f,
                    cx - half * 0.20f, cy + half * 0.70f, stroke);
                canvas.drawLine(cx - half * 0.10f, cy,
                    cx + half * 0.72f, cy, stroke);
                canvas.drawLine(cx + half * 0.72f, cy,
                    cx + half * 0.40f, cy - half * 0.28f, stroke);
                canvas.drawLine(cx + half * 0.72f, cy,
                    cx + half * 0.40f, cy + half * 0.28f, stroke);
                break;
            case "midi":
                canvas.drawLine(cx - half * 0.62f, cy - half * 0.46f,
                    cx + half * 0.20f, cy - half * 0.62f, stroke);
                canvas.drawLine(cx - half * 0.62f, cy - half * 0.46f,
                    cx - half * 0.62f, cy + half * 0.34f, stroke);
                canvas.drawLine(cx + half * 0.20f, cy - half * 0.62f,
                    cx + half * 0.20f, cy + half * 0.18f, stroke);
                canvas.drawCircle(cx - half * 0.62f, cy + half * 0.46f,
                    half * 0.20f, stroke);
                canvas.drawCircle(cx + half * 0.20f, cy + half * 0.30f,
                    half * 0.20f, stroke);
                canvas.drawLine(cx + half * 0.50f, cy - half * 0.30f,
                    cx + half * 0.78f, cy - half * 0.30f, stroke);
                canvas.drawLine(cx + half * 0.50f, cy + half * 0.06f,
                    cx + half * 0.78f, cy + half * 0.06f, stroke);
                canvas.drawLine(cx + half * 0.50f, cy + half * 0.42f,
                    cx + half * 0.78f, cy + half * 0.42f, stroke);
                break;
            case "chip":
                canvas.drawRect(cx - half * 0.46f, cy - half * 0.46f,
                    cx + half * 0.46f, cy + half * 0.46f, stroke);
                canvas.drawRect(cx - half * 0.18f, cy - half * 0.18f,
                    cx + half * 0.18f, cy + half * 0.18f, stroke);
                canvas.drawLine(cx - half * 0.24f, cy - half * 0.72f,
                    cx - half * 0.24f, cy - half * 0.46f, stroke);
                canvas.drawLine(cx + half * 0.24f, cy - half * 0.72f,
                    cx + half * 0.24f, cy - half * 0.46f, stroke);
                canvas.drawLine(cx - half * 0.24f, cy + half * 0.46f,
                    cx - half * 0.24f, cy + half * 0.72f, stroke);
                canvas.drawLine(cx + half * 0.24f, cy + half * 0.46f,
                    cx + half * 0.24f, cy + half * 0.72f, stroke);
                canvas.drawLine(cx - half * 0.72f, cy - half * 0.24f,
                    cx - half * 0.46f, cy - half * 0.24f, stroke);
                canvas.drawLine(cx - half * 0.72f, cy + half * 0.24f,
                    cx - half * 0.46f, cy + half * 0.24f, stroke);
                canvas.drawLine(cx + half * 0.46f, cy - half * 0.24f,
                    cx + half * 0.72f, cy - half * 0.24f, stroke);
                canvas.drawLine(cx + half * 0.46f, cy + half * 0.24f,
                    cx + half * 0.72f, cy + half * 0.24f, stroke);
                break;
            case "mute":
                canvas.drawLine(cx - half * 0.66f, cy - half * 0.24f,
                    cx - half * 0.66f, cy + half * 0.24f, stroke);
                canvas.drawLine(cx - half * 0.66f, cy - half * 0.24f,
                    cx - half * 0.34f, cy - half * 0.24f, stroke);
                canvas.drawLine(cx - half * 0.66f, cy + half * 0.24f,
                    cx - half * 0.34f, cy + half * 0.24f, stroke);
                canvas.drawLine(cx - half * 0.34f, cy - half * 0.24f,
                    cx + half * 0.02f, cy - half * 0.62f, stroke);
                canvas.drawLine(cx - half * 0.34f, cy + half * 0.24f,
                    cx + half * 0.02f, cy + half * 0.62f, stroke);
                canvas.drawLine(cx + half * 0.02f, cy - half * 0.62f,
                    cx + half * 0.02f, cy + half * 0.62f, stroke);
                canvas.drawLine(cx + half * 0.30f, cy - half * 0.28f,
                    cx + half * 0.72f, cy + half * 0.28f, stroke);
                canvas.drawLine(cx + half * 0.72f, cy - half * 0.28f,
                    cx + half * 0.30f, cy + half * 0.28f, stroke);
                break;
            case "stop":
                canvas.drawRect(cx - half * 0.46f, cy - half * 0.46f,
                    cx + half * 0.46f, cy + half * 0.46f, stroke);
                break;
            case "text":
                canvas.drawLine(cx - half * 0.56f, cy + half * 0.56f,
                    cx - half * 0.06f, cy - half * 0.60f, stroke);
                canvas.drawLine(cx - half * 0.06f, cy - half * 0.60f,
                    cx + half * 0.44f, cy + half * 0.56f, stroke);
                canvas.drawLine(cx - half * 0.34f, cy + half * 0.10f,
                    cx + half * 0.22f, cy + half * 0.10f, stroke);
                break;
            case "soundboard-play":
                canvas.drawLine(cx - half * 0.66f, cy - half * 0.22f,
                    cx - half * 0.66f, cy + half * 0.22f, stroke);
                canvas.drawLine(cx - half * 0.36f, cy - half * 0.52f,
                    cx - half * 0.36f, cy + half * 0.52f, stroke);
                canvas.drawLine(cx - half * 0.06f, cy - half * 0.34f,
                    cx - half * 0.06f, cy + half * 0.34f, stroke);
                canvas.drawLine(cx + half * 0.26f, cy - half * 0.44f,
                    cx + half * 0.26f, cy + half * 0.44f, stroke);
                canvas.drawLine(cx + half * 0.56f, cy - half * 0.20f,
                    cx + half * 0.56f, cy + half * 0.20f, stroke);
                break;
            case "soundboard-stop":
                canvas.drawLine(cx - half * 0.66f, cy - half * 0.22f,
                    cx - half * 0.66f, cy + half * 0.22f, stroke);
                canvas.drawLine(cx - half * 0.36f, cy - half * 0.44f,
                    cx - half * 0.36f, cy + half * 0.44f, stroke);
                canvas.drawRect(cx - half * 0.04f, cy - half * 0.40f,
                    cx + half * 0.66f, cy + half * 0.40f, stroke);
                break;
            case "replay":
                canvas.drawArc(cx - half * 0.60f, cy - half * 0.60f,
                    cx + half * 0.60f, cy + half * 0.60f,
                    120f, 260f, false, stroke);
                canvas.drawLine(cx - half * 0.54f, cy + half * 0.18f,
                    cx - half * 0.30f, cy + half * 0.56f, stroke);
                canvas.drawLine(cx - half * 0.54f, cy + half * 0.18f,
                    cx - half * 0.76f, cy + half * 0.50f, stroke);
                break;
            case "transition":
                canvas.drawLine(cx - half * 0.70f, cy - half * 0.28f,
                    cx + half * 0.54f, cy - half * 0.28f, stroke);
                canvas.drawLine(cx + half * 0.54f, cy - half * 0.28f,
                    cx + half * 0.20f, cy - half * 0.60f, stroke);
                canvas.drawLine(cx + half * 0.70f, cy + half * 0.28f,
                    cx - half * 0.54f, cy + half * 0.28f, stroke);
                canvas.drawLine(cx - half * 0.54f, cy + half * 0.28f,
                    cx - half * 0.20f, cy + half * 0.60f, stroke);
                break;
            case "filter":
                canvas.drawLine(cx - half * 0.70f, cy - half * 0.52f,
                    cx + half * 0.70f, cy - half * 0.52f, stroke);
                canvas.drawLine(cx - half * 0.70f, cy - half * 0.52f,
                    cx - half * 0.12f, cy + half * 0.10f, stroke);
                canvas.drawLine(cx + half * 0.70f, cy - half * 0.52f,
                    cx + half * 0.12f, cy + half * 0.10f, stroke);
                canvas.drawLine(cx - half * 0.12f, cy + half * 0.10f,
                    cx - half * 0.12f, cy + half * 0.62f, stroke);
                canvas.drawLine(cx + half * 0.12f, cy + half * 0.10f,
                    cx + half * 0.12f, cy + half * 0.40f, stroke);
                canvas.drawLine(cx - half * 0.12f, cy + half * 0.62f,
                    cx + half * 0.12f, cy + half * 0.40f, stroke);
                break;
            case "marker":
                canvas.drawLine(cx - half * 0.44f, cy - half * 0.66f,
                    cx - half * 0.44f, cy + half * 0.66f, stroke);
                canvas.drawLine(cx - half * 0.44f, cy - half * 0.60f,
                    cx + half * 0.58f, cy - half * 0.34f, stroke);
                canvas.drawLine(cx + half * 0.58f, cy - half * 0.34f,
                    cx - half * 0.44f, cy - half * 0.06f, stroke);
                break;
            case "delay":
                canvas.drawCircle(cx, cy, half * 0.64f, stroke);
                canvas.drawLine(cx, cy - half * 0.34f, cx, cy, stroke);
                canvas.drawLine(cx, cy, cx + half * 0.32f, cy + half * 0.18f,
                    stroke);
                break;
            case "plugin":
                canvas.drawRect(cx - half * 0.40f, cy - half * 0.22f,
                    cx + half * 0.46f, cy + half * 0.50f, stroke);
                canvas.drawLine(cx - half * 0.18f, cy - half * 0.22f,
                    cx - half * 0.18f, cy - half * 0.66f, stroke);
                canvas.drawLine(cx + half * 0.24f, cy - half * 0.22f,
                    cx + half * 0.24f, cy - half * 0.66f, stroke);
                canvas.drawLine(cx - half * 0.40f, cy + half * 0.14f,
                    cx - half * 0.72f, cy + half * 0.14f, stroke);
                break;
            case "spotifynow":
                canvas.drawLine(cx - half * 0.66f, cy + half * 0.40f,
                    cx - half * 0.66f, cy - half * 0.12f, stroke);
                canvas.drawLine(cx - half * 0.34f, cy + half * 0.40f,
                    cx - half * 0.34f, cy - half * 0.52f, stroke);
                canvas.drawLine(cx - half * 0.02f, cy + half * 0.40f,
                    cx - half * 0.02f, cy - half * 0.24f, stroke);
                canvas.drawLine(cx + half * 0.30f, cy + half * 0.40f,
                    cx + half * 0.30f, cy - half * 0.44f, stroke);
                canvas.drawLine(cx + half * 0.62f, cy + half * 0.40f,
                    cx + half * 0.62f, cy - half * 0.04f, stroke);
                break;
            case "repeat":
            case "spotifyrepeat":
            case "repeatone":
                canvas.drawLine(cx - half * 0.50f, cy - half * 0.42f,
                    cx + half * 0.50f, cy - half * 0.42f, stroke);
                canvas.drawLine(cx + half * 0.50f, cy - half * 0.42f,
                    cx + half * 0.50f, cy + half * 0.10f, stroke);
                canvas.drawLine(cx + half * 0.50f, cy + half * 0.42f,
                    cx - half * 0.50f, cy + half * 0.42f, stroke);
                canvas.drawLine(cx - half * 0.50f, cy + half * 0.42f,
                    cx - half * 0.50f, cy - half * 0.10f, stroke);
                canvas.drawLine(cx - half * 0.50f, cy - half * 0.42f,
                    cx - half * 0.24f, cy - half * 0.64f, stroke);
                canvas.drawLine(cx + half * 0.50f, cy + half * 0.42f,
                    cx + half * 0.24f, cy + half * 0.64f, stroke);
                if (icon.equals("repeatone")) {
                    paint.setStyle(Paint.Style.FILL);
                    paint.setColor(color);
                    paint.setTextAlign(Paint.Align.CENTER);
                    paint.setTextSize(size * .38f);
                    canvas.drawText("1", cx, cy - (paint.ascent() + paint.descent()) / 2f, paint);
                }
                break;
            case "seekforward":
                paint.setColor(color);
                path.moveTo(cx - half * 0.74f, cy - half * 0.48f);
                path.lineTo(cx - half * 0.06f, cy);
                path.lineTo(cx - half * 0.74f, cy + half * 0.48f);
                path.close();
                path.moveTo(cx + half * 0.06f, cy - half * 0.48f);
                path.lineTo(cx + half * 0.74f, cy);
                path.lineTo(cx + half * 0.06f, cy + half * 0.48f);
                path.close();
                canvas.drawPath(path, paint);
                break;
            case "seekback":
                paint.setColor(color);
                path.moveTo(cx + half * 0.74f, cy - half * 0.48f);
                path.lineTo(cx + half * 0.06f, cy);
                path.lineTo(cx + half * 0.74f, cy + half * 0.48f);
                path.close();
                path.moveTo(cx - half * 0.06f, cy - half * 0.48f);
                path.lineTo(cx - half * 0.74f, cy);
                path.lineTo(cx - half * 0.06f, cy + half * 0.48f);
                path.close();
                canvas.drawPath(path, paint);
                break;
            case "spotifyvolume":
                paint.setColor(color);
                canvas.drawLine(cx - half * 0.74f, cy - half * 0.44f,
                    cx + half * 0.74f, cy - half * 0.44f, stroke);
                canvas.drawLine(cx - half * 0.74f, cy,
                    cx + half * 0.74f, cy, stroke);
                canvas.drawLine(cx - half * 0.74f, cy + half * 0.44f,
                    cx + half * 0.74f, cy + half * 0.44f, stroke);
                canvas.drawCircle(cx - half * 0.28f, cy - half * 0.44f,
                    half * 0.17f, paint);
                canvas.drawCircle(cx + half * 0.30f, cy, half * 0.17f, paint);
                canvas.drawCircle(cx - half * 0.10f, cy + half * 0.44f,
                    half * 0.17f, paint);
                break;
            case "spotifyseek":
                canvas.drawLine(cx - half * 0.62f, cy - half * 0.42f,
                    cx - half * 0.06f, cy, stroke);
                canvas.drawLine(cx - half * 0.62f, cy + half * 0.42f,
                    cx - half * 0.06f, cy, stroke);
                canvas.drawLine(cx + half * 0.06f, cy - half * 0.42f,
                    cx + half * 0.62f, cy, stroke);
                canvas.drawLine(cx + half * 0.06f, cy + half * 0.42f,
                    cx + half * 0.62f, cy, stroke);
                break;
            case "spotify":
                canvas.drawCircle(cx, cy, half * 0.70f, stroke);
                canvas.drawLine(cx - half * 0.40f, cy - half * 0.24f,
                    cx + half * 0.40f, cy - half * 0.06f, stroke);
                canvas.drawLine(cx - half * 0.34f, cy + half * 0.04f,
                    cx + half * 0.32f, cy + half * 0.20f, stroke);
                canvas.drawLine(cx - half * 0.26f, cy + half * 0.30f,
                    cx + half * 0.24f, cy + half * 0.42f, stroke);
                break;
            case "heart":
            case "spotifylike":
                canvas.drawLine(cx, cy + half * 0.58f,
                    cx - half * 0.62f, cy - half * 0.06f, stroke);
                canvas.drawLine(cx - half * 0.62f, cy - half * 0.06f,
                    cx - half * 0.30f, cy - half * 0.52f, stroke);
                canvas.drawLine(cx - half * 0.30f, cy - half * 0.52f,
                    cx, cy - half * 0.20f, stroke);
                canvas.drawLine(cx, cy - half * 0.20f,
                    cx + half * 0.30f, cy - half * 0.52f, stroke);
                canvas.drawLine(cx + half * 0.30f, cy - half * 0.52f,
                    cx + half * 0.62f, cy - half * 0.06f, stroke);
                canvas.drawLine(cx + half * 0.62f, cy - half * 0.06f,
                    cx, cy + half * 0.58f, stroke);
                break;
            case "spotifyshuffle":
                canvas.drawLine(cx - half * 0.66f, cy - half * 0.34f,
                    cx + half * 0.40f, cy + half * 0.34f, stroke);
                canvas.drawLine(cx - half * 0.66f, cy + half * 0.34f,
                    cx + half * 0.40f, cy - half * 0.34f, stroke);
                canvas.drawLine(cx + half * 0.40f, cy - half * 0.34f,
                    cx + half * 0.12f, cy - half * 0.44f, stroke);
                canvas.drawLine(cx + half * 0.40f, cy + half * 0.34f,
                    cx + half * 0.12f, cy + half * 0.44f, stroke);
                break;
            case "spotifylist":
                canvas.drawLine(cx - half * 0.62f, cy - half * 0.44f,
                    cx + half * 0.34f, cy - half * 0.44f, stroke);
                canvas.drawLine(cx - half * 0.62f, cy,
                    cx + half * 0.34f, cy, stroke);
                canvas.drawLine(cx - half * 0.62f, cy + half * 0.44f,
                    cx + half * 0.02f, cy + half * 0.44f, stroke);
                canvas.drawCircle(cx + half * 0.44f, cy + half * 0.44f,
                    half * 0.18f, stroke);
                canvas.drawLine(cx + half * 0.62f, cy + half * 0.44f,
                    cx + half * 0.62f, cy - half * 0.14f, stroke);
                break;
            case "close":
                canvas.drawRect(cx - half * 0.64f, cy - half * 0.52f,
                    cx + half * 0.64f, cy + half * 0.52f, stroke);
                canvas.drawLine(cx - half * 0.20f, cy - half * 0.22f,
                    cx + half * 0.30f, cy + half * 0.22f, stroke);
                canvas.drawLine(cx + half * 0.30f, cy - half * 0.22f,
                    cx - half * 0.20f, cy + half * 0.22f, stroke);
                break;
            case "windowmove":
                canvas.drawRect(cx - half * 0.70f, cy - half * 0.50f,
                    cx + half * 0.02f, cy + half * 0.50f, stroke);
                canvas.drawLine(cx + half * 0.22f, cy,
                    cx + half * 0.70f, cy, stroke);
                canvas.drawLine(cx + half * 0.70f, cy,
                    cx + half * 0.44f, cy - half * 0.26f, stroke);
                canvas.drawLine(cx + half * 0.70f, cy,
                    cx + half * 0.44f, cy + half * 0.26f, stroke);
                break;
            case "audiodevice":
                canvas.drawLine(cx - half * 0.66f, cy - half * 0.22f,
                    cx - half * 0.66f, cy + half * 0.22f, stroke);
                canvas.drawLine(cx - half * 0.66f, cy - half * 0.22f,
                    cx - half * 0.34f, cy - half * 0.22f, stroke);
                canvas.drawLine(cx - half * 0.66f, cy + half * 0.22f,
                    cx - half * 0.34f, cy + half * 0.22f, stroke);
                canvas.drawLine(cx - half * 0.34f, cy - half * 0.22f,
                    cx - half * 0.02f, cy - half * 0.58f, stroke);
                canvas.drawLine(cx - half * 0.34f, cy + half * 0.22f,
                    cx - half * 0.02f, cy + half * 0.58f, stroke);
                canvas.drawLine(cx - half * 0.02f, cy - half * 0.58f,
                    cx - half * 0.02f, cy + half * 0.58f, stroke);
                canvas.drawLine(cx + half * 0.26f, cy - half * 0.30f,
                    cx + half * 0.70f, cy - half * 0.30f, stroke);
                canvas.drawLine(cx + half * 0.70f, cy - half * 0.30f,
                    cx + half * 0.50f, cy - half * 0.50f, stroke);
                canvas.drawLine(cx + half * 0.70f, cy + half * 0.30f,
                    cx + half * 0.26f, cy + half * 0.30f, stroke);
                canvas.drawLine(cx + half * 0.26f, cy + half * 0.30f,
                    cx + half * 0.46f, cy + half * 0.50f, stroke);
                break;
            case "windowhotkey":
                canvas.drawRect(cx - half * 0.72f, cy - half * 0.50f,
                    cx + half * 0.34f, cy + half * 0.16f, stroke);
                canvas.drawLine(cx - half * 0.44f, cy - half * 0.20f,
                    cx + half * 0.06f, cy - half * 0.20f, stroke);
                canvas.drawLine(cx + half * 0.10f, cy + half * 0.40f,
                    cx + half * 0.70f, cy + half * 0.40f, stroke);
                canvas.drawLine(cx + half * 0.70f, cy + half * 0.40f,
                    cx + half * 0.46f, cy + half * 0.18f, stroke);
                canvas.drawLine(cx + half * 0.70f, cy + half * 0.40f,
                    cx + half * 0.46f, cy + half * 0.62f, stroke);
                break;
            case "script":
                canvas.drawRect(cx - half * 0.70f, cy - half * 0.52f,
                    cx + half * 0.70f, cy + half * 0.52f, stroke);
                canvas.drawLine(cx - half * 0.46f, cy - half * 0.16f,
                    cx - half * 0.18f, cy + half * 0.04f, stroke);
                canvas.drawLine(cx - half * 0.18f, cy + half * 0.04f,
                    cx - half * 0.46f, cy + half * 0.26f, stroke);
                canvas.drawLine(cx + half * 0.02f, cy + half * 0.26f,
                    cx + half * 0.44f, cy + half * 0.26f, stroke);
                break;
            case "jump":
                canvas.drawLine(cx - half * 0.58f, cy,
                    cx + half * 0.54f, cy, stroke);
                canvas.drawLine(cx + half * 0.54f, cy,
                    cx + half * 0.08f, cy - half * 0.46f, stroke);
                canvas.drawLine(cx + half * 0.54f, cy,
                    cx + half * 0.08f, cy + half * 0.46f, stroke);
                break;
            case "tasklist":
                canvas.drawLine(cx - half * 0.62f, cy - half * 0.46f,
                    cx - half * 0.40f, cy - half * 0.46f, stroke);
                canvas.drawLine(cx - half * 0.62f, cy,
                    cx - half * 0.40f, cy, stroke);
                canvas.drawLine(cx - half * 0.62f, cy + half * 0.46f,
                    cx - half * 0.40f, cy + half * 0.46f, stroke);
                canvas.drawLine(cx - half * 0.16f, cy - half * 0.46f,
                    cx + half * 0.66f, cy - half * 0.46f, stroke);
                canvas.drawLine(cx - half * 0.16f, cy,
                    cx + half * 0.66f, cy, stroke);
                canvas.drawLine(cx - half * 0.16f, cy + half * 0.46f,
                    cx + half * 0.66f, cy + half * 0.46f, stroke);
                break;
            case "cloud":
                canvas.drawCircle(cx - half * 0.28f, cy, half * 0.34f, stroke);
                canvas.drawCircle(cx + half * 0.22f, cy - half * 0.08f,
                    half * 0.30f, stroke);
                canvas.drawLine(cx - half * 0.56f, cy + half * 0.32f,
                    cx + half * 0.50f, cy + half * 0.32f, stroke);
                break;
            case "layers":
                canvas.drawLine(cx, cy - half * 0.62f,
                    cx + half * 0.68f, cy - half * 0.24f, stroke);
                canvas.drawLine(cx + half * 0.68f, cy - half * 0.24f,
                    cx, cy + half * 0.14f, stroke);
                canvas.drawLine(cx, cy + half * 0.14f,
                    cx - half * 0.68f, cy - half * 0.24f, stroke);
                canvas.drawLine(cx - half * 0.68f, cy - half * 0.24f,
                    cx, cy - half * 0.62f, stroke);
                canvas.drawLine(cx - half * 0.68f, cy + half * 0.22f,
                    cx, cy + half * 0.60f, stroke);
                canvas.drawLine(cx, cy + half * 0.60f,
                    cx + half * 0.68f, cy + half * 0.22f, stroke);
                break;
            case "back":
            case "disconnect":
                canvas.drawLine(cx + half * 0.58f, cy,
                    cx - half * 0.54f, cy, stroke);
                canvas.drawLine(cx - half * 0.54f, cy,
                    cx - half * 0.08f, cy - half * 0.46f, stroke);
                canvas.drawLine(cx - half * 0.54f, cy,
                    cx - half * 0.08f, cy + half * 0.46f, stroke);
                break;
            case "record":
                paint.setColor(color);
                canvas.drawCircle(cx, cy, half * 0.56f, paint);
                stroke.setColor(withAlpha(color, 0x60));
                canvas.drawCircle(cx, cy, half * 0.82f, stroke);
                break;
            case "broadcast":
                paint.setColor(color);
                canvas.drawCircle(cx, cy, half * 0.12f, paint);
                canvas.drawArc(cx - half * 0.45f, cy - half * 0.45f,
                    cx + half * 0.45f, cy + half * 0.45f,
                    -52, 104, false, stroke);
                canvas.drawArc(cx - half * 0.78f, cy - half * 0.78f,
                    cx + half * 0.78f, cy + half * 0.78f,
                    -52, 104, false, stroke);
                break;
            case "camera":
                canvas.drawRoundRect(cx - half * 0.72f, cy - half * 0.50f,
                    cx + half * 0.45f, cy + half * 0.50f,
                    half * 0.12f, half * 0.12f, stroke);
                path.moveTo(cx + half * 0.45f, cy - half * 0.25f);
                path.lineTo(cx + half * 0.78f, cy - half * 0.48f);
                path.lineTo(cx + half * 0.78f, cy + half * 0.48f);
                path.lineTo(cx + half * 0.45f, cy + half * 0.25f);
                canvas.drawPath(path, stroke);
                break;
            case "preview":
                canvas.drawCircle(cx - half * 0.40f, cy + half * 0.08f,
                    half * 0.32f, stroke);
                canvas.drawCircle(cx + half * 0.40f, cy + half * 0.08f,
                    half * 0.32f, stroke);
                canvas.drawLine(cx - half * 0.08f, cy + half * 0.02f,
                    cx + half * 0.08f, cy + half * 0.02f, stroke);
                canvas.drawLine(cx - half * 0.72f, cy - half * 0.30f,
                    cx - half * 0.56f, cy - half * 0.12f, stroke);
                canvas.drawLine(cx + half * 0.72f, cy - half * 0.30f,
                    cx + half * 0.56f, cy - half * 0.12f, stroke);
                break;
            case "visibility":
                canvas.drawOval(cx - half * 0.78f, cy - half * 0.44f,
                    cx + half * 0.78f, cy + half * 0.44f, stroke);
                canvas.drawCircle(cx, cy, half * 0.23f, stroke);
                break;
            case "save":
            case "screenshot":
                canvas.drawRoundRect(cx - half * 0.65f, cy - half * 0.65f,
                    cx + half * 0.65f, cy + half * 0.65f,
                    half * 0.10f, half * 0.10f, stroke);
                canvas.drawLine(cx, cy - half * 0.48f,
                    cx, cy + half * 0.28f, stroke);
                canvas.drawLine(cx - half * 0.28f, cy,
                    cx, cy + half * 0.28f, stroke);
                canvas.drawLine(cx + half * 0.28f, cy,
                    cx, cy + half * 0.28f, stroke);
                break;
            case "next":
            case "previous":
                boolean previous = name.equals("previous");
                float direction = previous ? -1f : 1f;
                paint.setColor(color);
                path.moveTo(cx - direction * half * 0.38f, cy - half * 0.56f);
                path.lineTo(cx + direction * half * 0.38f, cy);
                path.lineTo(cx - direction * half * 0.38f, cy + half * 0.56f);
                path.close();
                canvas.drawPath(path, paint);
                canvas.drawLine(cx + direction * half * 0.52f,
                    cy - half * 0.56f, cx + direction * half * 0.52f,
                    cy + half * 0.56f, stroke);
                break;
            case "desktop":
            case "monitor":
            case "scene":
            case "screenshare":
                canvas.drawRoundRect(cx - half * 0.72f, cy - half * 0.55f,
                    cx + half * 0.72f, cy + half * 0.38f,
                    half * 0.09f, half * 0.09f, stroke);
                canvas.drawLine(cx, cy + half * 0.38f,
                    cx, cy + half * 0.67f, stroke);
                canvas.drawLine(cx - half * 0.36f, cy + half * 0.67f,
                    cx + half * 0.36f, cy + half * 0.67f, stroke);
                break;
            default:
                drawShortcutIcon(canvas, cx, cy, half, color);
                break;
        }
    }

    private void drawShortcutIcon(
        Canvas canvas,
        float cx,
        float cy,
        float half,
        int color
    ) {
        stroke.setColor(color);
        canvas.drawRoundRect(cx - half * 0.72f, cy - half * 0.52f,
            cx + half * 0.72f, cy + half * 0.52f,
            half * 0.14f, half * 0.14f, stroke);
        paint.setColor(color);
        for (int row = 0; row < 2; row++) {
            for (int column = 0; column < 3; column++) {
                canvas.drawCircle(
                    cx - half * 0.38f + column * half * 0.38f,
                    cy - half * 0.20f + row * half * 0.38f,
                    half * 0.055f,
                    paint
                );
            }
        }
    }

    @Override
    public boolean onTouchEvent(MotionEvent event) {
        if (scrollingTracks != null) {
            String selected = scrollingTracks.touch(event);
            if (!selected.isEmpty()) {
                sink.sendTrack(scrollingTrackButton, selected);
                performHapticFeedback(HapticFeedbackConstants.KEYBOARD_TAP);
            }
            if (event.getActionMasked() == MotionEvent.ACTION_UP || event.getActionMasked() == MotionEvent.ACTION_CANCEL) {
                scrollingTracks = null; scrollingTrackButton = "";
            }
            return true;
        }
        VirtualDeckLayout active = layout;
        VirtualDeckLayout.Profile activeProfile = profile;
        if (active == null
            || activeProfile == null
            || activeProfile.pages.isEmpty()) {
            return false;
        }
        switch (event.getActionMasked()) {
            case MotionEvent.ACTION_DOWN:
                downX = event.getX();
                downY = event.getY();
                downTime = SystemClock.uptimeMillis();
                navPressed = navigationAt(downX, downY);
                if (navPressed >= 0) {
                    invalidate();
                    return true;
                }
                pressedButton = hitTest(active, downX, downY);
                draggingSeek = seekAt(pressedButton, downX, downY);
                if (draggingSeek != null) {
                    pressedButton = null;
                    lastLevelSentAt = 0;
                    scrubTo(downX);
                    return true;
                }
                if (pressedButton != null) {
                    KeyState pressedState = keyStates.get(pressedButton.id);
                    if (pressedState != null && !pressedState.enabled) pressedButton = null;
                }
                pressConsumed = false;
                cancelHoldTimer();
                if (pressedButton != null && "trackList".equals(pressedButton.control)) {
                    scrollingTracks = trackLists.computeIfAbsent(pressedButton.id,
                        ignored -> new VirtualDeckTrackList(this, active.english));
                    scrollingTrackButton = pressedButton.id;
                    scrollingTracks.touch(event); pressedButton = null; return true;
                }
                if (pressedButton != null && "color".equals(pressedButton.control)) {
                    buttonBounds(grid(active), pressedButton, bounds);
                    colorRegion = VirtualDeckColorPicker.hit(bounds, downX, downY);
                    if (colorRegion != 0) {
                        draggingColor = pressedButton;
                        lastColorSentAt = 0;
                        lastColorSent = "";
                        changeColor(active, downX, downY);
                        sendDraggedColor(false);
                    }
                    pressedButton = null;
                    return true;
                }
                if (pressedButton != null
                    && !"key".equals(pressedButton.control)) {
                    draggingDial = pressedButton;
                    Float held = levels.get(pressedButton.id);
                    KeyState reading = keyStates.get(pressedButton.id);
                    dialStart = volumePreview.resolve(pressedButton.id, held == null ? .5f : held,
                        SystemClock.uptimeMillis(), reading != null && reading.stateKnown && !reading.pending, true);
                    // A fresh drag is not throttled against the last one.
                    lastLevelSentAt = 0;
                    lastLevelSent = -1;
                    performHapticFeedback(HapticFeedbackConstants.KEYBOARD_TAP);
                    return true;
                }
                if (pressedButton != null) {
                    performHapticFeedback(HapticFeedbackConstants.KEYBOARD_TAP);
                    invalidate();
                    if (pressedButton.hasLong) {
                        final VirtualDeckLayout.Button held = pressedButton;
                        longPressRunnable = () -> {
                            longPressRunnable = null;
                            if (pressedButton != held) {
                                return;
                            }
                            pressConsumed = true;
                            pressedButton = null;
                            invalidate();
                            performHapticFeedback(
                                HapticFeedbackConstants.LONG_PRESS);
                            activate(held, "long");
                        };
                        postDelayed(longPressRunnable, LONG_PRESS_MS);
                    }
                }
                return true;
            case MotionEvent.ACTION_MOVE:
                if (draggingSeek != null) {
                    scrubTo(event.getX());
                    sendScrub(draggingSeek, false);
                    return true;
                }
                if (draggingColor != null) {
                    changeColor(active, event.getX(), event.getY());
                    sendDraggedColor(false);
                    return true;
                }
                if (draggingDial != null) {
                    boolean upright =
                        draggingDial.rowSpan >= draggingDial.columnSpan;
                    buttonBounds(grid(active), draggingDial, bounds);
                    float span = Math.max(dp(60),
                        upright ? bounds.height() : bounds.width());
                    float moved = upright
                        ? (downY - event.getY()) / span
                        : (event.getX() - downX) / span;
                    levels.put(
                        draggingDial.id,
                        Math.max(0f, Math.min(1f, dialStart + moved)));
                    invalidate();
                    sendDraggedLevel(false);
                    return true;
                }
                if (pressedButton != null
                    && distance(event.getX(), event.getY(), downX, downY)
                        > dp(22)) {
                    pressedButton = null;
                    cancelHoldTimer();
                    invalidate();
                }
                return true;
            case MotionEvent.ACTION_UP:
                if (draggingSeek != null) {
                    VirtualDeckLayout.Button scrubbed = draggingSeek;
                    scrubTo(event.getX());
                    sendScrub(scrubbed, true);
                    draggingSeek = null;
                    // The preview stands until the next state arrives, so the
                    // bar does not snap back to where the track was while the
                    // seek is still travelling.
                    performHapticFeedback(HapticFeedbackConstants.KEYBOARD_TAP);
                    return true;
                }
                if (navPressed >= 0) {
                    int used = navPressed;
                    navPressed = -1;
                    if (navigationAt(event.getX(), event.getY()) == used) {
                        useNavigation(used);
                    } else {
                        invalidate();
                    }
                    return true;
                }
                if (draggingColor != null) {
                    changeColor(active, event.getX(), event.getY());
                    sendDraggedColor(true);
                    draggingColor = null;
                    performHapticFeedback(HapticFeedbackConstants.KEYBOARD_TAP);
                    invalidate();
                    return true;
                }
                if (draggingDial != null) {
                    VirtualDeckLayout.Button dialled = draggingDial;
                    draggingDial = null;
                    pressedButton = null;
                    sendDraggedLevel(dialled, true);
                    performHapticFeedback(HapticFeedbackConstants.KEYBOARD_TAP);
                    invalidate();
                    return true;
                }
                VirtualDeckLayout.Button selected = pressedButton;
                pressedButton = null;
                cancelHoldTimer();
                invalidate();
                if (pressConsumed) {
                    pressConsumed = false;
                    return true;
                }
                if (selected != null
                    && SystemClock.uptimeMillis() - downTime < 1000) {
                    handleTap(selected);
                    performClick();
                    return true;
                }
                float dx = event.getX() - downX;
                if (activeProfile.pages.size() > 1
                    && Math.abs(dx) > Math.max(dp(56), getWidth() * 0.12f)) {
                    pageIndex = dx < 0
                        ? (pageIndex + 1) % activeProfile.pages.size()
                        : (pageIndex - 1 + activeProfile.pages.size())
                            % activeProfile.pages.size();
                    pageHistory.clear();
                    reportView();
                    invalidate();
                }
                return true;
            case MotionEvent.ACTION_CANCEL:
                if (draggingSeek != null) {
                    seekPreview.remove(draggingSeek.id);
                    draggingSeek = null;
                }
                navPressed = -1;
                draggingColor = null;
                draggingDial = null;
                pressedButton = null;
                cancelHoldTimer();
                pressConsumed = false;
                invalidate();
                return true;
            default:
                return true;
        }
    }

    @Override
    public boolean performClick() {
        super.performClick();
        return true;
    }

    private void changeColor(VirtualDeckLayout active, float x, float y) {
        buttonBounds(grid(active), draggingColor, bounds);
        KeyState state = keyStates.get(draggingColor.id);
        int initial = state != null && state.color != null ? state.color : draggingColor.color;
        int selected = selectedColors.getOrDefault(draggingColor.id, initial);
        selectedColors.put(draggingColor.id, VirtualDeckColorPicker.select(bounds,
            selectionFor(draggingColor.id, selected), x, y, colorRegion));
        invalidate();
    }

    private void sendDraggedLevel(boolean finalValue) {
        sendDraggedLevel(draggingDial, finalValue);
    }

    /**
     * Send where the fader is now, and keep sending while it moves.
     *
     * <p>Written the way {@link #sendDraggedColor} is, and for the same
     * reason: a drag produces far more positions than a bulb can be told
     * about. Before this the level went out once, from the finger coming off,
     * so a brightness or a colour temperature only moved after the drag had
     * finished while a colour followed the finger.
     */
    private void sendDraggedLevel(VirtualDeckLayout.Button dialled, boolean finalValue) {
        if (dialled == null) return;
        Float settled = levels.get(dialled.id);
        if (settled == null) return;
        int level = Math.round(settled * 100f);
        long now = SystemClock.uptimeMillis();
        if ((!finalValue && level == lastLevelSent && dialled.id.equals(lastLevelId))
            || (!finalValue && now - lastLevelSentAt < 80)) return;
        lastLevelId = dialled.id;
        lastLevelSent = level;
        lastLevelSentAt = now;
        if ("spotify".equalsIgnoreCase(dialled.action) && "volume".equalsIgnoreCase(dialled.value))
            volumePreview.hold(dialled.id, settled, now);
        sink.sendLevel(dialled.id, level);
    }

    private void sendDraggedColor(boolean finalValue) {
        String color = VirtualDeckColorPicker.hex(selectedColors.getOrDefault(draggingColor.id, draggingColor.color));
        long now = SystemClock.uptimeMillis();
        if (color.equals(lastColorSent) || (!finalValue && now - lastColorSentAt < 80)) return;
        lastColorSent = color;
        lastColorSentAt = now;
        sink.sendColor(draggingColor.id, color);
    }

    private float[] selectionFor(String buttonId, int rgb) {
        float[] selection = colorSelections.get(buttonId);
        if (selection == null) {
            selection = new float[3];
            Color.colorToHSV(rgb, selection);
            colorSelections.put(buttonId, selection);
        }
        return selection;
    }

    /// A key with no double press fires at once; only a key that has one
    /// waits to see whether a second tap is coming, so the common case keeps
    /// its immediate response.
    private void handleTap(VirtualDeckLayout.Button button) {
        if (!button.hasDouble) {
            activate(button, "press");
            return;
        }
        if (pendingTap == button && pendingTapRunnable != null) {
            removeCallbacks(pendingTapRunnable);
            pendingTapRunnable = null;
            pendingTap = null;
            activate(button, "double");
            return;
        }
        cancelPendingTap();
        pendingTap = button;
        pendingTapRunnable = () -> {
            pendingTapRunnable = null;
            pendingTap = null;
            activate(button, "press");
        };
        postDelayed(pendingTapRunnable, DOUBLE_PRESS_WINDOW_MS);
    }

    private void cancelPendingTap() {
        if (pendingTapRunnable != null) {
            removeCallbacks(pendingTapRunnable);
            pendingTapRunnable = null;
        }
        pendingTap = null;
    }

    private void cancelHoldTimer() {
        if (longPressRunnable != null) {
            removeCallbacks(longPressRunnable);
            longPressRunnable = null;
        }
    }

    private void activate(VirtualDeckLayout.Button button) {
        activate(button, "press");
    }

    private void activate(VirtualDeckLayout.Button button, String press) {
        KeyState state = keyStates.get(button.id);
        if (state != null && !state.enabled) {
            return;
        }
        if ("page".equalsIgnoreCase(button.action)) {
            VirtualDeckLayout.Profile activeProfile = profile;
            if (activeProfile != null) {
                for (int index = 0;
                    index < activeProfile.pages.size();
                    index++) {
                    VirtualDeckLayout.Page page = activeProfile.pages.get(index);
                    if (page.id.equalsIgnoreCase(button.value)
                        || page.name.equalsIgnoreCase(button.value)) {
                        pageHistory.push(pageIndex);
                        pageIndex = index;
                        reportView();
                        invalidate();
                        return;
                    }
                }
            }
            return;
        }
        if ("back".equalsIgnoreCase(button.action)) {
            if (!pageHistory.isEmpty()) {
                pageIndex = pageHistory.pop();
                reportView();
                invalidate();
            }
            return;
        }
        if ("home".equalsIgnoreCase(button.action)) {
            // The history is cleared as well as the page reset: after Home a
            // stray Back should not walk back down into pages already left.
            pageHistory.clear();
            pageIndex = 0;
            reportView();
            invalidate();
            return;
        }
        boolean active = effectiveToggleState(button.id, state);
        if (button.toggle && !"smarthome".equalsIgnoreCase(button.action)
            && !"spotify".equalsIgnoreCase(button.action)) {
            active = !active;
            toggleStates.put(button.id, active);
            PendingToggleState pending = new PendingToggleState(
                active,
                SystemClock.uptimeMillis() + TOGGLE_CONFIRMATION_TIMEOUT_MS
            );
            pendingToggleStates.put(button.id, pending);
            postDelayed(() -> {
                if (pendingToggleStates.get(button.id) == pending) {
                    pendingToggleStates.remove(button.id);
                    invalidate();
                }
            }, TOGGLE_CONFIRMATION_TIMEOUT_MS);
            invalidate();
        }
        sink.send(button.id, press, active);
    }

    private boolean effectiveToggleState(String buttonId, KeyState state) {
        PendingToggleState pending = pendingToggleStates.get(buttonId);
        if (pending != null) {
            if (SystemClock.uptimeMillis() < pending.expiresAt) {
                return pending.active;
            }
            pendingToggleStates.remove(buttonId);
        }
        return state != null
            ? state.active
            : Boolean.TRUE.equals(toggleStates.get(buttonId));
    }

    private VirtualDeckLayout.Button hitTest(
        VirtualDeckLayout active,
        float x,
        float y
    ) {
        Grid grid = grid(active);
        // Same set the draw pass uses, so a pinned key is pressable from
        // every page rather than only the one that declares it.
        VirtualDeckLayout.Profile activeProfile = profile;
        if (activeProfile == null) {
            return null;
        }
        for (VirtualDeckLayout.Button button : visibleButtons(activeProfile)) {
            buttonBounds(grid, button, bounds);
            if (bounds.contains(x, y)) {
                return button;
            }
        }
        return null;
    }

    private Grid grid(VirtualDeckLayout active) {
        float horizontalInset = dp(18);
        float verticalInset = dp(VirtualDeckStyle.DECK_VERTICAL_INSET);
        VirtualDeckLayout.Profile activeProfile = profile;
        boolean navigation = activeProfile != null && activeProfile.pages.size() > 1;
        float bottomInset = navigation ? navigationBottomInset : 0;
        float minimumFooter = navigation ? dp(VirtualDeckStyle.NAVIGATION_MINIMUM_FOOTER) : 0;
        // The gap is a share of the cell, not a fixed dp, so the spacing
        // between keys scales with them - the same ratio the editor and the
        // desktop overlay use.
        float gapRatio = VirtualDeckStyle.GAP_RATIO;
        float paddingRatio = VirtualDeckStyle.PANEL_PADDING_RATIO;
        float cellWidth = Math.max(1,
            (getWidth() - horizontalInset * 2)
                / (active.columns
                    + gapRatio * (active.columns - 1)
                    + paddingRatio * 2));
        float rowUnits = active.rows + gapRatio * (active.rows - 1) + paddingRatio * 2;
        float cellHeight = Math.max(1,
            (getHeight() - bottomInset - verticalInset * 2 - minimumFooter) / rowUnits);
        if (navigation) {
            // Invisible navigation targets may use the panel's empty padding,
            // but must never cover the last row of keys, even in a dense grid.
            cellHeight = Math.max(1, Math.min(cellHeight,
                (getHeight() - bottomInset - verticalInset - dp(VirtualDeckStyle.NAVIGATION_TARGET))
                    / (rowUnits - paddingRatio)));
        }
        float cellSize = Math.min(cellWidth, cellHeight);
        float footer = navigation ? Math.max(minimumFooter,
            dp(VirtualDeckStyle.NAVIGATION_TARGET) - verticalInset - cellSize * paddingRatio) + bottomInset : 0;
        float gap = cellSize * gapRatio;
        float gridWidth = active.columns * cellSize
            + gap * (active.columns - 1);
        float gridHeight = active.rows * cellSize
            + gap * (active.rows - 1);
        float left = Math.max(horizontalInset, (getWidth() - gridWidth) / 2f);
        float usableHeight = getHeight() - footer;
        float top = Math.max(verticalInset, (usableHeight - gridHeight) / 2f);
        return new Grid(left, top, gap, cellSize, cellSize);
    }

    private void buttonBounds(
        Grid grid,
        VirtualDeckLayout.Button button,
        RectF result
    ) {
        float left = grid.left
            + button.column * (grid.cellWidth + grid.gap);
        float top = grid.top
            + button.row * (grid.cellHeight + grid.gap);
        result.set(
            left,
            top,
            left + button.columnSpan * grid.cellWidth
                + (button.columnSpan - 1) * grid.gap,
            top + button.rowSpan * grid.cellHeight
                + (button.rowSpan - 1) * grid.gap
        );
        VirtualDeckLayout active = layout;
        float keyScale = active == null
            ? VirtualDeckStyle.DEFAULT_KEY_SCALE
            : active.keyScale;
        float inset = grid.cellWidth * (1f - keyScale) * 0.5f;
        result.inset(inset, inset);
    }

    private float dp(float value) {
        return value * density;
    }

    private static float distance(float x, float y, float ox, float oy) {
        return (float) Math.hypot(x - ox, y - oy);
    }

    private static int withAlpha(int color, int alpha) {
        return (color & 0x00FFFFFF) | (alpha << 24);
    }

    private static final class Grid {
        final float left;
        final float top;
        final float gap;
        final float cellWidth;
        final float cellHeight;

        Grid(
            float left,
            float top,
            float gap,
            float cellWidth,
            float cellHeight
        ) {
            this.left = left;
            this.top = top;
            this.gap = gap;
            this.cellWidth = cellWidth;
            this.cellHeight = cellHeight;
        }
    }
}
