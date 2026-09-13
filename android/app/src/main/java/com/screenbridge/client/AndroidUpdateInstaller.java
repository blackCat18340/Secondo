package com.screenbridge.client;

import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInfo;
import android.content.pm.PackageInstaller;
import android.content.pm.PackageManager;
import android.content.pm.Signature;
import android.os.Build;

import java.io.File;
import java.io.FileOutputStream;
import java.io.OutputStream;

final class AndroidUpdateInstaller {
    /**
     * Machine-readable marker for "this device already has this build or
     * newer", so the sender can tell it apart from a real rejection.
     */
    static final String ALREADY_CURRENT = "screenbridge:up-to-date";

    /**
     * The offered APK is the same version or older. Kept separate from a
     * real rejection so the sender can carry on rather than treating a
     * device that is already current as a failure.
     */
    static final class AlreadyCurrentException
        extends IllegalArgumentException {
        AlreadyCurrentException(String message) {
            super(message);
        }
    }

    static final String ACTION_INSTALL_STATUS =
        "com.screenbridge.client.UPDATE_INSTALL_STATUS";

    private AndroidUpdateInstaller() {
    }

    static UpdateMetadata install(
        Context context,
        byte[] packageData,
        int packageLength
    ) throws Exception {
        if (packageLength <= 0 || packageLength > packageData.length) {
            throw new IllegalArgumentException(
                "The received Android package is empty or incomplete."
            );
        }

        PackageManager packageManager = context.getPackageManager();
        if (!packageManager.canRequestPackageInstalls()) {
            throw new InstallPermissionRequiredException();
        }

        File packageFile = File.createTempFile(
            "screenbridge-update-",
            ".apk",
            context.getCacheDir()
        );
        try {
            try (FileOutputStream output =
                     new FileOutputStream(packageFile)) {
                output.write(packageData, 0, packageLength);
            }

            PackageInfo updateInfo = readArchiveInfo(
                packageManager,
                packageFile
            );
            validatePackage(
                context,
                packageManager,
                updateInfo
            );
            long versionCode = updateInfo.getLongVersionCode();
            String versionName = updateInfo.versionName == null
                ? Long.toString(versionCode)
                : updateInfo.versionName;

            PackageInstaller installer =
                packageManager.getPackageInstaller();
            PackageInstaller.SessionParams parameters =
                new PackageInstaller.SessionParams(
                    PackageInstaller.SessionParams.MODE_FULL_INSTALL
                );
            parameters.setAppPackageName(context.getPackageName());
            parameters.setSize(packageLength);
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                parameters.setRequireUserAction(
                    PackageInstaller.SessionParams.USER_ACTION_REQUIRED
                );
            }

            int sessionId = installer.createSession(parameters);
            boolean committed = false;
            try (PackageInstaller.Session session =
                     installer.openSession(sessionId)) {
                try (OutputStream output = session.openWrite(
                        "ScreenBridge.apk",
                        0,
                        packageLength)) {
                    output.write(packageData, 0, packageLength);
                    session.fsync(output);
                }

                Intent statusIntent = new Intent(
                    context,
                    UpdateInstallReceiver.class
                );
                statusIntent.setAction(ACTION_INSTALL_STATUS);
                int pendingIntentFlags =
                    PendingIntent.FLAG_UPDATE_CURRENT;
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                    pendingIntentFlags |= PendingIntent.FLAG_MUTABLE;
                }
                PendingIntent status = PendingIntent.getBroadcast(
                    context,
                    sessionId,
                    statusIntent,
                    pendingIntentFlags
                );
                session.commit(status.getIntentSender());
                committed = true;
            } finally {
                if (!committed) {
                    installer.abandonSession(sessionId);
                }
            }
            return new UpdateMetadata(versionCode, versionName);
        } finally {
            if (!packageFile.delete()) {
                packageFile.deleteOnExit();
            }
        }
    }

    @SuppressWarnings("deprecation")
    private static PackageInfo readArchiveInfo(
        PackageManager packageManager,
        File packageFile
    ) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            return packageManager.getPackageArchiveInfo(
                packageFile.getAbsolutePath(),
                PackageManager.PackageInfoFlags.of(
                    PackageManager.GET_SIGNING_CERTIFICATES
                )
            );
        }
        return packageManager.getPackageArchiveInfo(
            packageFile.getAbsolutePath(),
            PackageManager.GET_SIGNING_CERTIFICATES
        );
    }

    @SuppressWarnings("deprecation")
    private static PackageInfo readInstalledInfo(
        PackageManager packageManager,
        String packageName
    ) throws PackageManager.NameNotFoundException {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            return packageManager.getPackageInfo(
                packageName,
                PackageManager.PackageInfoFlags.of(
                    PackageManager.GET_SIGNING_CERTIFICATES
                )
            );
        }
        return packageManager.getPackageInfo(
            packageName,
            PackageManager.GET_SIGNING_CERTIFICATES
        );
    }

    private static void validatePackage(
        Context context,
        PackageManager packageManager,
        PackageInfo updateInfo
    ) throws Exception {
        if (updateInfo == null
            || !context.getPackageName().equals(updateInfo.packageName)) {
            throw new SecurityException(
                "The received APK is not a ScreenBridge update."
            );
        }
        PackageInfo currentInfo = readInstalledInfo(
            packageManager,
            context.getPackageName()
        );
        if (updateInfo.getLongVersionCode()
            <= currentInfo.getLongVersionCode()) {
            // Not a failure: the sender was working from a stale idea of
            // what this device has. Say so in a way the sender can act on.
            throw new AlreadyCurrentException(
                "The received APK is not newer than the installed app."
            );
        }
        Signature[] currentSigners =
            currentInfo.signingInfo == null
                ? new Signature[0]
                : currentInfo.signingInfo.getApkContentsSigners();
        Signature[] updateSigners =
            updateInfo.signingInfo == null
                ? new Signature[0]
                : updateInfo.signingInfo.getApkContentsSigners();
        if (!hasMatchingSigner(currentSigners, updateSigners)) {
            throw new SecurityException(
                "The update signature does not match the installed app."
            );
        }
    }

    private static boolean hasMatchingSigner(
        Signature[] currentSigners,
        Signature[] updateSigners
    ) {
        if (currentSigners.length == 0 || updateSigners.length == 0) {
            return false;
        }
        for (Signature current : currentSigners) {
            for (Signature update : updateSigners) {
                if (current.equals(update)) {
                    return true;
                }
            }
        }
        return false;
    }

    static final class InstallPermissionRequiredException
        extends Exception {
        InstallPermissionRequiredException() {
            super(
                "Allow ScreenBridge to install unknown apps on Android, "
                    + "then try the update again."
            );
        }
    }

    static final class UpdateMetadata {
        final long versionCode;
        final String versionName;

        UpdateMetadata(long versionCode, String versionName) {
            this.versionCode = versionCode;
            this.versionName = versionName;
        }
    }
}
