package com.screenbridge.client;

import android.media.MediaCodecInfo;
import android.media.MediaCodecList;
import android.os.Build;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.util.Locale;

public final class CapabilityProbe {
    private static final String AVC_MIME = "video/avc";
    private static final String HEVC_MIME = "video/hevc";
    private static final int[][] TARGETS = {
        {2560, 1600, 120}
    };

    private CapabilityProbe() {}

    public static JSONObject collect() {
        JSONObject root = new JSONObject();
        try {
            root.put("manufacturer", Build.MANUFACTURER);
            root.put("model", Build.MODEL);
            root.put("android", Build.VERSION.RELEASE);
            root.put("touchpadProtocol", 4);
            root.put("mediaProtocol", MediaPanelStore.PROTOCOL_VERSION);
            root.put(
                "virtualDeckProtocol",
                VirtualDeckLayout.PROTOCOL_VERSION
            );
            root.put("decoders", collectDecoders());
            root.put("virtualDeckColorPicker", true);
            root.put("virtualDeckTrackList", true);
            root.put("virtualDeckVisibility", true);
            root.put("virtualDeckStateVersion", 1);
        } catch (JSONException impossible) {
            throw new IllegalStateException(impossible);
        }
        return root;
    }

    private static JSONArray collectDecoders() throws JSONException {
        JSONArray decoders = new JSONArray();
        MediaCodecInfo[] infos = new MediaCodecList(MediaCodecList.ALL_CODECS).getCodecInfos();
        for (MediaCodecInfo info : infos) {
            if (info.isEncoder()) {
                continue;
            }
            for (String mime : info.getSupportedTypes()) {
                if (!mime.equalsIgnoreCase(AVC_MIME)
                    && !mime.equalsIgnoreCase(HEVC_MIME)) {
                    continue;
                }

                try {
                    MediaCodecInfo.CodecCapabilities caps = info.getCapabilitiesForType(mime);
                    MediaCodecInfo.VideoCapabilities video = caps.getVideoCapabilities();
                    if (video == null) {
                        continue;
                    }

                    JSONObject decoder = new JSONObject();
                    decoder.put("mime", mime.toLowerCase(Locale.ROOT));
                    decoder.put("hardwareAccelerated", info.isHardwareAccelerated());

                    JSONArray targets = new JSONArray();
                    for (int[] target : TARGETS) {
                        JSONObject result = new JSONObject();
                        result.put("width", target[0]);
                        result.put("height", target[1]);
                        result.put("fps", target[2]);
                        result.put(
                            "declaredSupported",
                            video.areSizeAndRateSupported(target[0], target[1], target[2])
                        );
                        targets.put(result);
                    }
                    decoder.put("targets", targets);
                    decoders.put(decoder);
                } catch (RuntimeException ignored) {
                    // A broken vendor codec entry must not prevent the receiver from launching.
                }
            }
        }
        return decoders;
    }
}
