package com.screenbridge.client;

import android.app.Activity;
import android.app.AlertDialog;
import android.app.GameManager;
import android.app.GameState;
import android.content.Intent;
import android.content.pm.ActivityInfo;
import android.content.res.Configuration;
import android.graphics.Color;
import android.graphics.PixelFormat;
import android.graphics.Typeface;
import android.net.LocalSocket;
import android.os.Build;
import android.os.Bundle;
import android.os.Process;
import android.view.Display;
import android.view.Gravity;
import android.view.Surface;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.view.View;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.view.WindowManager;
import android.widget.CheckBox;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.TextView;

import org.json.JSONObject;

import java.io.IOException;

public final class MainActivity extends Activity
    implements SurfaceHolder.Callback, StreamSession.Listener {
    private static final String EXTRA_STREAM_WIDTH =
        "screenbridge_width";
    private static final String EXTRA_STREAM_HEIGHT =
        "screenbridge_height";
    private static final int UID_PER_ANDROID_USER = 100_000;

    private SurfaceView surfaceView;
    private TextView statusView;
    private FrameLayout rootView;
    private JSONObject capabilities;
    private PairingManager pairingManager;
    private StreamSession session;
    private AdbBridgeServer adbBridgeServer;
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
        surfaceView.setVisibility(View.INVISIBLE);

        statusView = new TextView(this);
        statusView.setText(
            "ScreenBridge\n\n請在 Windows 選擇這台裝置以開始配對"
        );
        statusView.setTextColor(Color.WHITE);
        statusView.setTextSize(24f);
        statusView.setGravity(Gravity.CENTER);
        statusView.setBackgroundColor(Color.rgb(8, 14, 26));

        rootView = new FrameLayout(this);
        rootView.setBackgroundColor(Color.BLACK);
        rootView.addView(
            statusView,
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
                    statusView.setText(
                        "無法啟動 ScreenBridge USB 接收器"
                    );
                }
            });
        }
    }

    private static String getAdbSocketName() {
        int userId = Process.myUid() / UID_PER_ANDROID_USER;
        return "screenbridge_" + userId;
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
        closeSession();
        try {
            session = new StreamSession(
                socket.getInputStream(),
                socket.getOutputStream(),
                socket,
                capabilities,
                pairingManager,
                this,
                getAppVsyncOffsetNanos()
            );
            Surface surface = surfaceView.getHolder().getSurface();
            if (surface != null && surface.isValid()) {
                session.setSurface(surface);
            }
        } catch (IOException ignored) {
            try {
                socket.close();
            } catch (IOException closeError) {
            }
            statusView.setText("無法開啟 ScreenBridge USB 連線");
        }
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
    public void onStreamAuthorized(String hostName) {
        runOnUiThread(() -> {
            statusView.setText("已配對 " + hostName + "，等待影像…");
            statusView.setVisibility(View.VISIBLE);
            surfaceView.setVisibility(View.INVISIBLE);
        });
    }

    @Override
    public void onVideoConfigured(int width, int height, int fps) {
        runOnUiThread(() -> {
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
            statusView.setVisibility(View.INVISIBLE);
            surfaceView.setVisibility(View.VISIBLE);
            statusView.setText(
                "正在接收 "
                    + width
                    + " × "
                    + height
                    + " @ "
                    + fps
                    + " FPS…"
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
    public void onSessionClosed() {
        runOnUiThread(() -> {
            surfaceView.setVisibility(View.INVISIBLE);
            statusView.setVisibility(View.VISIBLE);
            statusView.setText(
                "ScreenBridge\n\n請在 Windows 選擇這台裝置以開始連線"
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
        statusView.setVisibility(View.VISIBLE);
        statusView.setText("收到 " + request.hostName + " 的配對要求");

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
                + " 想要連線到這台裝置。\n"
                + "請確認 Windows 顯示相同的配對碼："
        );
        description.setTextSize(17f);
        content.addView(description);

        TextView code = new TextView(this);
        code.setText(request.code);
        code.setTextSize(36f);
        code.setTypeface(Typeface.MONOSPACE, Typeface.BOLD);
        code.setLetterSpacing(0.16f);
        code.setGravity(Gravity.CENTER);
        code.setPadding(0, Math.round(18f * density), 0, Math.round(12f * density));
        content.addView(code);

        CheckBox remember = new CheckBox(this);
        remember.setText("在這台 Android 裝置上記住此電腦");
        remember.setTextSize(16f);
        remember.setChecked(true);
        content.addView(remember);

        AlertDialog dialog = new AlertDialog.Builder(this)
            .setTitle("配對 ScreenBridge")
            .setView(content)
            .setPositiveButton(
                "允許配對",
                (ignored, which) -> request.approve(remember.isChecked())
            )
            .setNegativeButton(
                "拒絕",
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
        if (Build.VERSION.SDK_INT < 31) {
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
        if (session != null) {
            session.close();
            session = null;
        }
    }

    @Override
    protected void onDestroy() {
        destroyed = true;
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
