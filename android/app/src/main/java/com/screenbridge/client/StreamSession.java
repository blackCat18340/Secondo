package com.screenbridge.client;

import android.content.Context;
import android.view.MotionEvent;
import android.view.Surface;

import com.screenbridge.client.protocol.Packet;
import com.screenbridge.client.protocol.PacketReader;
import com.screenbridge.client.protocol.PacketWriter;
import com.screenbridge.client.protocol.Protocol;

import org.json.JSONObject;

import java.io.Closeable;
import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.InetAddress;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.security.KeyPair;
import java.util.Arrays;

public final class StreamSession implements AutoCloseable {
    public interface Listener {
        void onPairingRequested(PairingManager.PairingRequest request);
        void onPairingFinished(PairingManager.PairingRequest request);
        void onStreamAuthorized(String hostName);
        void onTouchpadAuthorized(
            String hostName,
            TouchpadConfiguration configuration
        );
        void onTouchpadFeedback(byte feedback);
        void onMediaPanelAuthorized(String hostName, String panelName);
        /**
         * The whole composition, bottom layer first. Paths line up with
         * layout.layers by index.
         */
        void onMediaReady(
            MediaPanelStore.Layout layout,
            java.util.List<String> paths
        );
        void onMediaMetrics(JSONObject values);
        void onVirtualDeckAuthorized(String hostName, String deckName);
        /** Key image paths by asset id; empty when the deck uses glyphs. */
        void onVirtualDeckReady(
            VirtualDeckLayout layout,
            java.util.Map<String, String> images
        );
        /** Real system state for one key; empty strings leave a field alone. */
        void onVirtualDeckState(StreamSession origin, JSONObject state);
        void onVideoConfigured(int width, int height, int fps);
        String onUpdatePackage(byte[] packageData, int packageLength);
        void onSessionClosed(StreamSession closedSession);
    }

    private final JSONObject capabilities;
    private final InputStream input;
    private final OutputStream output;
    private final Closeable transport;
    private final PairingManager pairingManager;
    private final Listener listener;
    private final PacketWriter writer;
    private final PacketReader reader;
    private final TouchSender touchSender;
    private final TouchpadContactSender touchpadContactSender;
    private final VirtualDeckEventSender virtualDeckEventSender;
    private final VirtualDeckStateOrder deckStateOrder = new VirtualDeckStateOrder();
    private final Context context;
    private final MediaPanelStore mediaPanelStore;
    private final InetAddress networkPeer;
    private final Thread readerThread;
    private final Object decoderGate = new Object();
    private final long appVsyncOffsetNanos;

    private volatile boolean closed;
    private volatile boolean streamAuthorized;
    private volatile boolean updateAuthorized;
    private boolean helloReceived;
    private boolean touchEnabled;
    private boolean windowsRememberDevice;
    private String purpose = "";
    private String hostName = "";
    private String requestedDeckName = "Virtual Deck";
    private TouchpadConfiguration touchpadConfiguration =
        TouchpadConfiguration.defaults();
    private VirtualDeckLayout pendingDeck;
    private int pendingAssetIndex;
    private MediaPanelStore.Layout requestedMedia;
    private MediaPanelStore.Layout configuredMedia;
    private int pendingLayerIndex;
    private boolean mediaActive;
    private PairingManager.PairingRequest pairingRequest;
    private byte[] pairingTranscript;
    private NetworkSecurity.PairingKeys networkPairingKeys;
    private NetworkSecurity.SessionKeys networkSessionKeys;
    private byte[] networkDeviceNonce;
    private byte[] networkDeviceProof;
    private Surface surface;
    private JSONObject pendingVideoConfig;
    private VideoDecoder decoder;
    private NetworkVideoReceiver networkVideoReceiver;

    public StreamSession(
        InputStream input,
        OutputStream output,
        Closeable transport,
        JSONObject capabilities,
        PairingManager pairingManager,
        Listener listener,
        long appVsyncOffsetNanos,
        Context context,
        InetAddress networkPeer
    ) throws IOException {
        this.capabilities = capabilities;
        this.input = input;
        this.output = output;
        this.transport = transport;
        this.pairingManager = pairingManager;
        this.listener = listener;
        this.appVsyncOffsetNanos = appVsyncOffsetNanos;
        this.context = context;
        this.networkPeer = networkPeer;
        writer = new PacketWriter(output);
        reader = new PacketReader(input);
        touchSender = new TouchSender(writer, this::close);
        touchpadContactSender =
            new TouchpadContactSender(context, writer, this::close);
        virtualDeckEventSender =
            new VirtualDeckEventSender(writer, this::close);
        mediaPanelStore = context == null
            ? null
            : new MediaPanelStore(context);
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

    public boolean sendTouchpadContactEvent(
        MotionEvent event,
        int viewWidth,
        int viewHeight
    ) {
        return streamAuthorized
            && purpose.equals("touchpad")
            && touchpadContactSender.send(
                event,
                viewWidth,
                viewHeight);
    }

    public void cancelTouchpad() {
        if (streamAuthorized && purpose.equals("touchpad")) {
            touchpadContactSender.cancel();
        }
    }

    private void readLoop() {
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
                if (networkVideoReceiver != null) {
                    networkVideoReceiver.setTargetFps(
                        config.optInt("fps", 60)
                    );
                }
                synchronized (decoderGate) {
                    pendingVideoConfig = config;
                    if (decoder != null) {
                        decoder.configure(config);
                    }
                }
                return false;

            case Protocol.VIDEO_FRAME:
                requireStreamAuthorization();
                if (networkVideoReceiver != null) {
                    throw new IOException(
                        "Network video must use the UDP data channel"
                    );
                }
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

            case Protocol.TIME_SYNC:
                requireStreamAuthorization();
                handleTimeSync(packet);
                return false;

            case Protocol.TOUCHPAD_FEEDBACK:
                handleTouchpadFeedback(packet);
                return false;

            case Protocol.SESSION_END:
                requireStreamAuthorization();
                if (packet.payloadLength != 0) {
                    throw new IOException("Invalid session-end packet");
                }
                close();
                return false;

            case Protocol.MEDIA_CONFIG:
                handleMediaConfig(jsonPayload(packet));
                return false;

            case Protocol.MEDIA_CHUNK:
                handleMediaChunk(packet);
                return false;

            case Protocol.MEDIA_COMMIT:
                handleMediaCommit(packet);
                return false;

            case Protocol.MEDIA_METRICS:
                handleMediaMetrics(jsonPayload(packet));
                return false;

            case Protocol.VIRTUAL_DECK_CONFIG:
                handleVirtualDeckConfig(jsonPayload(packet));
                return false;

            case Protocol.VIRTUAL_DECK_STATE:
                handleVirtualDeckState(jsonPayload(packet));
                return false;

            case Protocol.UPDATE_PACKAGE:
                handleUpdatePackage(packet);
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
        touchpadConfiguration = TouchpadConfiguration.from(
            hello.optJSONObject("touchpad")
        );
        requestedMedia = purpose.equals("media")
            ? MediaPanelStore.Layout.from(hello.optJSONObject("media"))
            : null;
        if (purpose.equals("deck")) {
            JSONObject deck = hello.optJSONObject("deck");
            requestedDeckName = deck == null
                ? "Virtual Deck"
                : deck.optString("name", "Virtual Deck").trim();
            if (requestedDeckName.isEmpty()) {
                requestedDeckName = "Virtual Deck";
            } else if (requestedDeckName.length() > 80) {
                requestedDeckName = requestedDeckName.substring(0, 80);
            }
        }
        if (hostId.isEmpty() || hostId.length() > 128) {
            throw new IOException("The host did not provide a valid pairing identity");
        }
        if (hostName.isEmpty()) {
            hostName = "Windows PC";
        } else if (hostName.length() > 80) {
            hostName = hostName.substring(0, 80);
        }
        if (!purpose.equals("pair")
            && !purpose.equals("stream")
            && !purpose.equals("touchpad")
            && !purpose.equals("media")
            && !purpose.equals("deck")
            && !purpose.equals("update")) {
            throw new IOException("Unsupported connection purpose: " + purpose);
        }

        if (networkPeer != null) {
            handleNetworkHello(hello, hostId);
            return;
        }
        if (purpose.equals("update")) {
            throw new IOException(
                "App updates are available only over secure Wi-Fi"
            );
        }

        PairingManager.Authentication authentication =
            pairingManager.authenticate(
                hostId,
                pairingToken,
                isInteractivePurpose()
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

    public boolean isClosed() {
        return closed;
    }

    public boolean isStreaming() {
        return !closed
            && streamAuthorized
            && isInteractivePurpose();
    }

    private void handleNetworkHello(
        JSONObject hello,
        String hostId
    ) throws Exception {
        String security = hello.optString("security", "");
        String expectedSecurity = purpose.equals("pair")
            ? NetworkSecurity.PAIRING_SCHEME
            : NetworkSecurity.SESSION_SCHEME;
        if (!expectedSecurity.equals(security)) {
            throw new IOException(
                "The Windows host does not support secure network transport"
            );
        }

        byte[] hostNonce = requiredBase64(
            hello,
            "hostNonce",
            NetworkSecurity.NONCE_SIZE
        );
        byte[] authProof = optionalBase64(hello, "authProof");
        PairingManager.Authentication authentication =
            pairingManager.authenticateNetwork(
                hostId,
                hostNonce,
                authProof,
                isInteractivePurpose()
            );
        if (authentication.authorized) {
            byte[] token = NetworkSecurity.decodePairingToken(
                authentication.token
            );
            byte[] deviceNonce = NetworkSecurity.createNonce();
            byte[] deviceProof = NetworkSecurity.computeDeviceProof(
                token,
                hostId,
                pairingManager.getDeviceId(),
                hostNonce,
                deviceNonce
            );
            if (purpose.equals("pair")) {
                writeAuthenticatedPairingResult(
                    authentication.rememberedHost,
                    deviceNonce,
                    deviceProof
                );
            } else {
                networkDeviceNonce = deviceNonce;
                networkDeviceProof = deviceProof;
                networkSessionKeys =
                    NetworkSecurity.deriveSessionKeys(
                        token,
                        hostId,
                        pairingManager.getDeviceId(),
                        hostNonce,
                        deviceNonce
                    );
                if (isInteractivePurpose()) {
                    authorizeStream();
                } else {
                    authorizeUpdate();
                }
            }
            Arrays.fill(token, (byte) 0);
            return;
        }

        if (!purpose.equals("pair")) {
            JSONObject required = new JSONObject()
                .put("deviceId", pairingManager.getDeviceId())
                .put("deviceName", pairingManager.getDeviceName())
                .put(
                    "reason",
                    "Secure ScreenBridge pairing is required."
                );
            writeJson(Protocol.PAIRING_REQUIRED, required);
            return;
        }

        byte[] hostPublicKey = requiredBase64(
            hello,
            "hostPublicKey",
            0
        );
        KeyPair deviceKey = NetworkSecurity.createEphemeralKeyPair();
        byte[] devicePublicKey =
            deviceKey.getPublic().getEncoded();
        byte[] deviceNonce = NetworkSecurity.createNonce();
        byte[] sharedSecret = NetworkSecurity.deriveSharedSecret(
            deviceKey.getPrivate(),
            hostPublicKey
        );
        pairingTranscript = NetworkSecurity.buildPairingTranscript(
            hostId,
            pairingManager.getDeviceId(),
            hostNonce,
            hostPublicKey,
            deviceNonce,
            devicePublicKey
        );
        networkPairingKeys =
            NetworkSecurity.derivePairingKeys(
                sharedSecret,
                pairingTranscript
            );
        Arrays.fill(sharedSecret, (byte) 0);
        String code = NetworkSecurity.computePairingCode(
            networkPairingKeys.codeKey,
            pairingTranscript
        );
        pairingRequest = pairingManager.createSecureRequest(
            hostId,
            hostName,
            code
        );
        listener.onPairingRequested(pairingRequest);
        JSONObject required = new JSONObject()
            .put("requestId", pairingRequest.requestId)
            .put("code", code)
            .put("deviceId", pairingManager.getDeviceId())
            .put("deviceName", pairingManager.getDeviceName())
            .put(
                "expiresInSeconds",
                pairingRequest.expiresInSeconds
            )
            .put("security", NetworkSecurity.PAIRING_SCHEME)
            .put(
                "deviceNonce",
                NetworkSecurity.base64(deviceNonce)
            )
            .put(
                "devicePublicKey",
                NetworkSecurity.base64(devicePublicKey)
            );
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
        boolean validConfirmation =
            request.requestId.equals(requestId)
                && request.code.equals(code);
        if (validConfirmation && networkPairingKeys != null) {
            byte[] proof = optionalBase64(
                confirm,
                "confirmationProof"
            );
            byte[] expected =
                NetworkSecurity.computePairingConfirmation(
                    networkPairingKeys.confirmationKey,
                    pairingTranscript
                );
            validConfirmation =
                NetworkSecurity.fixedTimeEquals(expected, proof);
        }
        if (!validConfirmation) {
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
        if (networkPairingKeys != null) {
            writeSecurePairingGrant(grant);
        } else {
            writePairingResult(
                true,
                grant.token,
                grant.rememberedHost,
                windowsRememberDevice,
                ""
            );
        }
        if (isInteractivePurpose()) {
            authorizeStream();
        }
    }

    private void handleTouchpadFeedback(Packet packet) throws IOException {
        requireStreamAuthorization();
        if (!purpose.equals("touchpad")
            || packet.payloadLength != 1
            || packet.payload[0] < 1
            || packet.payload[0] > 3) {
            throw new IOException("Invalid touchpad feedback packet");
        }
        listener.onTouchpadFeedback(packet.payload[0]);
    }

    private void authorizeStream() throws IOException {
        streamAuthorized = true;
        if (purpose.equals("touchpad")) {
            listener.onTouchpadAuthorized(
                hostName,
                touchpadConfiguration
            );
        } else if (purpose.equals("media")) {
            if (mediaPanelStore == null || requestedMedia == null) {
                throw new IOException(
                    "Media panel storage is unavailable"
                );
            }
            listener.onMediaPanelAuthorized(
                hostName,
                requestedMedia.name
            );
        } else if (purpose.equals("deck")) {
            listener.onVirtualDeckAuthorized(hostName, requestedDeckName);
        } else {
            listener.onStreamAuthorized(hostName);
        }
        JSONObject sessionCapabilities;
        try {
            sessionCapabilities = new JSONObject(capabilities.toString());
            if (purpose.equals("media")) {
                sessionCapabilities.put(
                    "mediaProtocol",
                    MediaPanelStore.PROTOCOL_VERSION
                );
            }
            if (purpose.equals("media") || purpose.equals("deck")) {
                sessionCapabilities.put(
                    "mediaCachedHashes",
                    new org.json.JSONArray(mediaPanelStore.cachedHashes())
                );
            }
            if (purpose.equals("deck")) {
                sessionCapabilities.put("virtualDeckColorPicker", true);
                sessionCapabilities.put("virtualDeckTrackList", true);
                sessionCapabilities.put(
                    "virtualDeckProtocol",
                    VirtualDeckLayout.PROTOCOL_VERSION
                );
            }
            if (networkPeer != null) {
                if (networkSessionKeys == null
                    || networkDeviceNonce == null
                    || networkDeviceProof == null) {
                    throw new IOException(
                        "Secure network authorization is incomplete"
                    );
                }
                sessionCapabilities.put(
                    "security",
                    NetworkSecurity.SESSION_SCHEME
                );
                sessionCapabilities.put(
                    "deviceId",
                    pairingManager.getDeviceId()
                );
                sessionCapabilities.put(
                    "deviceName",
                    pairingManager.getDeviceName()
                );
                sessionCapabilities.put(
                    "deviceNonce",
                    NetworkSecurity.base64(networkDeviceNonce)
                );
                sessionCapabilities.put(
                    "deviceProof",
                    NetworkSecurity.base64(networkDeviceProof)
                );
                if (purpose.equals("stream")) {
                    NetworkVideoReceiver receiver =
                        ensureNetworkVideoReceiver();
                    sessionCapabilities.put(
                        "videoTransport",
                        "udp"
                    );
                    sessionCapabilities.put(
                        "videoPort",
                        receiver.getPort()
                    );
                    sessionCapabilities.put(
                        "videoSession",
                        receiver.getSessionId()
                    );
                    sessionCapabilities.put(
                        "videoDatagramSize",
                        Protocol.NETWORK_VIDEO_DATAGRAM_SIZE
                    );
                    sessionCapabilities.put(
                        "networkVideoVersion",
                        Protocol.NETWORK_VIDEO_VERSION
                    );
                    sessionCapabilities.put(
                        "networkFec",
                        "reed-solomon"
                    );
                }
            }
        } catch (Exception error) {
            throw new IOException(
                "Unable to prepare receiver capabilities",
                error
            );
        }
        writer.write(
            Protocol.CAPABILITIES,
            0,
            sessionCapabilities
                .toString()
                .getBytes(StandardCharsets.UTF_8)
        );
        if (networkPeer != null) {
            if (networkVideoReceiver != null) {
                networkVideoReceiver.configureSecurity(
                    networkSessionKeys.videoKey
                );
            }
            writer.enableEncryption(
                networkSessionKeys.deviceToHostControlKey
            );
            reader.enableEncryption(
                networkSessionKeys.hostToDeviceControlKey
            );
        }
        touchSender.setEnabled(
            purpose.equals("stream") && touchEnabled
        );
        touchpadContactSender.setEnabled(
            purpose.equals("touchpad")
        );
    }

    private NetworkVideoReceiver ensureNetworkVideoReceiver()
        throws IOException {
        if (networkVideoReceiver == null) {
            if (context == null || networkPeer == null) {
                throw new IOException(
                    "The network video receiver is unavailable"
                );
            }
            networkVideoReceiver = new NetworkVideoReceiver(
                context,
                networkPeer,
                this::offerNetworkFrame,
                this::writeNetworkFeedback,
                this::close
            );
        }
        return networkVideoReceiver;
    }

    private void authorizeUpdate() throws IOException {
        updateAuthorized = true;
        if (networkSessionKeys == null
            || networkDeviceNonce == null
            || networkDeviceProof == null) {
            throw new IOException(
                "Secure network update authorization is incomplete"
            );
        }
        try {
            JSONObject response = new JSONObject()
                .put("security", NetworkSecurity.SESSION_SCHEME)
                .put("deviceId", pairingManager.getDeviceId())
                .put("deviceName", pairingManager.getDeviceName())
                .put(
                    "deviceNonce",
                    NetworkSecurity.base64(networkDeviceNonce)
                )
                .put(
                    "deviceProof",
                    NetworkSecurity.base64(networkDeviceProof)
                );
            writer.write(
                Protocol.CAPABILITIES,
                0,
                response.toString().getBytes(StandardCharsets.UTF_8)
            );
            writer.enableEncryption(
                networkSessionKeys.deviceToHostControlKey
            );
            reader.enableEncryption(
                networkSessionKeys.hostToDeviceControlKey
            );
        } catch (Exception error) {
            throw new IOException(
                "Unable to authorize the ScreenBridge network update",
                error
            );
        }
    }

    private void handleUpdatePackage(Packet packet) throws IOException {
        if (!updateAuthorized || !purpose.equals("update")) {
            throw new IOException(
                "The Windows computer has not authorized an app update"
            );
        }
        updateAuthorized = false;
        String reason = listener.onUpdatePackage(
            packet.payload,
            packet.payloadLength
        );
        boolean accepted =
            reason == null || reason.trim().isEmpty();
        boolean alreadyCurrent =
            AndroidUpdateInstaller.ALREADY_CURRENT.equals(reason);
        try {
            writeJson(
                Protocol.UPDATE_RESULT,
                new JSONObject()
                    .put("accepted", accepted)
                    .put("code", alreadyCurrent ? "up-to-date" : "")
                    .put(
                        "reason",
                        accepted
                            ? ""
                            : alreadyCurrent
                                ? "This device already has this build."
                                : reason
                    )
            );
        } catch (Exception error) {
            throw new IOException(
                "Unable to return the ScreenBridge update result",
                error
            );
        }
    }

    private boolean offerNetworkFrame(
        byte[] data,
        int length,
        long timestampUs,
        int flags,
        Runnable releaseBuffer
    ) {
        synchronized (decoderGate) {
            if (decoder == null) {
                return false;
            }
            return decoder.offerFrame(
                data,
                length,
                timestampUs,
                flags,
                releaseBuffer
            );
        }
    }

    private long decoderPresentLatencyUs() {
        synchronized (decoderGate) {
            return decoder == null ? 0L : decoder.presentLatencyUs();
        }
    }

    private long decoderDecodeLatencyUs() {
        synchronized (decoderGate) {
            return decoder == null ? 0L : decoder.decodeLatencyUs();
        }
    }

    private void writeNetworkFeedback(
        NetworkVideoReceiver.Feedback feedback
    ) {
        try {
            JSONObject value = new JSONObject()
                .put("completedFrames", feedback.completedFrames)
                .put("droppedFrames", feedback.droppedFrames)
                .put("queueDrops", feedback.queueDrops)
                .put(
                    "receivedFragments",
                    feedback.receivedFragments
                )
                .put("lostFragments", feedback.lostFragments)
                .put(
                    "recoveredFragments",
                    feedback.recoveredFragments
                )
                .put("invalidPackets", feedback.invalidPackets)
                .put("assemblyP95Us", feedback.assemblyP95Us)
                .put("jitterP95Us", feedback.jitterP95Us)
                .put(
                    "senderTimestampUs",
                    feedback.senderTimestampUs
                )
                .put(
                    "readyTimestampUs",
                    feedback.readyTimestampUs
                )
                // Everything past reassembly - decode, the output queue, and
                // the wait for a refresh - is invisible to the receiver, so
                // the decoder reports it separately.
                .put("presentLatencyUs", decoderPresentLatencyUs())
                .put("decodeLatencyUs", decoderDecodeLatencyUs())
                .put("requestKeyFrame", feedback.requestKeyFrame);
            writeJson(Protocol.STREAM_FEEDBACK, value);
        } catch (Exception error) {
            close();
        }
    }

    private void handleTimeSync(Packet packet) throws IOException {
        if (networkVideoReceiver == null || packet.payloadLength != 24) {
            throw new IOException("Invalid network time-sync request");
        }
        ByteBuffer request = ByteBuffer
            .wrap(packet.payload, 0, packet.payloadLength)
            .order(ByteOrder.LITTLE_ENDIAN);
        long hostSendTimestampUs = request.getLong();
        long receiverArrivalTimestampUs =
            System.nanoTime() / 1_000L;
        ByteBuffer response = ByteBuffer
            .allocate(24)
            .order(ByteOrder.LITTLE_ENDIAN);
        response.putLong(hostSendTimestampUs);
        response.putLong(receiverArrivalTimestampUs);
        response.putLong(System.nanoTime() / 1_000L);
        writer.write(Protocol.TIME_SYNC, 0, response.array());
    }

    private void writeAuthenticatedPairingResult(
        boolean rememberedHost,
        byte[] deviceNonce,
        byte[] deviceProof
    ) throws Exception {
        JSONObject result = new JSONObject()
            .put("approved", true)
            .put("pairingToken", "")
            .put("deviceId", pairingManager.getDeviceId())
            .put("deviceName", pairingManager.getDeviceName())
            .put("rememberedHost", rememberedHost)
            .put("rememberDevice", true)
            .put("reason", "")
            .put("security", NetworkSecurity.PAIRING_SCHEME)
            .put(
                "deviceNonce",
                NetworkSecurity.base64(deviceNonce)
            )
            .put(
                "deviceProof",
                NetworkSecurity.base64(deviceProof)
            );
        writeJson(Protocol.PAIRING_RESULT, result);
    }

    private void writeSecurePairingGrant(
        PairingManager.PairingGrant grant
    ) throws Exception {
        byte[] token = NetworkSecurity.decodePairingToken(grant.token);
        byte[] nonce = NetworkSecurity.createGcmNonce();
        try {
            byte[] encryptedToken =
                NetworkSecurity.encryptPairingToken(
                    networkPairingKeys.tokenKey,
                    nonce,
                    pairingTranscript,
                    token
                );
            byte[] resultProof =
                NetworkSecurity.computePairingResultProof(
                    networkPairingKeys.resultKey,
                    pairingTranscript,
                    nonce,
                    encryptedToken
                );
            JSONObject result = new JSONObject()
                .put("approved", true)
                .put("pairingToken", "")
                .put("deviceId", pairingManager.getDeviceId())
                .put("deviceName", pairingManager.getDeviceName())
                .put("rememberedHost", grant.rememberedHost)
                .put("rememberDevice", windowsRememberDevice)
                .put("reason", "")
                .put("security", NetworkSecurity.PAIRING_SCHEME)
                .put(
                    "tokenNonce",
                    NetworkSecurity.base64(nonce)
                )
                .put(
                    "encryptedPairingToken",
                    NetworkSecurity.base64(encryptedToken)
                )
                .put(
                    "resultProof",
                    NetworkSecurity.base64(resultProof)
                );
            writeJson(Protocol.PAIRING_RESULT, result);
        } finally {
            Arrays.fill(token, (byte) 0);
        }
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

    private static byte[] requiredBase64(
        JSONObject value,
        String name,
        int expectedLength
    ) throws Exception {
        byte[] decoded = optionalBase64(value, name);
        if ((expectedLength > 0 && decoded.length != expectedLength)
            || (expectedLength == 0
                && (decoded.length < 32 || decoded.length > 512))) {
            throw new IOException(
                "Invalid secure network field: " + name
            );
        }
        return decoded;
    }

    private static byte[] optionalBase64(
        JSONObject value,
        String name
    ) throws Exception {
        String encoded = value.optString(name, "");
        if (encoded.isEmpty()) {
            return new byte[0];
        }
        return NetworkSecurity.fromBase64(encoded);
    }

    private void requireStreamAuthorization() throws IOException {
        if (!streamAuthorized) {
            throw new IOException(
                "The Windows computer has not completed ScreenBridge pairing"
            );
        }
    }

    private boolean isInteractivePurpose() {
        return purpose.equals("stream")
            || purpose.equals("touchpad")
            || purpose.equals("media")
            || purpose.equals("deck");
    }

    public void sendVirtualDeckAction(
        String buttonId,
        String event,
        boolean active
    ) {
        if (!streamAuthorized
            || !purpose.equals("deck")
            || buttonId == null
            || buttonId.isEmpty()
            || buttonId.length() > 80) {
            return;
        }
        virtualDeckEventSender.send(buttonId, event, active);
    }

    /** Where a knob or fader was dragged to, 0 to 100. */
    public void sendVirtualDeckLevel(String buttonId, int level) {
        if (!streamAuthorized
            || !purpose.equals("deck")
            || buttonId == null
            || buttonId.isEmpty()
            || buttonId.length() > 80) {
            return;
        }
        virtualDeckEventSender.sendLevel(buttonId, level);
    }

    public void sendVirtualDeckColor(String buttonId, String color) {
        if (!streamAuthorized || !purpose.equals("deck")
            || buttonId == null || buttonId.isEmpty() || buttonId.length() > 80
            || color == null || !color.matches("#[0-9a-fA-F]{6}")) return;
        virtualDeckEventSender.sendColor(buttonId, color);
    }

    public void sendVirtualDeckTrack(String buttonId, String trackId) {
        if (!streamAuthorized || !purpose.equals("deck") || buttonId == null || buttonId.isEmpty()
            || buttonId.length() > 80 || trackId == null || trackId.isEmpty() || trackId.length() > 80) return;
        virtualDeckEventSender.sendTrack(buttonId, trackId);
    }

    private void handleVirtualDeckConfig(JSONObject value)
        throws IOException {
        requireStreamAuthorization();
        if (!purpose.equals("deck")) {
            throw new IOException("Virtual Deck mode is not active");
        }
        try {
            VirtualDeckLayout layout = VirtualDeckLayout.from(value);
            if (mediaPanelStore == null) {
                throw new IOException("The key image cache is unavailable");
            }
            // Key images follow the config in declared order, each ending in
            // its own commit; cached ones are skipped by both sides. The deck
            // only activates once every image is on disk.
            pendingDeck = layout;
            pendingAssetIndex = 0;
            beginNextDeckAsset();
        } catch (IOException error) {
            sendVirtualDeckResult(false, error.getMessage());
            throw error;
        } catch (Exception error) {
            sendVirtualDeckResult(false, "Invalid Virtual Deck layout");
            throw new IOException("Unable to configure Virtual Deck", error);
        }
    }

    private void sendVirtualDeckResult(boolean accepted, String reason)
        throws IOException {
        try {
            writeJson(
                Protocol.VIRTUAL_DECK_RESULT,
                new JSONObject()
                    .put("accepted", accepted)
                    .put("reason", reason == null ? "" : reason)
            );
        } catch (IOException error) {
            throw error;
        } catch (Exception error) {
            throw new IOException("Unable to send Virtual Deck result", error);
        }
    }

    private void handleMediaConfig(JSONObject value) throws IOException {
        requireMediaAuthorization();
        MediaPanelStore.Layout layout = MediaPanelStore.Layout.from(value);
        if (!layout.sameAssets(requestedMedia)) {
            sendMediaResult(false, "Media configuration changed during transfer");
            throw new IOException(
                "Media configuration changed during transfer"
            );
        }
        configuredMedia = layout;
        pendingLayerIndex = 0;
        beginNextLayer();
    }

    /**
     * Walks to the next layer the host still has to send. Everything the
     * cache already holds is skipped, in the same order the host skips it.
     */
    private void beginNextLayer() throws IOException {
        while (pendingLayerIndex < configuredMedia.layers.size()) {
            MediaPanelStore.Layer layer =
                configuredMedia.layers.get(pendingLayerIndex);
            if (!mediaPanelStore.isCached(layer)) {
                mediaPanelStore.begin(layer);
                return;
            }
            pendingLayerIndex++;
        }
        activateMedia();
    }

    /**
     * Opens the next key image the host still has to send, skipping anything
     * the cache already holds, and activates the deck once none are left.
     */
    private void handleVirtualDeckState(JSONObject value) throws IOException {
        requireStreamAuthorization();
        if (!purpose.equals("deck")) {
            throw new IOException("Virtual Deck mode is not active");
        }
        String buttonId = value.optString("buttonId", "").trim();
        String profileId = value.optString("profileId", "").trim();
        if (buttonId.isEmpty() && profileId.isEmpty()) {
            throw new IOException("Invalid Virtual Deck state");
        }
        if (!deckStateOrder.accept(value.optString("stateSession", ""),
            value.optLong("sequence", 0), buttonId)) return;
        listener.onVirtualDeckState(this, value);
    }

    private void beginNextDeckAsset() throws IOException {
        while (pendingAssetIndex < pendingDeck.assets.size()) {
            VirtualDeckLayout.Asset asset =
                pendingDeck.assets.get(pendingAssetIndex);
            if (!asset.cached) {
                mediaPanelStore.beginAsset(
                    asset.mime,
                    asset.length,
                    asset.sha256
                );
                return;
            }
            if (!mediaPanelStore.isCachedAsset(asset.sha256, asset.length)) {
                throw new IOException("A declared cached key image is unavailable: " + asset.id);
            }
            pendingAssetIndex++;
        }
        activateVirtualDeck();
    }

    private void activateVirtualDeck() throws IOException {
        VirtualDeckLayout layout = pendingDeck;
        pendingDeck = null;
        java.util.Map<String, String> images = new java.util.HashMap<>();
        for (VirtualDeckLayout.Asset asset : layout.assets) {
            images.put(
                asset.id,
                mediaPanelStore
                    .cachedAssetFile(asset.sha256, asset.mime, asset.length)
                    .getAbsolutePath()
            );
        }
        sendVirtualDeckResult(true, "");
        // The UI may report its visible page immediately. Acknowledge the
        // transfer first so that event cannot overtake VirtualDeckResult.
        listener.onVirtualDeckReady(layout, images);
    }

    private void handleMediaChunk(Packet packet) throws IOException {
        if (pendingDeck != null) {
            requireStreamAuthorization();
            mediaPanelStore.append(packet.payload, packet.payloadLength);
            return;
        }
        requireMediaAuthorization();
        if (configuredMedia == null) {
            throw new IOException("Media data arrived before its configuration");
        }
        mediaPanelStore.append(packet.payload, packet.payloadLength);
    }

    private void handleMediaCommit(Packet packet) throws IOException {
        if (pendingDeck != null) {
            requireStreamAuthorization();
            if (packet.payloadLength != 0) {
                throw new IOException("Invalid key image commit packet");
            }
            try {
                mediaPanelStore.commit();
                pendingAssetIndex++;
                beginNextDeckAsset();
            } catch (IOException error) {
                pendingDeck = null;
                sendVirtualDeckResult(false, error.getMessage());
                throw error;
            }
            return;
        }
        requireMediaAuthorization();
        if (packet.payloadLength != 0 || configuredMedia == null) {
            throw new IOException("Invalid media commit packet");
        }
        try {
            mediaPanelStore.commit();
            pendingLayerIndex++;
            beginNextLayer();
        } catch (IOException error) {
            sendMediaResult(false, error.getMessage());
            throw error;
        }
    }

    private void activateMedia() throws IOException {
        java.util.List<String> paths =
            new java.util.ArrayList<>(configuredMedia.layers.size());
        for (MediaPanelStore.Layer layer : configuredMedia.layers) {
            paths.add(mediaPanelStore.cachedFile(layer).getAbsolutePath());
        }
        mediaPanelStore.prune(configuredMedia);
        listener.onMediaReady(configuredMedia, paths);
        mediaActive = true;
        sendMediaResult(true, "");
    }

    private void handleMediaMetrics(JSONObject value) throws IOException {
        requireMediaAuthorization();
        JSONObject values = value.optJSONObject("values");
        if (!mediaActive || values == null || values.length() > 64) {
            throw new IOException("Invalid media panel metrics");
        }
        listener.onMediaMetrics(values);
    }

    private void sendMediaResult(boolean accepted, String reason)
        throws IOException {
        try {
            writeJson(
                Protocol.MEDIA_RESULT,
                new JSONObject()
                    .put("accepted", accepted)
                    .put("reason", reason == null ? "" : reason)
            );
        } catch (IOException error) {
            throw error;
        } catch (Exception error) {
            throw new IOException("Unable to send the media result", error);
        }
    }

    private void requireMediaAuthorization() throws IOException {
        requireStreamAuthorization();
        if (!purpose.equals("media") || mediaPanelStore == null) {
            throw new IOException("Media panel mode is not active");
        }
    }

    @Override
    public synchronized void close() {
        if (closed) {
            return;
        }
        closed = true;
        touchSender.close();
        touchpadContactSender.close();
        virtualDeckEventSender.close();
        if (mediaPanelStore != null) {
            mediaPanelStore.close();
        }
        if (networkVideoReceiver != null) {
            networkVideoReceiver.close();
        }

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
        clearNetworkKeys();
        listener.onSessionClosed(this);
    }

    public static final class TouchpadConfiguration {
        public final boolean haptics;
        public final boolean threeFingerDrag;

        private TouchpadConfiguration(
            boolean haptics,
            boolean threeFingerDrag
        ) {
            this.haptics = haptics;
            this.threeFingerDrag = threeFingerDrag;
        }

        static TouchpadConfiguration defaults() {
            return new TouchpadConfiguration(true, false);
        }

        static TouchpadConfiguration from(JSONObject value) {
            TouchpadConfiguration defaults = defaults();
            if (value == null) {
                return defaults;
            }
            return new TouchpadConfiguration(
                value.optBoolean("haptics", defaults.haptics),
                value.optBoolean(
                    "threeFingerDrag",
                    defaults.threeFingerDrag)
            );
        }
    }

    private void clearNetworkKeys() {
        if (pairingTranscript != null) {
            Arrays.fill(pairingTranscript, (byte) 0);
        }
        if (networkPairingKeys != null) {
            Arrays.fill(networkPairingKeys.codeKey, (byte) 0);
            Arrays.fill(networkPairingKeys.confirmationKey, (byte) 0);
            Arrays.fill(networkPairingKeys.tokenKey, (byte) 0);
            Arrays.fill(networkPairingKeys.resultKey, (byte) 0);
        }
        if (networkSessionKeys != null) {
            Arrays.fill(
                networkSessionKeys.hostToDeviceControlKey,
                (byte) 0
            );
            Arrays.fill(
                networkSessionKeys.deviceToHostControlKey,
                (byte) 0
            );
            Arrays.fill(networkSessionKeys.videoKey, (byte) 0);
        }
    }
}
