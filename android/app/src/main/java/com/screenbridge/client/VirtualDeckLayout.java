package com.screenbridge.client;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.IOException;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;

final class VirtualDeckLayout {
    static final int PROTOCOL_VERSION = 3;
    static final int MAXIMUM_ASSETS = 256;
    // Kept in step with VirtualDeckLayout.MaximumColumns on Windows: the
    // editor zooms and pans now, so the grid is no longer limited to what
    // fits on a workbench at once.
    static final int MAXIMUM_COLUMNS = 100;
    static final int MAXIMUM_ROWS = 100;
    final String name;
    boolean english = true;
    boolean reportVisibility;
    final int columns;
    final int rows;
    final String orientation;
    // Desktop-only setting retained for layout compatibility; not a receiver scale.
    final float keyScale;
    final float panelOpacity;
    final int frameColor;
    final boolean hideEmptyKeys;
    final String defaultProfileId;
    final List<Profile> profiles;
    final List<Asset> assets;

    private VirtualDeckLayout(
        String name,
        int columns,
        int rows,
        String orientation,
        float keyScale,
        float panelOpacity,
        int frameColor,
        boolean hideEmptyKeys,
        String defaultProfileId,
        List<Profile> profiles,
        List<Asset> assets
    ) {
        this.name = name;
        this.columns = columns;
        this.rows = rows;
        this.orientation = orientation;
        this.keyScale = keyScale;
        this.panelOpacity = panelOpacity;
        this.frameColor = frameColor;
        this.hideEmptyKeys = hideEmptyKeys;
        this.defaultProfileId = defaultProfileId;
        this.profiles = profiles;
        this.assets = assets;
    }

    Profile defaultProfile() {
        Profile selected = profileFor(defaultProfileId);
        return selected == null ? profiles.get(0) : selected;
    }

    Profile profileFor(String id) {
        if (id == null) {
            return null;
        }
        for (Profile profile : profiles) {
            if (profile.id.equalsIgnoreCase(id)) {
                return profile;
            }
        }
        return null;
    }

    Asset assetFor(String icon) {
        String id = Asset.referencedId(icon);
        if (id == null) {
            return null;
        }
        for (Asset asset : assets) {
            if (asset.id.equals(id)) {
                return asset;
            }
        }
        return null;
    }

    static final class Asset {
        static final String REFERENCE_PREFIX = "asset:";
        final String id;
        final String mime;
        final long length;
        final String sha256;
        final boolean cached;

        private Asset(
            String id,
            String mime,
            long length,
            String sha256,
            boolean cached
        ) {
            this.id = id;
            this.mime = mime;
            this.length = length;
            this.sha256 = sha256;
            this.cached = cached;
        }

        static String referencedId(String icon) {
            String value = icon == null ? "" : icon.trim();
            return value.startsWith(REFERENCE_PREFIX)
                ? value.substring(REFERENCE_PREFIX.length())
                : null;
        }

        static Asset from(JSONObject value) throws IOException {
            String id = limited(value.optString("id", ""), 80);
            String sha256 = value.optString("sha256", "").trim();
            long length = value.optLong("length", 0L);
            if (id.isEmpty()
                || sha256.length() != 64
                || length <= 0
                || length > MediaPanelStore.MAXIMUM_ASSET_SIZE) {
                throw new IOException("Invalid Virtual Deck asset");
            }
            String mime = limited(
                value.optString("mime", "image/png"),
                80
            ).toLowerCase(Locale.ROOT);
            if (!mime.equals("image/png")
                && !mime.equals("image/jpeg")
                && !mime.equals("image/gif")
                && !mime.equals("image/webp")
                && !mime.equals("image/svg+xml")) {
                throw new IOException("Unsupported Virtual Deck image");
            }
            return new Asset(
                id,
                mime,
                length,
                sha256,
                value.optBoolean("cached", false)
            );
        }
    }

    static VirtualDeckLayout from(JSONObject value) throws IOException {
        int version = value == null ? 0 : value.optInt("version", 0);
        if (value == null || version < 1 || version > PROTOCOL_VERSION) {
            throw new IOException("Unsupported Virtual Deck layout version");
        }
        int columns = value.optInt("columns", 0);
        int rows = value.optInt("rows", 0);
        if (columns < 1
            || columns > MAXIMUM_COLUMNS
            || rows < 1
            || rows > MAXIMUM_ROWS) {
            throw new IOException("Invalid Virtual Deck grid");
        }
        String orientation = value.optString(
            "orientation",
            "landscape"
        ).toLowerCase(Locale.ROOT);
        if (!orientation.equals("landscape")
            && !orientation.equals("portrait")) {
            orientation = "landscape";
        }

        Set<String> pageIds = new HashSet<>();
        Set<String> buttonIds = new HashSet<>();
        List<Profile> profiles = new ArrayList<>();
        JSONArray sourceProfiles = value.optJSONArray("profiles");
        if (sourceProfiles != null && sourceProfiles.length() > 0) {
            if (sourceProfiles.length() > 32) {
                throw new IOException("Too many Virtual Deck profiles");
            }
            Set<String> profileIds = new HashSet<>();
            for (int index = 0; index < sourceProfiles.length(); index++) {
                JSONObject source = sourceProfiles.optJSONObject(index);
                if (source == null) {
                    throw new IOException("Invalid Virtual Deck profile");
                }
                String id = limited(source.optString("id", ""), 80);
                if (id.isEmpty()
                    || !profileIds.add(id.toLowerCase(Locale.ROOT))) {
                    throw new IOException("Invalid Virtual Deck profile id");
                }
                profiles.add(new Profile(
                    id,
                    limited(source.optString("name", "Profile"), 80),
                    limited(source.optString("application", ""), 2048),
                    parsePages(
                        source.optJSONArray("pages"),
                        columns,
                        rows,
                        pageIds,
                        buttonIds
                    )
                ));
            }
        } else {
            profiles.add(new Profile(
                "default",
                "Default",
                "",
                parsePages(
                    value.optJSONArray("pages"),
                    columns,
                    rows,
                    pageIds,
                    buttonIds
                )
            ));
        }

        JSONArray sourceAssets = value.optJSONArray("assets");
        List<Asset> assets = new ArrayList<>();
        if (sourceAssets != null) {
            if (sourceAssets.length() > MAXIMUM_ASSETS) {
                throw new IOException("Too many Virtual Deck assets");
            }
            Set<String> assetIds = new HashSet<>();
            for (int i = 0; i < sourceAssets.length(); i++) {
                JSONObject assetValue = sourceAssets.optJSONObject(i);
                if (assetValue == null) {
                    throw new IOException("Invalid Virtual Deck asset");
                }
                Asset asset = Asset.from(assetValue);
                if (!assetIds.add(asset.id.toLowerCase(Locale.ROOT))) {
                    throw new IOException("Duplicate Virtual Deck asset");
                }
                assets.add(asset);
            }
        }

        String defaultProfileId = limited(
            value.optString("defaultProfileId", profiles.get(0).id),
            80
        );
        VirtualDeckLayout parsed = new VirtualDeckLayout(
            limited(value.optString("name", "Virtual Deck"), 80),
            columns,
            rows,
            orientation,
            clamp(
                (float) value.optDouble("keyScale", 1.0),
                VirtualDeckStyle.MINIMUM_KEY_SCALE,
                1f
            ),
            clamp((float) value.optDouble("panelOpacity", 0.92), 0.3f, 1f),
            parseColor(value.optString("frameColor", "#16181A"), 0xFF16181A),
            value.optBoolean("hideEmptyKeys", false),
            defaultProfileId,
            profiles,
            assets
        );
        parsed.english = !value.optString("displayLanguage", "en-US").equalsIgnoreCase("zh-TW");
        parsed.reportVisibility = value.optBoolean("reportVisibility", false);
        return parsed;
    }

    private static float clamp(float value, float minimum, float maximum) {
        return Float.isFinite(value)
            ? Math.max(minimum, Math.min(maximum, value))
            : maximum;
    }

    private static int parseColor(String value, int fallback) {
        try {
            String color = value == null ? "" : value.trim();
            if (color.matches("#[0-9a-fA-F]{6}")) {
                return 0xFF000000 | Integer.parseInt(color.substring(1), 16);
            }
        } catch (NumberFormatException ignored) {
        }
        return fallback;
    }

    private static List<Page> parsePages(
        JSONArray sourcePages,
        int columns,
        int rows,
        Set<String> pageIds,
        Set<String> buttonIds
    ) throws IOException {
        if (sourcePages == null
            || sourcePages.length() < 1
            || sourcePages.length() > 32) {
            throw new IOException("Invalid Virtual Deck pages");
        }
        List<Page> pages = new ArrayList<>(sourcePages.length());
        for (int pageIndex = 0; pageIndex < sourcePages.length(); pageIndex++) {
            JSONObject pageValue = sourcePages.optJSONObject(pageIndex);
            if (pageValue == null) {
                throw new IOException("Invalid Virtual Deck page");
            }
            String pageId = limited(pageValue.optString("id", ""), 80);
            if (pageId.isEmpty()
                || !pageIds.add(pageId.toLowerCase(Locale.ROOT))) {
                throw new IOException("Invalid Virtual Deck page id");
            }
            JSONArray sourceButtons = pageValue.optJSONArray("buttons");
            if (sourceButtons == null
                || sourceButtons.length() > columns * rows) {
                throw new IOException("Invalid Virtual Deck page contents");
            }
            List<Button> buttons = new ArrayList<>(sourceButtons.length());
            for (int index = 0; index < sourceButtons.length(); index++) {
                JSONObject source = sourceButtons.optJSONObject(index);
                if (source == null) {
                    throw new IOException("Invalid Virtual Deck button");
                }
                Button button = new Button(
                    limited(source.optString("id", ""), 80),
                    source.optInt("column", -1),
                    source.optInt("row", -1),
                    source.optInt("columnSpan", 1),
                    source.optInt("rowSpan", 1),
                    limited(source.optString("title", ""), 80),
                    source.optBoolean("showTitle", false),
                    limited(source.optString("icon", "hotkey"), 160),
                    limited(source.optString("activeIcon", ""), 160),
                    parseColor(source.optString("color", "#F0F3F5")),
                    parseOptionalColor(source.optString("activeColor", "")),
                    limited(source.optString("action", "hotkey"), 40),
                    limited(source.optString("value", ""), 2048),
                    source.optBoolean("toggle", false),
                    source.optBoolean("pinned", false),
                    source.optString("control", "key"),
                    source.optString("colorMode", ""),
                    source.optDouble("minimum", 2700),
                    source.optDouble("maximum", 6500),
                    source.optBoolean("hasDouble", false),
                    source.optBoolean("hasLong", false),
                    source.optBoolean("litWhenActive", false)
                );
                if (button.id.isEmpty()
                    || !buttonIds.add(button.id.toLowerCase(Locale.ROOT))
                    || button.column < 0
                    || button.row < 0
                    || button.columnSpan < 1
                    || button.rowSpan < 1
                    || button.column + button.columnSpan > columns
                    || button.row + button.rowSpan > rows) {
                    throw new IOException("Virtual Deck button is outside the grid");
                }
                button.trackFontSize = Math.max(10, Math.min(36, source.optInt("trackFontSize", 18)));
                button.trackCoverSize = Math.max(24, Math.min(80, source.optInt("trackCoverSize", 40)));
                button.trackShowArtist = source.optBoolean("trackShowArtist", true);
                buttons.add(button);
            }
            pages.add(new Page(
                pageId,
                limited(
                    pageValue.optString("name", "Page " + (pageIndex + 1)),
                    80
                ),
                buttons
            ));
        }
        return pages;
    }

    private static String limited(String value, int length) {
        String normalized = value == null ? "" : value.trim();
        return normalized.length() <= length
            ? normalized
            : normalized.substring(0, length);
    }

    private static int parseColor(String value) {
        Integer parsed = parseOptionalColor(value);
        return parsed == null ? 0xFFF0F3F5 : parsed;
    }

    private static Integer parseOptionalColor(String value) {
        try {
            String normalized = value == null ? "" : value.trim();
            if (normalized.matches("#[0-9a-fA-F]{6}")) {
                return 0xFF000000 | Integer.parseInt(
                    normalized.substring(1),
                    16
                );
            }
        } catch (NumberFormatException ignored) {
        }
        return null;
    }

    static final class Profile {
        final String id;
        final String name;
        final String application;
        final List<Page> pages;

        Profile(String id, String name, String application, List<Page> pages) {
            this.id = id;
            this.name = name;
            this.application = application;
            this.pages = pages;
        }
    }

    static final class Page {
        final String id;
        final String name;
        final List<Button> buttons;

        Page(String id, String name, List<Button> buttons) {
            this.id = id;
            this.name = name;
            this.buttons = buttons;
        }
    }

    static final class Button {
        final String id;
        final int column;
        final int row;
        final int columnSpan;
        final int rowSpan;
        final String title;
        final boolean showTitle;
        final String icon;
        final String activeIcon;
        final int color;
        final Integer activeColor;
        final String action;
        final String value;
        final boolean toggle;
        final boolean pinned;
        final String control;
        final String colorMode;
        final double minimum, maximum;
        final boolean hasDouble;
        final boolean hasLong;
        /** Lights when it is the one playing, and has no off state to draw. */
        final boolean litWhenActive;
        int trackFontSize = 18;
        int trackCoverSize = 40;
        boolean trackShowArtist = true;

        boolean hasVisibleTitle() {
            String label = title.trim();
            if (!(showTitle || colorMode.equals("mode")) || label.isEmpty()) return false;
            boolean playlist = action.equalsIgnoreCase("spotify") && value.equalsIgnoreCase("play");
            return !playlist || !(label.equalsIgnoreCase("Spotify playlist") || label.equals("Spotify 播放清單"));
        }

        Button(
            String id,
            int column,
            int row,
            int columnSpan,
            int rowSpan,
            String title,
            boolean showTitle,
            String icon,
            String activeIcon,
            int color,
            Integer activeColor,
            String action,
            String value,
            boolean toggle,
            boolean pinned,
            String control,
            String colorMode,
            double minimum,
            double maximum,
            boolean hasDouble,
            boolean hasLong,
            boolean litWhenActive
        ) {
            this.id = id;
            this.column = column;
            this.row = row;
            this.columnSpan = columnSpan;
            this.rowSpan = rowSpan;
            this.title = title;
            this.showTitle = showTitle;
            this.icon = icon;
            this.activeIcon = activeIcon;
            this.color = color;
            this.activeColor = activeColor;
            this.action = action;
            this.value = value;
            this.toggle = toggle;
            this.pinned = pinned;
            this.control = control == null || control.isEmpty()
                ? "key"
                : control;
            this.colorMode = colorMode;
            this.minimum = Double.isFinite(minimum) ? minimum : 2700;
            this.maximum = Double.isFinite(maximum) && maximum > this.minimum ? maximum : this.minimum + 3800;
            this.hasDouble = hasDouble;
            this.hasLong = hasLong;
            this.litWhenActive = litWhenActive;
        }

        boolean showsStateFace(boolean active, boolean known, String quality) {
            return toggle && (known || litWhenActive && "stale".equals(quality))
                && (active || !litWhenActive);
        }
    }
}
