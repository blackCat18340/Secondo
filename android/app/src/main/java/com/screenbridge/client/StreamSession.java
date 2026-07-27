package com.screenbridge.client;

import android.view.MotionEvent;
import android.view.Surface;

import com.screenbridge.client.protocol.Packet;
import com.screenbridge.client.protocol.PacketReader;
import com.screenbridge.client.protocol.PacketWriter;
import com.screenbridge.client.protocol.Protocol;

import org.json.JSONObject;

import java.io.Closeable;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;

public final class StreamSession implements AutoCloseable {
    public interface Listener {
        void onPairingRequested(PairingManager.PairingRequest request);
        void onPairingFinished(PairingManager.PairingRequest request);
        void onStreamAuthorized(String hostName);
        void onVideoConfigured(int width, int height, int fps);
        void onSessionClosed();
    }

    private final JSONObject capabilities;
    private final InputStream input;
    private final OutputStream output;
    private final Closeable transport;
    private final PairingManager pairingManager;
    private final Listener listener;
    private final PacketWriter writer;
    private final TouchSender touchSender;
    private final Thread readerThread;
    private final Object decoderGate = new Object();
    private final long appVsyncOffsetNanos;

    private volatile boolean closed;
    private boolean helloReceived;
    private boolean streamAuthorized;
    private boolean touchEnabled;
    private boolean windowsRememberDevice;
    private String purpose = "";
    private String hostName = "";
    private PairingManager.PairingRequest pairingRequest;
    private Surface surface;
    private JSONObject pendingVideoConfig;
    private VideoDecoder decoder;

    public StreamSession(
        InputStream input,
        OutputStream output,
        Closeable transport,
        JSONObject capabilities,
        PairingManager pairingManager,
        Listener listener,
        long appVsyncOffsetNanos
    ) {
        this.capabilities = capabilities;
        this.input = input;
        this.output = output;
        this.transport = transport;
        this.pairingManager = pairingManager;
        this.listener = listener;
        this.appVsyncOffsetNanos = appVsyncOffsetNanos;
        writer = new PacketWriter(output);
        touchSender = new TouchSender(writer, this::close);
        readerThread = new Thread(this::readLoop, "ScreenBridge-Transport");
        readerThread.setPriority(Thread.MAX_PRIORITY);
        readerThread.start();
    }

    public void setSurface(Surface newSurface) {
        synchronized (decoderGate) {
            surface = newSurface;
            if (decoder != null) {
                decoder.close();
                decoder = null;
            }
            if (surface != null && surface.isValid()) {
                decoder = new VideoDecoder(surface, appVsyncOffsetNanos);
                if (pendingVideoConfig != null) {
                    decoder.configure(pendingVideoConfig);
                }
            }
        }
    }

    public boolean sendTouchEvent(
        MotionEvent event,
        int viewWidth,
        int viewHeight
    ) {
        return streamAuthorized
            && touchSender.send(event, viewWidth, viewHeight);
    }

    public void cancelTouch() {
        if (streamAuthorized) {
            touchSender.cancel();
        }
    }

    private void readLoop() {
        PacketReader reader = new PacketReader(input);
        try {
            while (!closed) {
                Packet packet = reader.read();
                boolean retained = false;
                try {
                    retained = handle(packet, reader);
                } finally {
                    if (!retained) {
                        reader.release(packet);
                    }
                }
            }
        } catch (Exception ignored) {
        } finally {
            close();
        }
    }

    private boolean handle(Packet packet, PacketReader reader) throws Exception {
        switch (packet.type) {
            case Protocol.HELLO:
                handleHello(jsonPayload(packet));
                return false;

            case Protocol.PAIRING_CONFIRM:
                handlePairingConfirm(jsonPayload(packet));
                return false;

            case Protocol.VIDEO_CONFIG:
                requireStreamAuthorization();
                JSONObject config = jsonPayload(packet);
                listener.onVideoConfigured(
                    config.optInt("width", 0),
                    config.optInt("height", 0),
                    config.optInt("fps", 60)
                );
                synchronized (decoderGate) {
                    pendingVideoConfig = config;
                    if (decoder != null) {
                        decoder.configure(config);
                    }
                }
                return false;

            case Protocol.VIDEO_FRAME:
                requireStreamAuthorization();
                synchronized (decoderGate) {
                    if (decoder != null) {
                        return decoder.offerFrame(
                            packet.payload,
                            packet.payloadLength,
                            packet.timestampUs,
                            packet.flags,
                            () -> reader.release(packet)
                        );
                    }
                }
                return false;

            default:
                throw new IOException(
                    "Unsupported ScreenBridge packet type " + packet.type
                );
        }
    }

    private void handleHello(JSONObject hello) throws Exception {
        if (helloReceived) {
            throw new IOException("The host sent more than one Hello packet");
        }
        helloReceived = true;

        String hostId = hello.optString("hostId", "").trim();
        hostName = hello.optString("host", "Windows PC").trim();
        purpose = hello.optString("purpose", "stream").trim();
        String pairingToken = hello.optString("pairingToken", "");
        touchEnabled = hello.optBoolean("touchEnabled", false);
        if (hostId.isEmpty() || hostId.length() > 128) {
            throw new IOException("The host did not provide a valid pairing identity");
        }
        if (hostName.isEmpty()) {
            hostName = "Windows PC";
        } else if (hostName.length() > 80) {
            hostName = hostName.substring(0, 80);
        }
        if (!purpose.equals("pair") && !purpose.equals("stream")) {
            throw new IOException("Unsupported connection purpose: " + purpose);
        }

        PairingManager.Authentication authentication =
            pairingManager.authenticate(
                hostId,
                pairingToken,
                purpose.equals("stream")
            );
        if (authentication.authorized) {
            if (purpose.equals("pair")) {
                writePairingResult(
                    true,
                    "",
                    authentication.rememberedHost,
                    true,
                    ""
                );
            } else {
                authorizeStream();
            }
            return;
        }

        pairingRequest = pairingManager.createRequest(hostId, hostName);
        listener.onPairingRequested(pairingRequest);
        JSONObject required = new JSONObject()
            .put("requestId", pairingRequest.requestId)
            .put("code", pairingRequest.code)
            .put("deviceId", pairingManager.getDeviceId())
            .put("deviceName", pairingManager.getDeviceName())
            .put("expiresInSeconds", pairingRequest.expiresInSeconds);
        writeJson(Protocol.PAIRING_REQUIRED, required);
    }

    private void handlePairingConfirm(JSONObject confirm) throws Exception {
        PairingManager.PairingRequest request = pairingRequest;
        if (request == null) {
            throw new IOException("No pairing request is active");
        }
        String requestId = confirm.optString("requestId", "");
        String code = confirm.optString("code", "");
        windowsRememberDevice = confirm.optBoolean("rememberDevice", false);
        if (!request.requestId.equals(requestId) || !request.code.equals(code)) {
            request.cancel();
            listener.onPairingFinished(request);
            pairingRequest = null;
            writePairingResult(
                false,
                "",
                false,
                windowsRememberDevice,
                "The pairing code is incorrect."
            );
            return;
        }

        PairingManager.Approval approval;
        try {
            approval = request.awaitApproval();
        } catch (Exception error) {
            if (error instanceof InterruptedException) {
                Thread.currentThread().interrupt();
            }
            listener.onPairingFinished(request);
            pairingRequest = null;
            writePairingResult(
                false,
                "",
                false,
                windowsRememberDevice,
                "Pairing confirmation on the Android device timed out."
            );
            return;
        }

        listener.onPairingFinished(request);
        pairingRequest = null;
        if (!approval.approved) {
            writePairingResult(
                false,
                "",
                false,
                windowsRememberDevice,
                "The Android device declined the pairing request."
            );
            return;
        }

        PairingManager.PairingGrant grant =
            pairingManager.authorize(request, approval.rememberHost);
        writePairingResult(
            true,
            grant.token,
            grant.rememberedHost,
            windowsRememberDevice,
            ""
        );
        if (purpose.equals("stream")) {
            authorizeStream();
        }
    }

    private void authorizeStream() throws IOException {
        streamAuthorized = true;
        listener.onStreamAuthorized(hostName);
        writer.write(
            Protocol.CAPABILITIES,
            0,
            capabilities.toString().getBytes(StandardCharsets.UTF_8)
        );
        touchSender.setEnabled(touchEnabled);
    }

    private void writePairingResult(
        boolean approved,
        String token,
        boolean rememberedHost,
        boolean rememberDevice,
        String reason
    ) throws Exception {
        JSONObject result = new JSONObject()
            .put("approved", approved)
            .put("pairingToken", token)
            .put("deviceId", pairingManager.getDeviceId())
            .put("deviceName", pairingManager.getDeviceName())
            .put("rememberedHost", rememberedHost)
            .put("rememberDevice", rememberDevice)
            .put("reason", reason);
        writeJson(Protocol.PAIRING_RESULT, result);
    }

    private void writeJson(short type, JSONObject value) throws IOException {
        writer.write(
            type,
            0,
            value.toString().getBytes(StandardCharsets.UTF_8)
        );
    }

    private static JSONObject jsonPayload(Packet packet) throws Exception {
        return new JSONObject(
            new String(
                packet.payload,
                0,
                packet.payloadLength,
                StandardCharsets.UTF_8
            )
        );
    }

    private void requireStreamAuthorization() throws IOException {
        if (!streamAuthorized) {
            throw new IOException(
                "The Windows computer has not completed ScreenBridge pairing"
            );
        }
    }

    @Override
    public synchronized void close() {
        if (closed) {
            return;
        }
        closed = true;
        touchSender.close();

        PairingManager.PairingRequest request = pairingRequest;
        pairingRequest = null;
        if (request != null) {
            request.cancel();
            listener.onPairingFinished(request);
        }

        synchronized (decoderGate) {
            if (decoder != null) {
                decoder.close();
                decoder = null;
            }
        }
        try {
            input.close();
        } catch (IOException ignored) {
        }
        try {
            output.close();
        } catch (IOException ignored) {
        }
        try {
            transport.close();
        } catch (IOException ignored) {
        }
        listener.onSessionClosed();
    }
}
