package com.screenbridge.client;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.net.wifi.WifiManager;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;

import java.io.IOException;
import java.net.Socket;

public final class NetworkReceiverService extends Service {
    private static final String CHANNEL_ID =
        "screenbridge_receiver";
    private static final int NOTIFICATION_ID = 1;
    private static final long SERVER_RETRY_DELAY_MS = 1_000L;
    private static final long PENDING_CONNECTION_TIMEOUT_MS = 15_000L;
    private static final Object CONNECTION_GATE = new Object();

    private static NetworkBridgeServer.Listener activityListener;
    private static Object activityOwner;
    private static boolean activityVisible;
    private static boolean sessionActive;
    private static Socket pendingSocket;
    private static volatile NetworkReceiverService instance;

    private final Handler handler = new Handler(Looper.getMainLooper());
    private NetworkBridgeServer networkBridgeServer;
    private WifiManager.MulticastLock multicastLock;
    private boolean destroyed;
    private boolean serverRetryScheduled;

    public static void start(Context context) {
        Intent intent = new Intent(
            context.getApplicationContext(),
            NetworkReceiverService.class
        );
        context.startForegroundService(intent);
    }

    static void attach(
        Object owner,
        NetworkBridgeServer.Listener listener
    ) {
        synchronized (CONNECTION_GATE) {
            activityOwner = owner;
            activityListener = listener;
        }
    }

    static void setActivityVisible(Object owner, boolean visible) {
        NetworkBridgeServer.Listener listener = null;
        Socket socket = null;
        boolean active;
        synchronized (CONNECTION_GATE) {
            if (activityOwner != owner) {
                return;
            }
            activityVisible = visible;
            if (visible
                && activityListener != null
                && pendingSocket != null) {
                listener = activityListener;
                socket = pendingSocket;
                pendingSocket = null;
            }
            active = sessionActive;
        }
        if (listener != null) {
            listener.onConnected(socket);
        }
        NetworkReceiverService service = instance;
        if (service != null && visible) {
            service.showNotification(
                active
                    ? "Connected to a Windows display"
                    : "Ready for USB and Wi-Fi connections"
            );
        }
    }

    static void detach(Object owner) {
        synchronized (CONNECTION_GATE) {
            if (activityOwner == owner) {
                activityOwner = null;
                activityListener = null;
                activityVisible = false;
            }
        }
    }

    static boolean tryClaimSession() {
        synchronized (CONNECTION_GATE) {
            if (sessionActive) {
                return false;
            }
            sessionActive = true;
        }
        NetworkReceiverService service = instance;
        if (service != null) {
            service.showNotification("Connection in progress");
        }
        return true;
    }

    static void markSessionActive() {
        synchronized (CONNECTION_GATE) {
            sessionActive = true;
        }
        NetworkReceiverService service = instance;
        if (service != null) {
            service.showNotification(
                "Connected to a Windows display"
            );
        }
    }

    static void releaseSession() {
        Socket socket;
        synchronized (CONNECTION_GATE) {
            sessionActive = false;
            socket = pendingSocket;
            pendingSocket = null;
        }
        closeSocket(socket);
        NetworkReceiverService service = instance;
        if (service != null) {
            service.showNotification(
                "Ready for USB and Wi-Fi connections"
            );
        }
    }

    private static boolean hasActiveSession() {
        synchronized (CONNECTION_GATE) {
            return sessionActive;
        }
    }

    @Override
    public void onCreate() {
        super.onCreate();
        instance = this;
        createNotificationChannel();
        startForeground(
            NOTIFICATION_ID,
            createNotification(
                "Ready for USB and Wi-Fi connections"
            ),
            ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE
        );
        acquireMulticastLock();
        startNetworkServer();
    }

    @Override
    public int onStartCommand(
        Intent intent,
        int flags,
        int startId
    ) {
        startNetworkServer();
        return START_STICKY;
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }

    private void startNetworkServer() {
        if (destroyed || networkBridgeServer != null) {
            return;
        }
        try {
            networkBridgeServer = new NetworkBridgeServer(
                DeviceDiscoveryInfo.create(getApplicationContext()),
                NetworkReceiverService::hasActiveSession,
                this::handleNetworkSocket
            );
            serverRetryScheduled = false;
        } catch (IOException | RuntimeException error) {
            if (!serverRetryScheduled) {
                serverRetryScheduled = true;
                handler.postDelayed(() -> {
                    serverRetryScheduled = false;
                    startNetworkServer();
                }, SERVER_RETRY_DELAY_MS);
            }
        }
    }

    private void handleNetworkSocket(Socket socket) {
        if (!tryClaimSession()) {
            closeSocket(socket);
            return;
        }

        NetworkBridgeServer.Listener listener = null;
        synchronized (CONNECTION_GATE) {
            if (activityVisible && activityListener != null) {
                listener = activityListener;
            } else {
                closeSocket(pendingSocket);
                pendingSocket = socket;
            }
        }

        if (listener != null) {
            listener.onConnected(socket);
            return;
        }

        showNotification("Connection requested - tap to open");
        requestActivity();
        handler.postDelayed(
            () -> expirePendingSocket(socket),
            PENDING_CONNECTION_TIMEOUT_MS
        );
    }

    private void expirePendingSocket(Socket socket) {
        boolean expired = false;
        synchronized (CONNECTION_GATE) {
            if (pendingSocket == socket) {
                pendingSocket = null;
                sessionActive = false;
                expired = true;
            }
        }
        if (expired) {
            closeSocket(socket);
            showNotification(
                "Ready for USB and Wi-Fi connections"
            );
        }
    }

    private void requestActivity() {
        Intent intent = new Intent(this, MainActivity.class);
        intent.addFlags(
            Intent.FLAG_ACTIVITY_NEW_TASK
                | Intent.FLAG_ACTIVITY_CLEAR_TOP
                | Intent.FLAG_ACTIVITY_SINGLE_TOP
        );
        try {
            startActivity(intent);
        } catch (RuntimeException ignored) {
        }
    }

    private void acquireMulticastLock() {
        WifiManager wifiManager =
            getApplicationContext().getSystemService(
                WifiManager.class
            );
        if (wifiManager == null) {
            return;
        }
        multicastLock = wifiManager.createMulticastLock(
            "ScreenBridgeDiscovery"
        );
        multicastLock.setReferenceCounted(false);
        multicastLock.acquire();
    }

    private void createNotificationChannel() {
        NotificationChannel channel = new NotificationChannel(
            CHANNEL_ID,
            "ScreenBridge receiver",
            NotificationManager.IMPORTANCE_LOW
        );
        channel.setDescription(
            "Keeps ScreenBridge available for USB and Wi-Fi connections"
        );
        NotificationManager manager =
            getSystemService(NotificationManager.class);
        if (manager != null) {
            manager.createNotificationChannel(channel);
        }
    }

    private Notification createNotification(String status) {
        Intent intent = new Intent(this, MainActivity.class);
        intent.addFlags(
            Intent.FLAG_ACTIVITY_CLEAR_TOP
                | Intent.FLAG_ACTIVITY_SINGLE_TOP
        );
        PendingIntent contentIntent = PendingIntent.getActivity(
            this,
            0,
            intent,
            PendingIntent.FLAG_UPDATE_CURRENT
                | PendingIntent.FLAG_IMMUTABLE
        );
        return new Notification.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_screenbridge_service)
            .setContentTitle("ScreenBridge")
            .setContentText(status)
            .setContentIntent(contentIntent)
            .setCategory(Notification.CATEGORY_SERVICE)
            .setOngoing(true)
            .setShowWhen(false)
            .build();
    }

    private void showNotification(String status) {
        if (destroyed) {
            return;
        }
        NotificationManager manager =
            getSystemService(NotificationManager.class);
        if (manager != null) {
            manager.notify(
                NOTIFICATION_ID,
                createNotification(status)
            );
        }
    }

    private static void closeSocket(Socket socket) {
        if (socket == null) {
            return;
        }
        try {
            socket.close();
        } catch (IOException ignored) {
        }
    }

    @Override
    public void onDestroy() {
        destroyed = true;
        handler.removeCallbacksAndMessages(null);
        if (networkBridgeServer != null) {
            networkBridgeServer.close();
            networkBridgeServer = null;
        }
        if (multicastLock != null && multicastLock.isHeld()) {
            multicastLock.release();
        }
        multicastLock = null;
        if (instance == this) {
            instance = null;
        }
        super.onDestroy();
    }
}
