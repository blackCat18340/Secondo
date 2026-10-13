package com.screenbridge.client;

import android.content.Context;
import android.content.pm.PackageInfo;
import android.hardware.display.DisplayManager;
import android.os.Build;
import android.util.DisplayMetrics;
import android.view.Display;

import org.json.JSONObject;

final class DeviceDiscoveryInfo {
    private DeviceDiscoveryInfo() {
    }

    static JSONObject create(Context context) {
        JSONObject info = new JSONObject();
        try {
            PairingManager pairingManager = new PairingManager(context);
            info.put("deviceId", pairingManager.getDeviceId());
            info.put("deviceName", pairingManager.getDeviceName());
            info.put("model", Build.MODEL);
            PackageInfo packageInfo = context
                .getPackageManager()
                .getPackageInfo(context.getPackageName(), 0);
            info.put(
                "versionCode",
                packageInfo.getLongVersionCode()
            );
            info.put(
                "versionName",
                packageInfo.versionName == null
                    ? ""
                    : packageInfo.versionName
            );
            info.put("networkUpdateVersion", 1);
            info.put(
                "virtualDeckProtocol",
                VirtualDeckLayout.PROTOCOL_VERSION
            );

            DisplayManager displayManager =
                context.getSystemService(DisplayManager.class);
            Display display = displayManager == null
                ? null
                : displayManager.getDisplay(Display.DEFAULT_DISPLAY);
            if (display == null) {
                return info;
            }

            Display.Mode mode = display.getMode();
            info.put("nativeWidth", mode.getPhysicalWidth());
            info.put("nativeHeight", mode.getPhysicalHeight());

            float maximumRefreshRate = mode.getRefreshRate();
            for (Display.Mode supported : display.getSupportedModes()) {
                maximumRefreshRate = Math.max(
                    maximumRefreshRate,
                    supported.getRefreshRate()
                );
            }
            info.put(
                "maximumRefreshRate",
                Math.round(maximumRefreshRate)
            );

            DisplayMetrics metrics = context
                .createDisplayContext(display)
                .getResources()
                .getDisplayMetrics();
            if (metrics.xdpi > 0f && metrics.ydpi > 0f) {
                info.put(
                    "physicalWidthMm",
                    Math.round(
                        mode.getPhysicalWidth() * 25.4f / metrics.xdpi
                    )
                );
                info.put(
                    "physicalHeightMm",
                    Math.round(
                        mode.getPhysicalHeight() * 25.4f / metrics.ydpi
                    )
                );
            }
            return info;
        } catch (Exception error) {
            throw new IllegalStateException(error);
        }
    }
}
