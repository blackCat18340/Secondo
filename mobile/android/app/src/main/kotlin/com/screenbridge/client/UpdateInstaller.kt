package com.screenbridge.client

import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInfo
import android.content.pm.PackageInstaller
import android.content.pm.PackageManager
import android.content.pm.Signature
import android.net.Uri
import android.os.Build
import android.provider.Settings
import android.widget.Toast
import java.io.File

/**
 * Installing an update the desktop sent over the same link it streams on.
 *
 * Android can do this and iOS cannot, so it lives here rather than in Dart.
 * Dropping it from the Flutter receiver because the iPhone build has no
 * equivalent took a feature away from every Android user for nothing.
 */
object UpdateInstaller {
    /**
     * Machine-readable marker for "this device already has this build or
     * newer", so the sender can tell it apart from a real rejection.
     */
    const val ALREADY_CURRENT = "screenbridge:up-to-date"

    const val ACTION_INSTALL_STATUS = "com.screenbridge.client.UPDATE_INSTALL_STATUS"

    private class AlreadyCurrent : Exception()

    private class PermissionRequired : Exception(
        "Allow ScreenBridge to install unknown apps on Android, then try the update again."
    )

    /**
     * Returns the reason the host should be told, or an empty string once the
     * install is handed to Android and waiting on the user's confirmation.
     */
    fun install(context: Context, bytes: ByteArray): String {
        if (bytes.isEmpty()) return "The received Android package is empty or incomplete."
        val file = File.createTempFile("screenbridge-update-", ".apk", context.cacheDir)
        return try {
            file.writeBytes(bytes)
            install(context, file)
        } finally {
            if (!file.delete()) file.deleteOnExit()
        }
    }

    /**
     * The same install from a build already on disk, which is how one too
     * large for a single packet arrives: the receiver downloads it from the
     * computer and hands over the path, so it is never held twice in memory.
     */
    fun install(context: Context, file: File): String {
        return try {
            if (!file.isFile || file.length() <= 0L) {
                throw IllegalArgumentException(
                    "The received Android package is empty or incomplete."
                )
            }
            val manager = context.packageManager
            if (!manager.canRequestPackageInstalls()) throw PermissionRequired()
            validate(context, manager, archiveInfo(manager, file.absolutePath))
            commit(context, manager, file)
            ""
        } catch (current: AlreadyCurrent) {
            ALREADY_CURRENT
        } catch (permission: PermissionRequired) {
            requestPermission(context)
            permission.message ?: ""
        } catch (error: Exception) {
            error.message?.trim().takeUnless { it.isNullOrEmpty() }
                ?: "Android could not prepare the ScreenBridge update."
        }
    }

    private fun commit(context: Context, manager: PackageManager, file: File) {
        val installer = manager.packageInstaller
        val parameters = PackageInstaller.SessionParams(
            PackageInstaller.SessionParams.MODE_FULL_INSTALL
        ).apply {
            setAppPackageName(context.packageName)
            setSize(file.length())
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_REQUIRED)
            }
        }
        val sessionId = installer.createSession(parameters)
        var committed = false
        try {
            installer.openSession(sessionId).use { session ->
                session.openWrite("ScreenBridge.apk", 0, file.length()).use { output ->
                    file.inputStream().use { it.copyTo(output, 1 shl 16) }
                    session.fsync(output)
                }
                val status = Intent(context, UpdateStatusReceiver::class.java)
                    .setAction(ACTION_INSTALL_STATUS)
                var flags = PendingIntent.FLAG_UPDATE_CURRENT
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                    flags = flags or PendingIntent.FLAG_MUTABLE
                }
                session.commit(
                    PendingIntent.getBroadcast(context, sessionId, status, flags).intentSender
                )
                committed = true
            }
        } finally {
            if (!committed) installer.abandonSession(sessionId)
        }
    }

    /**
     * The same package, a strictly newer build, and the same signer. A build
     * that is not newer is not a failure: the sender was working from a stale
     * idea of what this device has.
     */
    private fun validate(context: Context, manager: PackageManager, update: PackageInfo?) {
        if (update == null || update.packageName != context.packageName) {
            throw SecurityException("The received APK is not a ScreenBridge update.")
        }
        val installed = installedInfo(manager, context.packageName)
        if (update.longVersionCode <= installed.longVersionCode) throw AlreadyCurrent()
        if (!sameSigner(signers(installed), signers(update))) {
            throw SecurityException("The update signature does not match the installed app.")
        }
    }

    private fun signers(info: PackageInfo): Array<Signature> =
        info.signingInfo?.apkContentsSigners ?: emptyArray()

    private fun sameSigner(installed: Array<Signature>, update: Array<Signature>): Boolean =
        installed.isNotEmpty() && update.isNotEmpty() &&
            installed.any { current -> update.any { current == it } }

    @Suppress("DEPRECATION")
    private fun archiveInfo(manager: PackageManager, path: String): PackageInfo? =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            manager.getPackageArchiveInfo(
                path,
                PackageManager.PackageInfoFlags.of(
                    PackageManager.GET_SIGNING_CERTIFICATES.toLong()
                )
            )
        } else {
            manager.getPackageArchiveInfo(path, PackageManager.GET_SIGNING_CERTIFICATES)
        }

    @Suppress("DEPRECATION")
    private fun installedInfo(manager: PackageManager, name: String): PackageInfo =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            manager.getPackageInfo(
                name,
                PackageManager.PackageInfoFlags.of(
                    PackageManager.GET_SIGNING_CERTIFICATES.toLong()
                )
            )
        } else {
            manager.getPackageInfo(name, PackageManager.GET_SIGNING_CERTIFICATES)
        }

    private fun requestPermission(context: Context) {
        context.startActivity(
            Intent(
                Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                Uri.parse("package:${context.packageName}")
            ).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        )
    }
}

/**
 * Android asks for the user's confirmation through an intent it hands back
 * here; without this the install waits forever on a prompt nobody sees.
 */
class UpdateStatusReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val status = intent.getIntExtra(
            PackageInstaller.EXTRA_STATUS,
            PackageInstaller.STATUS_FAILURE
        )
        if (status == PackageInstaller.STATUS_PENDING_USER_ACTION) {
            confirmation(intent)?.let {
                it.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                context.startActivity(it)
            }
            return
        }
        if (status != PackageInstaller.STATUS_SUCCESS) {
            Toast.makeText(
                context,
                intent.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE)
                    ?: "The ScreenBridge update could not be installed.",
                Toast.LENGTH_LONG
            ).show()
        }
    }

    @Suppress("DEPRECATION")
    private fun confirmation(source: Intent): Intent? =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            source.getParcelableExtra(Intent.EXTRA_INTENT, Intent::class.java)
        } else {
            source.getParcelableExtra(Intent.EXTRA_INTENT)
        }
}
