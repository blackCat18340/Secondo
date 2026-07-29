package com.screenbridge.client;

import android.animation.ValueAnimator;
import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.RectF;
import android.view.HapticFeedbackConstants;
import android.view.MotionEvent;
import android.view.View;

final class TouchpadView extends View {
    interface EventSink {
        boolean send(MotionEvent event, int viewWidth, int viewHeight);
        void cancel();
    }

    // The header only confirms which PC is connected, so it gets out of the
    // way and leaves a plain touch surface.
    private static final long HEADER_HOLD_MILLIS = 2200L;
    private static final long HEADER_FADE_MILLIS = 600L;

    private static final byte FEEDBACK_CLICK = 1;
    private static final byte FEEDBACK_DRAG = 2;
    private static final byte FEEDBACK_GESTURE = 3;

    private final EventSink sink;
    private final Paint backgroundPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint borderPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint titlePaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint hintPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final RectF trackpadBounds = new RectF();
    private final float density;

    private StreamSession.TouchpadConfiguration configuration =
        StreamSession.TouchpadConfiguration.defaults();
    private boolean connected;
    private String hostName = "";
    private float headerAlpha;
    private ValueAnimator headerFade;

    TouchpadView(Context context, EventSink sink) {
        super(context);
        this.sink = sink;
        density = getResources().getDisplayMetrics().density;

        backgroundPaint.setColor(0x52171B1E);
        borderPaint.setStyle(Paint.Style.STROKE);
        borderPaint.setStrokeWidth(Math.max(1f, density));
        borderPaint.setColor(0xA65A6A72);

        titlePaint.setColor(Color.WHITE);
        titlePaint.setTextAlign(Paint.Align.CENTER);
        titlePaint.setTextSize(17f * density);
        titlePaint.setTypeface(
            android.graphics.Typeface.create(
                "sans-serif-medium",
                android.graphics.Typeface.NORMAL
            )
        );
        hintPaint.setColor(0xFF8F9AA1);
        hintPaint.setTextAlign(Paint.Align.CENTER);
        hintPaint.setTextSize(12.5f * density);

        setClickable(true);
        setFocusable(true);
        setHapticFeedbackEnabled(true);
        setBackgroundColor(Color.TRANSPARENT);
        setContentDescription("ScreenBridge touchpad");
    }

    void connect(
        String connectedHost,
        StreamSession.TouchpadConfiguration newConfiguration
    ) {
        hostName = connectedHost == null ? "" : connectedHost;
        configuration = newConfiguration == null
            ? StreamSession.TouchpadConfiguration.defaults()
            : newConfiguration;
        connected = true;
        startHeaderFade();
    }

    void disconnect() {
        if (connected) {
            sink.cancel();
        }
        connected = false;
        hostName = "";
        cancelHeaderFade();
        headerAlpha = 0f;
        invalidate();
    }

    @Override
    public boolean onTouchEvent(MotionEvent event) {
        if (!connected
            || !sink.send(event, getWidth(), getHeight())) {
            return false;
        }
        if (event.getActionMasked() == MotionEvent.ACTION_UP) {
            performClick();
        }
        return true;
    }

    @Override
    public boolean performClick() {
        super.performClick();
        return true;
    }

    void performFeedback(byte feedback) {
        if (!connected || !configuration.haptics) {
            return;
        }
        int hapticConstant;
        switch (feedback) {
            case FEEDBACK_CLICK:
                hapticConstant = HapticFeedbackConstants.KEYBOARD_TAP;
                break;
            case FEEDBACK_DRAG:
                hapticConstant = HapticFeedbackConstants.CONTEXT_CLICK;
                break;
            case FEEDBACK_GESTURE:
                hapticConstant = HapticFeedbackConstants.CONFIRM;
                break;
            default:
                return;
        }
        performHapticFeedback(hapticConstant);
    }

    @Override
    protected void onDraw(Canvas canvas) {
        super.onDraw(canvas);
        float margin = 18f * density;
        float radius = 24f * density;
        trackpadBounds.set(
            margin,
            margin,
            getWidth() - margin,
            getHeight() - margin
        );
        canvas.drawRoundRect(
            trackpadBounds,
            radius,
            radius,
            backgroundPaint
        );
        canvas.drawRoundRect(
            trackpadBounds,
            radius,
            radius,
            borderPaint
        );

        if (headerAlpha <= 0f) {
            return;
        }
        int alpha = Math.round(255f * headerAlpha);
        titlePaint.setAlpha(alpha);
        hintPaint.setAlpha(alpha);

        float centerX = getWidth() / 2f;
        float titleY = trackpadBounds.top + 42f * density;
        canvas.drawText(
            "ScreenBridge Touchpad",
            centerX,
            titleY,
            titlePaint
        );
        String status = hostName.isEmpty()
            ? "Connected"
            : "Connected to " + hostName;
        canvas.drawText(
            status,
            centerX,
            titleY + 25f * density,
            hintPaint
        );
    }

    private void startHeaderFade() {
        cancelHeaderFade();
        headerAlpha = 1f;
        headerFade = ValueAnimator.ofFloat(1f, 0f);
        headerFade.setStartDelay(HEADER_HOLD_MILLIS);
        headerFade.setDuration(HEADER_FADE_MILLIS);
        headerFade.addUpdateListener(animator -> {
            headerAlpha = (float) animator.getAnimatedValue();
            invalidate();
        });
        headerFade.start();
        invalidate();
    }

    private void cancelHeaderFade() {
        if (headerFade != null) {
            headerFade.cancel();
            headerFade = null;
        }
    }

    @Override
    protected void onDetachedFromWindow() {
        cancelHeaderFade();
        super.onDetachedFromWindow();
    }
}
