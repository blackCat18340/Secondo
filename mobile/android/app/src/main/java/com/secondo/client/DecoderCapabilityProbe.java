package com.secondo.client;

import android.media.MediaCodecInfo;
import android.media.MediaCodecList;

import java.util.Locale;

final class DecoderCapabilityProbe {
    private DecoderCapabilityProbe() {}

    static String selectHardwareDecoder(String mime, int width, int height, int fps) {
        String selected = null;
        int selectedScore = Integer.MIN_VALUE;

        MediaCodecInfo[] infos =
            new MediaCodecList(MediaCodecList.ALL_CODECS).getCodecInfos();
        for (MediaCodecInfo info : infos) {
            if (info.isEncoder() || !info.isHardwareAccelerated()) {
                continue;
            }
            for (String supportedType : info.getSupportedTypes()) {
                if (!supportedType.equalsIgnoreCase(mime)) {
                    continue;
                }
                try {
                    MediaCodecInfo.CodecCapabilities caps =
                        info.getCapabilitiesForType(supportedType);
                    MediaCodecInfo.VideoCapabilities video =
                        caps.getVideoCapabilities();
                    if (video == null) {
                        continue;
                    }
                    String name = info.getName().toLowerCase(Locale.ROOT);
                    if (name.contains(".secure")) {
                        continue;
                    }
                    int score = 0;
                    if (video.areSizeAndRateSupported(width, height, fps)) {
                        score += 1000;
                    } else if (video.isSizeSupported(width, height)) {
                        score += 250;
                    }
                    if (caps.isFeatureSupported(
                            MediaCodecInfo.CodecCapabilities.FEATURE_LowLatency)) {
                        score += 100;
                    }
                    if (name.contains("lowlatency")) {
                        score += 100;
                    }
                    if (name.startsWith("c2.")) {
                        score += 10;
                    }
                    if (score > selectedScore) {
                        selected = info.getName();
                        selectedScore = score;
                    }
                } catch (RuntimeException ignored) {
                }
            }
        }
        return selected;
    }
}
