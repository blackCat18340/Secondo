package com.screenbridge.client;

import android.content.Context;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;

final class MediaPanelStore implements AutoCloseable {
    static final int PROTOCOL_VERSION = 5;
    static final int MAXIMUM_LAYERS = 12;
    static final int MAXIMUM_WIDGETS = 24;

    private static final long MAXIMUM_FILE_SIZE = 512L * 1024 * 1024;
    /** Shared with Virtual Deck key images, which use the same cache. */
    static final long MAXIMUM_ASSET_SIZE = MAXIMUM_FILE_SIZE;

    /**
     * Assets outside the active layout are kept so switching back to a
     * recent layout costs nothing, but only while the cache stays under
     * this size.
     */
    private static final long CACHE_BUDGET = 256L * 1024 * 1024;

    private final File root;
    private Transfer transfer;

    MediaPanelStore(Context context) throws IOException {
        root = new File(context.getFilesDir(), "media-panel");
        if (!root.isDirectory() && !root.mkdirs()) {
            throw new IOException("Unable to create the media panel cache");
        }
    }

    boolean isCached(Layer layer) {
        return isCachedAsset(layer.sha256, layer.length);
    }

    /**
     * The cache is keyed on content hash alone, so a Virtual Deck key image
     * and a media layer holding the same picture share one copy.
     */
    boolean isCachedAsset(String sha256, long length) {
        File file = assetFile(sha256, "");
        if (file.isFile() && file.length() == length) {
            return true;
        }
        File[] files = root.listFiles();
        if (files == null) {
            return false;
        }
        String prefix = "asset-" + sha256;
        for (File candidate : files) {
            if (candidate.getName().startsWith(prefix)
                && candidate.length() == length) {
                return true;
            }
        }
        return false;
    }

    File cachedAssetFile(String sha256, String mime, long length)
        throws IOException {
        File file = assetFile(sha256, extensionFor(mime));
        if (file.isFile() && file.length() == length) {
            return file;
        }
        File[] files = root.listFiles();
        if (files != null) {
            String prefix = "asset-" + sha256;
            for (File candidate : files) {
                if (candidate.getName().startsWith(prefix)
                    && candidate.length() == length) {
                    return candidate;
                }
            }
        }
        throw new IOException("The requested key image is not cached");
    }

    void beginAsset(String mime, long length, String sha256)
        throws IOException {
        begin(Layer.asset(mime, length, sha256));
    }

    private File assetFile(String sha256, String extension) {
        return new File(root, "asset-" + sha256 + extension);
    }

    /** Hashes already held, so the host can skip sending them again. */
    List<String> cachedHashes() {
        List<String> hashes = new ArrayList<>();
        File[] files = root.listFiles();
        if (files == null) {
            return hashes;
        }
        for (File file : files) {
            String name = file.getName();
            if (!name.startsWith("asset-") || name.length() < 70) {
                continue;
            }
            hashes.add(name.substring(6, 70));
        }
        return hashes;
    }

    File cachedFile(Layer layer) throws IOException {
        File file = fileFor(layer);
        if (!file.isFile() || file.length() != layer.length) {
            throw new IOException("The requested media panel file is not cached");
        }
        return file;
    }

    void begin(Layer layer) throws IOException {
        abort();
        File temporary = new File(root, "incoming.part");
        transfer = new Transfer(
            layer,
            temporary,
            new FileOutputStream(temporary, false),
            createDigest()
        );
    }

    void append(byte[] data, int length) throws IOException {
        Transfer active = requireTransfer();
        if (length <= 0 || active.written + length > active.layer.length) {
            throw new IOException("Invalid media panel data length");
        }
        active.output.write(data, 0, length);
        active.digest.update(data, 0, length);
        active.written += length;
    }

    File commit() throws IOException {
        Transfer active = requireTransfer();
        transfer = null;
        try {
            active.output.getFD().sync();
            active.output.close();
            if (active.written != active.layer.length) {
                throw new IOException("The media panel transfer is incomplete");
            }
            String hash = toHex(active.digest.digest());
            if (!hash.equals(active.layer.sha256)) {
                throw new IOException("The media panel file failed verification");
            }
            File destination = fileFor(active.layer);
            if (destination.exists() && !destination.delete()) {
                throw new IOException("Unable to replace the cached media file");
            }
            if (!active.temporary.renameTo(destination)) {
                throw new IOException("Unable to activate the cached media file");
            }
            return destination;
        } catch (IOException error) {
            active.temporary.delete();
            throw error;
        } finally {
            try {
                active.output.close();
            } catch (IOException ignored) {
            }
        }
    }

    /**
     * Drops assets the active layout does not use, oldest first, until the
     * cache fits its budget again.
     */
    void prune(Layout layout) {
        File[] files = root.listFiles();
        if (files == null) {
            return;
        }
        Set<String> keep = new HashSet<>();
        for (Layer layer : layout.layers) {
            keep.add(fileFor(layer).getName());
        }
        long total = 0;
        for (File file : files) {
            total += file.length();
        }
        if (total <= CACHE_BUDGET) {
            return;
        }
        Arrays.sort(files, (left, right) ->
            Long.compare(left.lastModified(), right.lastModified()));
        for (File file : files) {
            if (total <= CACHE_BUDGET) {
                return;
            }
            if (keep.contains(file.getName())) {
                continue;
            }
            long size = file.length();
            if (file.delete()) {
                total -= size;
            }
        }
    }

    void abort() {
        Transfer active = transfer;
        transfer = null;
        if (active == null) {
            return;
        }
        try {
            active.output.close();
        } catch (IOException ignored) {
        }
        active.temporary.delete();
    }

    @Override
    public void close() {
        abort();
    }

    private Transfer requireTransfer() throws IOException {
        if (transfer == null) {
            throw new IOException("No media panel transfer is active");
        }
        return transfer;
    }

    private File fileFor(Layer layer) {
        return new File(
            root,
            "asset-" + layer.sha256 + extensionFor(layer.mime)
        );
    }

    private static MessageDigest createDigest() throws IOException {
        try {
            return MessageDigest.getInstance("SHA-256");
        } catch (NoSuchAlgorithmException error) {
            throw new IOException("SHA-256 is not available", error);
        }
    }

    private static String toHex(byte[] value) {
        StringBuilder result = new StringBuilder(value.length * 2);
        for (byte item : value) {
            result.append(String.format(Locale.ROOT, "%02x", item & 0xff));
        }
        return result.toString();
    }

    private static String extensionFor(String mime) {
        switch (mime) {
            case "image/jpeg":
                return ".jpg";
            case "image/png":
                return ".png";
            case "image/gif":
                return ".gif";
            case "image/webp":
                return ".webp";
            case "video/mp4":
                return ".mp4";
            case "video/webm":
                return ".webm";
            default:
                throw new IllegalArgumentException("Unsupported media type");
        }
    }

    /**
     * One asset on the panel. Geometry is relative to the canvas and the
     * width is a share of the canvas width only, so the height comes from
     * the decoded asset's own proportions and turning the panel never
     * stretches anything.
     */
    static final class Layer {
        final String mime;
        final long length;
        final String sha256;
        final float centerX;
        final float centerY;
        final float width;
        final boolean cover;
        final String fit;
        final float opacity;
        final float rotation;

        private Layer(
            String mime,
            long length,
            String sha256,
            float centerX,
            float centerY,
            float width,
            boolean cover,
            String fit,
            float opacity,
            float rotation
        ) {
            this.mime = mime;
            this.length = length;
            this.sha256 = sha256;
            this.centerX = centerX;
            this.centerY = centerY;
            this.width = width;
            this.cover = cover;
            this.fit = fit;
            this.opacity = opacity;
            this.rotation = rotation;
        }

        boolean sameAsset(Layer other) {
            return other != null
                && sha256.equals(other.sha256)
                && length == other.length
                && mime.equals(other.mime);
        }

        /**
         * A bare asset for the shared cache: Virtual Deck key images need the
         * transfer machinery but none of a layer's placement.
         */
        static Layer asset(String mime, long length, String sha256) {
            return new Layer(
                mime, length, sha256,
                0.5f, 0.5f, 1f, false, "fit", 1f, 0f
            );
        }

        static Layer from(JSONObject value) throws IOException {
            if (value == null) {
                throw new IOException("Missing media panel layer");
            }
            String mime = value.optString("mime", "").trim();
            long length = value.optLong("length", -1);
            String sha256 = value.optString("sha256", "")
                .trim()
                .toLowerCase(Locale.ROOT);
            if (length <= 0 || length > MAXIMUM_FILE_SIZE) {
                throw new IOException("Invalid media panel file length");
            }
            if (!sha256.matches("[0-9a-f]{64}")) {
                throw new IOException("Invalid media panel file hash");
            }
            try {
                extensionFor(mime);
            } catch (IllegalArgumentException error) {
                throw new IOException(
                    "Unsupported media panel file type",
                    error
                );
            }
            return new Layer(
                mime,
                length,
                sha256,
                finite(value.optDouble("centerX", 0.5), 0.5f),
                finite(value.optDouble("centerY", 0.5), 0.5f),
                clampWidth(value.optDouble("width", 0.5)),
                value.optBoolean("cover", false),
                normalizeFit(value.optString("fit", "fit")),
                clampOpacity(value.optDouble("opacity", 1.0)),
                normalizeRotation(value.optDouble("rotation", 0.0))
            );
        }

        private static float finite(double value, float fallback) {
            if (Double.isNaN(value) || Double.isInfinite(value)) {
                return fallback;
            }
            // Centres may sit outside so a layer can bleed off an edge.
            return (float) Math.max(-1.0, Math.min(2.0, value));
        }

        private static float clampWidth(double value) {
            if (Double.isNaN(value) || Double.isInfinite(value)) {
                return 0.5f;
            }
            return (float) Math.max(0.02, Math.min(4.0, value));
        }

        private static String normalizeFit(String value) {
            String fit = value == null
                ? "fit"
                : value.trim().toLowerCase(Locale.ROOT);
            if (fit.equals("crop") || fit.equals("fill")) {
                return fit;
            }
            return "fit";
        }

        private static float clampOpacity(double value) {
            if (Double.isNaN(value) || Double.isInfinite(value)) {
                return 1f;
            }
            return (float) Math.max(0.0, Math.min(1.0, value));
        }

        private static float normalizeRotation(double value) {
            if (Double.isNaN(value) || Double.isInfinite(value)) {
                return 0f;
            }
            double wrapped = value % 360.0;
            return (float) (wrapped < 0 ? wrapped + 360.0 : wrapped);
        }
    }

    /** A whole composition: the canvas orientation and its layers. */
    static final class Layout {
        final String name;
        final String orientation;
        final int backgroundColor;
        final List<Layer> layers;
        final List<MediaWidget> widgets;

        private Layout(
            String name, String orientation, List<Layer> layers,
            List<MediaWidget> widgets, int backgroundColor
        ) {
            this.name = name;
            this.orientation = orientation;
            this.backgroundColor = backgroundColor;
            this.layers = layers;
            this.widgets = widgets;
        }

        boolean sameAssets(Layout other) {
            if (other == null || other.layers.size() != layers.size()
                || other.widgets.size() != widgets.size()) {
                return false;
            }
            for (int index = 0; index < layers.size(); index++) {
                if (!layers.get(index).sameAsset(other.layers.get(index))) {
                    return false;
                }
            }
            for (int index = 0; index < widgets.size(); index++) {
                if (!widgets.get(index).sameSource(other.widgets.get(index))) {
                    return false;
                }
            }
            return true;
        }

        static Layout from(JSONObject value) throws IOException {
            if (value == null) {
                throw new IOException("Missing media panel configuration");
            }
            String name = value.optString("name", "Media Panel").trim();
            String orientation = value.optString("orientation", "portrait")
                .trim()
                .toLowerCase(Locale.ROOT);
            if (name.isEmpty() || name.length() > 80) {
                throw new IOException("Invalid media panel name");
            }
            if (!orientation.equals("portrait")
                && !orientation.equals("landscape")
                && !orientation.equals("reverse-portrait")
                && !orientation.equals("reverse-landscape")) {
                throw new IOException("Invalid media panel orientation");
            }
            JSONArray array = value.optJSONArray("layers");
            array = array == null ? new JSONArray() : array;
            if (array.length() > MAXIMUM_LAYERS) {
                throw new IOException("Too many media panel layers");
            }
            List<Layer> layers = new ArrayList<>(array.length());
            for (int index = 0; index < array.length(); index++) {
                layers.add(Layer.from(array.optJSONObject(index)));
            }
            JSONArray widgetArray = value.optJSONArray("widgets");
            widgetArray = widgetArray == null ? new JSONArray() : widgetArray;
            if (widgetArray.length() > MAXIMUM_WIDGETS) {
                throw new IOException("Too many media panel widgets");
            }
            List<MediaWidget> widgets = new ArrayList<>(widgetArray.length());
            Set<String> ids = new HashSet<>();
            for (int index = 0; index < widgetArray.length(); index++) {
                MediaWidget widget = MediaWidget.from(widgetArray.optJSONObject(index));
                if (!ids.add(widget.id)) {
                    throw new IOException("Duplicate media panel widget identity");
                }
                widgets.add(widget);
            }
            if (layers.isEmpty() && widgets.isEmpty()) {
                throw new IOException("The media panel has no layers or widgets");
            }
            String background = value.optString("backgroundColor", "#000000");
            if (!background.matches("#[0-9a-fA-F]{6}")) throw new IOException("Invalid media panel background color");
            return new Layout(name, orientation, layers, widgets, 0xff000000 | Integer.parseInt(background.substring(1), 16));
        }
    }

    private static final class Transfer {
        final Layer layer;
        final File temporary;
        final FileOutputStream output;
        final MessageDigest digest;
        long written;

        Transfer(
            Layer layer,
            File temporary,
            FileOutputStream output,
            MessageDigest digest
        ) {
            this.layer = layer;
            this.temporary = temporary;
            this.output = output;
            this.digest = digest;
        }
    }
}
