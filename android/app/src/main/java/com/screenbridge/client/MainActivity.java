package com.screenbridge.client;

import android.app.Activity;
import android.app.AlertDialog;
import android.app.GameManager;
import android.app.GameState;
import android.content.Intent;
import android.content.pm.ActivityInfo;
import android.content.res.Configuration;
import android.graphics.Color;
import android.graphics.Outline;
import android.graphics.PixelFormat;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.net.LocalSocket;
import android.os.Build;
import android.os.Bundle;
import android.os.Process;
import android.provider.Settings;
import android.view.Display;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.Surface;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.view.View;
import android.view.ViewOutlineProvider;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.view.WindowManager;
import android.widget.CheckBox;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;

import org.json.JSONObject;

import java.io.Closeable;
import java.io.IOException;
import java.io.File;
import java.net.InetAddress;
import java.net.Socket;

public final class MainActivity extends Activity
    implements SurfaceHolder.Callback, StreamSession.Listener {
    private static final String EXTRA_STREAM_WIDTH =
        "screenbridge_width";
    private static final String EXTRA_STREAM_HEIGHT =
        "screenbridge_height";
    private static final int UID_PER_ANDROID_USER = 100_000;

    private SurfaceView surfaceView;
    private TouchpadView touchpadView;
    private MediaPanelView mediaPanelView;
    private VirtualDeckView virtualDeckView;
    private LinearLayout statusContainer;
    private TextView statusPrimary;
    private TextView statusSecondary;
    private FrameLayout rootView;
    private JSONObject capabilities;
    private PairingManager pairingManager;
    private volatile StreamSession session;
    private AdbBridgeServer adbBridgeServer;
    private NetworkBridgeServer networkBridgeServer;
    private final Object adbBridgeGate = new Object();
    private Thread adbBridgeStartThread;
    private volatile boolean destroyed;
    private AlertDialog pairingDialog;
    private PairingManager.PairingRequest visiblePairingRequest;
    private float preferredStreamFps = 120f;
    private int videoWidth;
    private int videoHeight;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        applyRequestedStreamOrientation(getIntent());

        getWindow().addFlags(
            WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON
                | WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS
                | WindowManager.LayoutParams.FLAG_HARDWARE_ACCELERATED
        );
        getWindow().getAttributes().layoutInDisplayCutoutMode =
            WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS;

        surfaceView = new SurfaceView(this);
        // Lenovo/ZUI can leave the app window's opaque black buffer above the
        // default (below-window) SurfaceView.  This app has no overlay UI, so
        // keep the decoder surface above the window and make it explicitly
        // opaque.
        surfaceView.setZOrderOnTop(true);
        surfaceView.getHolder().setFormat(PixelFormat.OPAQUE);
        surfaceView.getHolder().addCallback(this);
        surfaceView.setOnTouchListener((view, event) -> {
            StreamSession activeSession = session;
            boolean handled = activeSession != null
                && activeSession.sendTouchEvent(
                    event,
                    view.getWidth(),
                    view.getHeight()
                );
            if (handled && event.getActionMasked() == MotionEvent.ACTION_UP) {
                view.performClick();
            }
            return handled;
        });
        surfaceView.setVisibility(View.INVISIBLE);
        touchpadView = new TouchpadView(
            this,
            new TouchpadView.EventSink() {
                @Override
                public boolean send(
                    MotionEvent event,
                    int viewWidth,
                    int viewHeight
                ) {
                    StreamSession activeSession = session;
                    return activeSession != null
                        && activeSession.sendTouchpadContactEvent(
                            event,
                            viewWidth,
                            viewHeight
                        );
                }

                @Override
                public void cancel() {
                    StreamSession activeSession = session;
                    if (activeSession != null) {
                        activeSession.cancelTouchpad();
                    }
                }
            }
        );
        touchpadView.setVisibility(View.INVISIBLE);
        mediaPanelView = new MediaPanelView(this);
        virtualDeckView = new VirtualDeckView(
            this,
            new VirtualDeckView.EventSink() {
                @Override
                public void send(
                    String buttonId,
                    String event,
                    boolean active
                ) {
                    StreamSession activeSession = session;
                    if (activeSession != null) {
                        activeSession.sendVirtualDeckAction(
                            buttonId,
                            event,
                            active
                        );
                    }
                }

                @Override
                public void sendLevel(String buttonId, int level) {
                    StreamSession activeSession = session;
                    if (activeSession != null) {
                        activeSession.sendVirtualDeckLevel(buttonId, level);
                    }
                }

                @Override
                public void sendColor(String buttonId, String color) {
                    StreamSession activeSession = session;
                    if (activeSession != null) activeSession.sendVirtualDeckColor(buttonId, color);
                }

                @Override
                public void sendTrack(String buttonId, String trackId) {
                    StreamSession activeSession = session;
                    if (activeSession != null) activeSession.sendVirtualDeckTrack(buttonId, trackId);
                }
            }
        );

        float density = getResources().getDisplayMetrics().density;
        ImageView statusIcon = new ImageView(this);
        statusIcon.setImageResource(R.mipmap.ic_launcher);
        statusIcon.setScaleType(ImageView.ScaleType.CENTER_CROP);
        statusIcon.setOutlineProvider(new ViewOutlineProvider() {
            @Override
            public void getOutline(View view, Outline outline) {
                outline.setRoundRect(
                    0,
                    0,
                    view.getWidth(),
                    view.getHeight(),
                    view.getHeight() * 0.25f
                );
            }
        });
        statusIcon.setClipToOutline(true);
        LinearLayout.LayoutParams iconParams =
            new LinearLayout.LayoutParams(
                Math.round(72f * density),
                Math.round(72f * density)
            );
        iconParams.gravity = Gravity.CENTER_HORIZONTAL;
        iconParams.bottomMargin = Math.round(24f * density);

        statusPrimary = new TextView(this);
        statusPrimary.setTextColor(Color.WHITE);
        statusPrimary.setTextSize(22f);
        statusPrimary.setTypeface(
            Typeface.create("sans-serif-medium", Typeface.NORMAL)
        );
        statusPrimary.setGravity(Gravity.CENTER);
        LinearLayout.LayoutParams primaryParams =
            new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT,
                LinearLayout.LayoutParams.WRAP_CONTENT
            );
        primaryParams.gravity = Gravity.CENTER_HORIZONTAL;

        statusSecondary = new TextView(this);
        statusSecondary.setTextColor(0xFF929CA2);
        statusSecondary.setTextSize(14f);
        statusSecondary.setGravity(Gravity.CENTER);
        LinearLayout.LayoutParams secondaryParams =
            new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT,
                LinearLayout.LayoutParams.WRAP_CONTENT
            );
        secondaryParams.gravity = Gravity.CENTER_HORIZONTAL;
        secondaryParams.topMargin = Math.round(8f * density);

        statusContainer = new LinearLayout(this);
        statusContainer.setOrientation(LinearLayout.VERTICAL);
        statusContainer.setGravity(Gravity.CENTER);
        statusContainer.setBackgroundColor(0xFF0E1113);
        int statusPadding = Math.round(32f * density);
        statusContainer.setPadding(
            statusPadding,
            statusPadding,
            statusPadding,
            statusPadding
        );
        statusContainer.addView(statusIcon, iconParams);
        statusContainer.addView(statusPrimary, primaryParams);
        statusContainer.addView(statusSecondary, secondaryParams);
        showStatus(
            "ScreenBridge",
            "Select this device in Windows to start pairing"
        );

        rootView = new FrameLayout(this);
        rootView.setBackgroundColor(Color.BLACK);
        rootView.addView(
            statusContainer,
            new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MATCH_PARENT,
                FrameLayout.LayoutParams.MATCH_PARENT
            )
        );
        FrameLayout.LayoutParams surfaceLayout =
            new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MATCH_PARENT,
                FrameLayout.LayoutParams.MATCH_PARENT
            );
        surfaceLayout.gravity = Gravity.CENTER;
        rootView.addView(surfaceView, surfaceLayout);
        rootView.addView(
            mediaPanelView,
            new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MATCH_PARENT,
                FrameLayout.LayoutParams.MATCH_PARENT
            )
        );
        rootView.addView(
            virtualDeckView,
            new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MATCH_PARENT,
                FrameLayout.LayoutParams.MATCH_PARENT
            )
        );
        rootView.addView(
            touchpadView,
            new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MATCH_PARENT,
                FrameLayout.LayoutParams.MATCH_PARENT
            )
        );
        rootView.addOnLayoutChangeListener(
            (view, left, top, right, bottom,
                oldLeft, oldTop, oldRight, oldBottom) -> {
                if (right - left != oldRight - oldLeft
                    || bottom - top != oldBottom - oldTop) {
                    updateVideoLayout();
                }
            }
        );
        setContentView(rootView);

        capabilities = CapabilityProbe.collect();
        pairingManager = new PairingManager(this);
        selectDisplayMode(preferredStreamFps);
        hideSystemUi();
        startAdbBridge();
        startNetworkBridge();
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        applyRequestedStreamOrientation(intent);
        hideSystemUi();
    }

    @Override
    public void onConfigurationChanged(Configuration configuration) {
        super.onConfigurationChanged(configuration);
        hideSystemUi();
        if (rootView != null) {
            rootView.post(() -> {
                updateVideoLayout();
                selectDisplayMode(preferredStreamFps);
                Surface surface =
                    surfaceView.getHolder().getSurface();
                applySurfaceFrameRate(surface);
            });
        }
    }

    @Override
    protected void onResume() {
        super.onResume();
        setGameState(true);
        hideSystemUi();
        surfaceView.postDelayed(this::hideSystemUi, 300);
        surfaceView.postDelayed(this::hideSystemUi, 1200);
    }

    @Override
    public void onWindowFocusChanged(boolean hasFocus) {
        super.onWindowFocusChanged(hasFocus);
        if (hasFocus) {
            hideSystemUi();
        }
    }

    @Override
    protected void onPause() {
        if (session != null) {
            session.cancelTouch();
            session.cancelTouchpad();
        }
        setGameState(false);
        super.onPause();
    }

    private void selectDisplayMode(float targetRefreshRate) {
        Display display = getDisplay();
        if (display == null) {
            return;
        }

        Display.Mode current = display.getMode();
        Display.Mode best = null;
        double bestScore = Double.MAX_VALUE;
        for (Display.Mode mode : display.getSupportedModes()) {
            int width = mode.getPhysicalWidth();
            int height = mode.getPhysicalHeight();
            boolean currentSize =
                (width == current.getPhysicalWidth()
                    && height == current.getPhysicalHeight())
                || (width == current.getPhysicalHeight()
                    && height == current.getPhysicalWidth());
            if (!currentSize) {
                continue;
            }

            double score = displayModeScore(
                mode.getRefreshRate(),
                targetRefreshRate
            );
            if (best == null
                || score < bestScore - 0.001
                || (Math.abs(score - bestScore) <= 0.001
                    && mode.getModeId() == current.getModeId())) {
                best = mode;
                bestScore = score;
            }
        }
        if (best != null) {
            WindowManager.LayoutParams attributes = getWindow().getAttributes();
            attributes.preferredDisplayModeId = best.getModeId();
            attributes.preferredRefreshRate = best.getRefreshRate();
            getWindow().setAttributes(attributes);
        }
    }

    private static double displayModeScore(
        float refreshRate,
        float targetRefreshRate
    ) {
        float target = Math.max(1f, targetRefreshRate);
        boolean fastEnough = refreshRate + 0.5f >= target;
        int multiple = Math.max(1, Math.round(refreshRate / target));
        double cadenceError =
            Math.abs(refreshRate - target * multiple);

        // Prefer an exact refresh-rate match. If that is unavailable, prefer
        // an integer multiple such as 120 Hz for a 60 FPS stream so every
        // video frame receives the same number of display refreshes.
        if (fastEnough && multiple == 1 && cadenceError <= 3.0) {
            return cadenceError * 10.0 + refreshRate / 10_000.0;
        }
        if (fastEnough && cadenceError <= 3.0) {
            return 100.0
                + cadenceError * 10.0
                + refreshRate / 1_000.0;
        }
        if (fastEnough) {
            return 1_000.0 + Math.abs(refreshRate - target);
        }
        return 2_000.0 + (target - refreshRate);
    }

    private void hideSystemUi() {
        WindowInsetsController controller = getWindow().getInsetsController();
        if (controller == null) {
            return;
        }
        controller.setSystemBarsBehavior(
            WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        );
        controller.hide(WindowInsets.Type.systemBars());
    }

    private void startAdbBridge() {
        synchronized (adbBridgeGate) {
            if (adbBridgeServer != null
                || adbBridgeStartThread != null
                || destroyed) {
                return;
            }
            adbBridgeStartThread = new Thread(
                this::startAdbBridgeWithRetry,
                "ScreenBridge-ADB-Start"
            );
            adbBridgeStartThread.start();
        }
    }

    private void startAdbBridgeWithRetry() {
        for (int attempt = 0; attempt < 30 && !destroyed; ++attempt) {
            try {
                AdbBridgeServer candidate = new AdbBridgeServer(
                    getAdbSocketName(),
                    this::dispatchAdbSocket
                );
                boolean keep;
                synchronized (adbBridgeGate) {
                    keep = !destroyed && adbBridgeServer == null;
                    if (keep) {
                        adbBridgeServer = candidate;
                    }
                    adbBridgeStartThread = null;
                }
                if (!keep) {
                    candidate.close();
                }
                return;
            } catch (IOException ignored) {
                try {
                    Thread.sleep(100);
                } catch (InterruptedException interrupted) {
                    Thread.currentThread().interrupt();
                    break;
                }
            }
        }

        synchronized (adbBridgeGate) {
            adbBridgeStartThread = null;
        }
        if (!destroyed) {
            runOnUiThread(() -> {
                if (!destroyed) {
                    showStatus(
                        "USB receiver unavailable",
                        "Restart the app to try again"
                    );
                }
            });
        }
    }

    private static String getAdbSocketName() {
        int userId = Process.myUid() / UID_PER_ANDROID_USER;
        return "screenbridge_" + userId;
    }

    private void startNetworkBridge() {
        try {
            networkBridgeServer = new NetworkBridgeServer(
                DeviceDiscoveryInfo.create(this),
                this::hasActiveStream,
                this::dispatchNetworkSocket
            );
        } catch (IOException ignored) {
        }
    }

    private boolean hasActiveStream() {
        StreamSession activeSession = session;
        return activeSession != null && activeSession.isStreaming();
    }

    private void dispatchNetworkSocket(Socket socket) {
        if (destroyed) {
            closeSocket(socket);
            return;
        }
        runOnUiThread(() -> {
            if (destroyed) {
                closeSocket(socket);
            } else {
                openNetworkSocket(socket);
            }
        });
    }

    private static void closeSocket(Socket socket) {
        try {
            socket.close();
        } catch (IOException ignored) {
        }
    }

    private void openNetworkSocket(Socket socket) {
        openSession(
            socket,
            socket.getInetAddress(),
            "Unable to open the ScreenBridge network connection"
        );
    }

    /**
     * Hands one accepted transport to a new session. Socket and LocalSocket
     * share no interface, so the streams are pulled here rather than by the
     * caller.
     */
    private void openSession(
        Closeable transport,
        InetAddress networkPeer,
        String failureDetail
    ) {
        StreamSession activeSession = session;
        if (activeSession != null && !activeSession.isClosed()) {
            closeTransport(transport);
            return;
        }
        closeSession();
        try {
            session = new StreamSession(
                transport instanceof Socket
                    ? ((Socket) transport).getInputStream()
                    : ((LocalSocket) transport).getInputStream(),
                transport instanceof Socket
                    ? ((Socket) transport).getOutputStream()
                    : ((LocalSocket) transport).getOutputStream(),
                transport,
                capabilities,
                pairingManager,
                this,
                getAppVsyncOffsetNanos(),
                getApplicationContext(),
                networkPeer
            );
            Surface surface = surfaceView.getHolder().getSurface();
            if (surface != null && surface.isValid()) {
                session.setSurface(surface);
            }
        } catch (IOException ignored) {
            closeTransport(transport);
            showStatus("Connection failed", failureDetail);
        }
    }

    private static void closeTransport(Closeable transport) {
        try {
            transport.close();
        } catch (IOException ignored) {
        }
    }

    private void dispatchAdbSocket(LocalSocket socket) {
        if (destroyed) {
            closeSocket(socket);
            return;
        }
        runOnUiThread(() -> {
            if (destroyed) {
                closeSocket(socket);
            } else {
                openAdbSocket(socket);
            }
        });
    }

    private static void closeSocket(LocalSocket socket) {
        try {
            socket.close();
        } catch (IOException ignored) {
        }
    }

    private void openAdbSocket(LocalSocket socket) {
        openSession(
            socket,
            null,
            "Unable to open the ScreenBridge USB connection"
        );
    }

    @Override
    public void onPairingRequested(PairingManager.PairingRequest request) {
        runOnUiThread(() -> showPairingDialog(request));
    }

    @Override
    public void onPairingFinished(PairingManager.PairingRequest request) {
        runOnUiThread(() -> {
            if (visiblePairingRequest != request) {
                return;
            }
            visiblePairingRequest = null;
            if (pairingDialog != null) {
                pairingDialog.dismiss();
                pairingDialog = null;
            }
        });
    }

    @Override
    public String onUpdatePackage(
        byte[] packageData,
        int packageLength
    ) {
        try {
            AndroidUpdateInstaller.UpdateMetadata update =
                AndroidUpdateInstaller.install(
                    getApplicationContext(),
                    packageData,
                    packageLength
                );
            runOnUiThread(() -> showStatus(
                "ScreenBridge " + update.versionName + " ready",
                "Confirm the Android installation prompt"
            ));
            return "";
        } catch (
            AndroidUpdateInstaller.InstallPermissionRequiredException
                permissionRequired
        ) {
            runOnUiThread(this::requestInstallPermission);
            return permissionRequired.getMessage();
        } catch (AndroidUpdateInstaller.AlreadyCurrentException current) {
            return AndroidUpdateInstaller.ALREADY_CURRENT;
        } catch (Exception error) {
            String detail = error.getMessage();
            return detail == null || detail.trim().isEmpty()
                ? "Android could not prepare the ScreenBridge update."
                : detail;
        }
    }

    private void requestInstallPermission() {
        showStatus(
            "Update permission required",
            "Allow ScreenBridge to install unknown apps, then retry"
        );
        Intent settings = new Intent(
            Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
            Uri.parse("package:" + getPackageName())
        );
        startActivity(settings);
    }

    @Override
    public void onStreamAuthorized(String hostName) {
        runOnUiThread(() -> {
            mediaPanelView.hideMedia();
            virtualDeckView.disconnect();
            touchpadView.disconnect();
            touchpadView.setVisibility(View.INVISIBLE);
            showStatus("Paired with " + hostName, "Waiting for video…");
            statusContainer.setVisibility(View.VISIBLE);
            surfaceView.setVisibility(View.INVISIBLE);
        });
    }

    @Override
    public void onTouchpadAuthorized(
        String hostName,
        StreamSession.TouchpadConfiguration configuration
    ) {
        runOnUiThread(() -> {
            int orientation =
                ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE;
            if (getRequestedOrientation() != orientation) {
                setRequestedOrientation(orientation);
            }
            surfaceView.setVisibility(View.INVISIBLE);
            mediaPanelView.hideMedia();
            virtualDeckView.disconnect();
            statusContainer.setVisibility(View.INVISIBLE);
            touchpadView.connect(hostName, configuration);
            touchpadView.setVisibility(View.VISIBLE);
        });
    }

    @Override
    public void onTouchpadFeedback(byte feedback) {
        runOnUiThread(() -> touchpadView.performFeedback(feedback));
    }

    @Override
    public void onMediaPanelAuthorized(String hostName, String panelName) {
        runOnUiThread(() -> {
            surfaceView.setVisibility(View.INVISIBLE);
            touchpadView.disconnect();
            touchpadView.setVisibility(View.INVISIBLE);
            mediaPanelView.hideMedia();
            virtualDeckView.disconnect();
            statusContainer.setVisibility(View.VISIBLE);
            showStatus(
                panelName,
                "Receiving media from " + hostName + "…"
            );
        });
    }

    @Override
    public void onMediaReady(
        MediaPanelStore.Layout layout,
        java.util.List<String> paths
    ) {
        runOnUiThread(() -> {
            try {
                // The panel stays locked to the chosen orientation so a
                // wall-mounted device does not rotate with the sensor. The
                // reverse variants cover a device mounted upside down.
                int requested = mediaPanelOrientation(layout.orientation);
                if (getRequestedOrientation() != requested) {
                    setRequestedOrientation(requested);
                }
                mediaPanelView.showLayout(layout, paths);
                statusContainer.setVisibility(View.INVISIBLE);
            } catch (IOException error) {
                mediaPanelView.hideMedia();
                statusContainer.setVisibility(View.VISIBLE);
                showStatus(layout.name, "Unable to display the selected media");
            }
        });
    }

    @Override
    public void onMediaMetrics(org.json.JSONObject values) {
        runOnUiThread(() -> mediaPanelView.updateMetrics(values));
    }

    @Override
    public void onVirtualDeckAuthorized(String hostName, String deckName) {
        runOnUiThread(() -> {
            int orientation = ActivityInfo.SCREEN_ORIENTATION_FULL_SENSOR;
            if (getRequestedOrientation() != orientation) {
                setRequestedOrientation(orientation);
            }
            surfaceView.setVisibility(View.INVISIBLE);
            touchpadView.disconnect();
            touchpadView.setVisibility(View.INVISIBLE);
            mediaPanelView.hideMedia();
            virtualDeckView.disconnect();
            statusContainer.setVisibility(View.VISIBLE);
            showStatus(deckName, "Receiving controls from " + hostName);
        });
    }

    @Override
    public void onVirtualDeckState(StreamSession origin, JSONObject state) {
        runOnUiThread(() -> {
            // A queued callback from a disconnected transport cannot repaint
            // the next session's deck.
            if (session != origin) return;
            String profileId = state.optString("profileId", "");
            if (!profileId.isEmpty()) virtualDeckView.switchProfile(profileId);
            if (!state.optString("buttonId", "").isEmpty()) virtualDeckView.applyState(state);
        });
    }

    @Override
    public void onVirtualDeckReady(
        VirtualDeckLayout layout,
        java.util.Map<String, String> images
    ) {
        runOnUiThread(() -> {
            int orientation = "portrait".equals(layout.orientation)
                ? ActivityInfo.SCREEN_ORIENTATION_SENSOR_PORTRAIT
                : ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE;
            if (getRequestedOrientation() != orientation) {
                setRequestedOrientation(orientation);
            }
            surfaceView.setVisibility(View.INVISIBLE);
            touchpadView.disconnect();
            touchpadView.setVisibility(View.INVISIBLE);
            mediaPanelView.hideMedia();
            statusContainer.setVisibility(View.INVISIBLE);
            virtualDeckView.showLayout(layout, images);
        });
    }

    @Override
    public void onVideoConfigured(int width, int height, int fps) {
        runOnUiThread(() -> {
            mediaPanelView.hideMedia();
            virtualDeckView.disconnect();
            preferredStreamFps = Math.max(1f, fps);
            int orientation =
                getStreamOrientation(width, height);
            if (getRequestedOrientation() != orientation) {
                setRequestedOrientation(orientation);
            }
            videoWidth = width;
            videoHeight = height;
            updateVideoLayout();
            selectDisplayMode(preferredStreamFps);
            Surface surface = surfaceView.getHolder().getSurface();
            applySurfaceFrameRate(surface);
            statusContainer.setVisibility(View.INVISIBLE);
            touchpadView.disconnect();
            touchpadView.setVisibility(View.INVISIBLE);
            surfaceView.setVisibility(View.VISIBLE);
            showStatus(
                "Receiving",
                width + " × " + height + " @ " + fps + " FPS"
            );
        });
    }

    private void applyRequestedStreamOrientation(Intent intent) {
        int width = intent == null
            ? 0
            : intent.getIntExtra(EXTRA_STREAM_WIDTH, 0);
        int height = intent == null
            ? 0
            : intent.getIntExtra(EXTRA_STREAM_HEIGHT, 0);
        int orientation = getStreamOrientation(width, height);
        if (getRequestedOrientation() != orientation) {
            setRequestedOrientation(orientation);
        }
    }

    /**
     * Maps a media panel orientation onto a locked activity orientation.
     * The reverse variants rotate the panel 180 degrees so a device mounted
     * upside down still shows the media the right way up to the viewer.
     */
    private static int mediaPanelOrientation(String orientation) {
        if ("landscape".equals(orientation)) {
            return ActivityInfo.SCREEN_ORIENTATION_LANDSCAPE;
        }
        if ("reverse-landscape".equals(orientation)) {
            return ActivityInfo.SCREEN_ORIENTATION_REVERSE_LANDSCAPE;
        }
        if ("reverse-portrait".equals(orientation)) {
            return ActivityInfo.SCREEN_ORIENTATION_REVERSE_PORTRAIT;
        }
        return ActivityInfo.SCREEN_ORIENTATION_PORTRAIT;
    }

    private static int getStreamOrientation(int width, int height) {
        if (width > height) {
            return ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE;
        }
        if (height > width) {
            return ActivityInfo.SCREEN_ORIENTATION_SENSOR_PORTRAIT;
        }
        return ActivityInfo.SCREEN_ORIENTATION_FULL_SENSOR;
    }

    @Override
    public void onSessionClosed(StreamSession closedSession) {
        runOnUiThread(() -> {
            if (session != closedSession) {
                return;
            }
            session = null;
            surfaceView.setVisibility(View.INVISIBLE);
            virtualDeckView.disconnect();
            touchpadView.disconnect();
            touchpadView.setVisibility(View.INVISIBLE);
            if (mediaPanelView.isActive()) {
                statusContainer.setVisibility(View.INVISIBLE);
                return;
            }
            statusContainer.setVisibility(View.VISIBLE);
            showStatus(
                "ScreenBridge",
                "Select this device in Windows to connect"
            );
        });
    }

    private void showPairingDialog(PairingManager.PairingRequest request) {
        if (isFinishing() || isDestroyed()) {
            request.reject();
            return;
        }
        if (pairingDialog != null) {
            pairingDialog.dismiss();
        }
        visiblePairingRequest = request;
        surfaceView.setVisibility(View.INVISIBLE);
        virtualDeckView.disconnect();
        touchpadView.disconnect();
        touchpadView.setVisibility(View.INVISIBLE);
        statusContainer.setVisibility(View.VISIBLE);
        showStatus(
            "Pairing request",
            request.hostName + " wants to connect"
        );

        float density = getResources().getDisplayMetrics().density;
        int horizontalPadding = Math.round(28f * density);
        int verticalPadding = Math.round(12f * density);
        LinearLayout content = new LinearLayout(this);
        content.setOrientation(LinearLayout.VERTICAL);
        content.setPadding(
            horizontalPadding,
            verticalPadding,
            horizontalPadding,
            0
        );

        TextView description = new TextView(this);
        description.setText(
            request.hostName
                + " wants to connect to this device.\n"
                + "Make sure Windows shows the same pairing code:"
        );
        description.setTextSize(15f);
        description.setTextColor(0xFFC9C9CE);
        content.addView(description);

        TextView code = new TextView(this);
        code.setText(request.code);
        code.setTextSize(36f);
        code.setTypeface(Typeface.MONOSPACE, Typeface.BOLD);
        code.setLetterSpacing(0.16f);
        code.setGravity(Gravity.CENTER);
        code.setTextColor(Color.WHITE);
        code.setPadding(0, Math.round(18f * density), 0, Math.round(12f * density));
        content.addView(code);

        CheckBox remember = new CheckBox(this);
        remember.setText("Remember this computer on this device");
        remember.setTextSize(14f);
        remember.setTextColor(0xFF929CA2);
        remember.setChecked(true);
        content.addView(remember);

        AlertDialog dialog = new AlertDialog.Builder(this)
            .setTitle("Pair ScreenBridge")
            .setView(content)
            .setPositiveButton(
                "Allow",
                (ignored, which) -> request.approve(remember.isChecked())
            )
            .setNegativeButton(
                "Decline",
                (ignored, which) -> request.reject()
            )
            .setOnCancelListener(ignored -> request.reject())
            .create();
        dialog.setOnDismissListener(ignored -> {
            if (pairingDialog == dialog) {
                pairingDialog = null;
            }
        });
        pairingDialog = dialog;
        dialog.show();
        if (dialog.getWindow() != null) {
            GradientDrawable dialogBackground = new GradientDrawable();
            dialogBackground.setColor(0xFF17171A);
            dialogBackground.setCornerRadius(16f * density);
            dialog.getWindow().setBackgroundDrawable(dialogBackground);
        }
        dialog.getButton(AlertDialog.BUTTON_POSITIVE)
            .setTextColor(0xFF56C8DA);
        dialog.getButton(AlertDialog.BUTTON_NEGATIVE)
            .setTextColor(0xFF929CA2);
    }

    private void showStatus(String primary, String secondary) {
        statusPrimary.setText(primary);
        statusSecondary.setText(secondary);
    }

    @Override
    public void surfaceCreated(SurfaceHolder holder) {
        Surface surface = holder.getSurface();
        applySurfaceFrameRate(surface);
        if (session != null) {
            session.setSurface(surface);
        }
    }

    private void applySurfaceFrameRate(Surface surface) {
        if (surface == null || !surface.isValid()) {
            return;
        }
        if (Build.VERSION.SDK_INT >= 31) {
            surface.setFrameRate(
                preferredStreamFps,
                Surface.FRAME_RATE_COMPATIBILITY_FIXED_SOURCE,
                Surface.CHANGE_FRAME_RATE_ALWAYS
            );
        } else {
            surface.setFrameRate(
                preferredStreamFps,
                Surface.FRAME_RATE_COMPATIBILITY_FIXED_SOURCE
            );
        }
    }

    private void updateVideoLayout() {
        if (videoWidth <= 0
            || videoHeight <= 0
            || rootView == null
            || rootView.getWidth() <= 0
            || rootView.getHeight() <= 0) {
            return;
        }

        int availableWidth = rootView.getWidth();
        int availableHeight = rootView.getHeight();
        double scale = Math.min(
            availableWidth / (double) videoWidth,
            availableHeight / (double) videoHeight
        );
        int scaledWidth = Math.max(
            1,
            (int) Math.round(videoWidth * scale)
        );
        int scaledHeight = Math.max(
            1,
            (int) Math.round(videoHeight * scale)
        );

        FrameLayout.LayoutParams layout =
            (FrameLayout.LayoutParams) surfaceView.getLayoutParams();
        if (layout.width != scaledWidth || layout.height != scaledHeight) {
            layout.width = scaledWidth;
            layout.height = scaledHeight;
            layout.gravity = Gravity.CENTER;
            surfaceView.setLayoutParams(layout);
        }
        surfaceView.getHolder().setFixedSize(videoWidth, videoHeight);
    }

    @Override
    public void surfaceChanged(SurfaceHolder holder, int format, int width, int height) {
    }

    @Override
    public void surfaceDestroyed(SurfaceHolder holder) {
        if (session != null) {
            session.setSurface(null);
        }
    }

    private long getAppVsyncOffsetNanos() {
        Display display = getDisplay();
        return display == null ? 0L : display.getAppVsyncOffsetNanos();
    }

    private void setGameState(boolean playing) {
        if (Build.VERSION.SDK_INT < 33) {
            return;
        }
        GameManager manager = getSystemService(GameManager.class);
        if (manager != null) {
            manager.setGameState(new GameState(
                false,
                playing
                    ? GameState.MODE_GAMEPLAY_UNINTERRUPTIBLE
                    : GameState.MODE_NONE
            ));
        }
    }

    private void closeSession() {
        StreamSession activeSession = session;
        if (activeSession != null) {
            activeSession.close();
            session = null;
        }
    }

    @Override
    protected void onDestroy() {
        destroyed = true;
        touchpadView.disconnect();
        virtualDeckView.disconnect();
        if (pairingDialog != null) {
            pairingDialog.dismiss();
            pairingDialog = null;
        }

        AdbBridgeServer bridge;
        Thread bridgeStartThread;
        synchronized (adbBridgeGate) {
            bridge = adbBridgeServer;
            adbBridgeServer = null;
            bridgeStartThread = adbBridgeStartThread;
            adbBridgeStartThread = null;
        }
        if (bridge != null) {
            bridge.close();
        }
        if (networkBridgeServer != null) {
            networkBridgeServer.close();
            networkBridgeServer = null;
        }
        if (bridgeStartThread != null) {
            bridgeStartThread.interrupt();
            try {
                bridgeStartThread.join(1_000);
            } catch (InterruptedException interrupted) {
                Thread.currentThread().interrupt();
            }
        }
        closeSession();
        super.onDestroy();
    }
}
