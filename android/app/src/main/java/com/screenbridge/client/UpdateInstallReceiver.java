package com.screenbridge.client;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInstaller;
import android.os.Build;
import android.widget.Toast;

public final class UpdateInstallReceiver extends BroadcastReceiver {
    @Override
    public void onReceive(Context context, Intent intent) {
        int status = intent.getIntExtra(
            PackageInstaller.EXTRA_STATUS,
            PackageInstaller.STATUS_FAILURE
        );
        if (status == PackageInstaller.STATUS_PENDING_USER_ACTION) {
            Intent confirmation = confirmationIntent(intent);
            if (confirmation != null) {
                confirmation.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
                context.startActivity(confirmation);
            }
            return;
        }
        if (status == PackageInstaller.STATUS_SUCCESS) {
            Toast.makeText(
                context,
                "ScreenBridge updated",
                Toast.LENGTH_LONG
            ).show();
            return;
        }

        String detail = intent.getStringExtra(
            PackageInstaller.EXTRA_STATUS_MESSAGE
        );
        Toast.makeText(
            context,
            detail == null || detail.trim().isEmpty()
                ? "ScreenBridge update failed"
                : "ScreenBridge update failed: " + detail,
            Toast.LENGTH_LONG
        ).show();
    }

    @SuppressWarnings("deprecation")
    private static Intent confirmationIntent(Intent source) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            return source.getParcelableExtra(
                Intent.EXTRA_INTENT,
                Intent.class
            );
        }
        return source.getParcelableExtra(Intent.EXTRA_INTENT);
    }
}
