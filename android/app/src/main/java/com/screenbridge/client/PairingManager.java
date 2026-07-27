package com.screenbridge.client;

import android.content.Context;
import android.content.SharedPreferences;
import android.os.Build;
import android.util.Base64;

import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.util.Locale;
import java.util.UUID;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.TimeoutException;

public final class PairingManager {
    private static final String PREFERENCES_NAME = "screenbridge_pairing";
    private static final String DEVICE_ID_KEY = "device_id";
    private static final int TOKEN_BYTES = 32;
    private static final long PAIRING_TIMEOUT_SECONDS = 120;

    private final SharedPreferences preferences;
    private final SecureRandom random = new SecureRandom();
    private final ConcurrentHashMap<String, String> sessionTokens =
        new ConcurrentHashMap<>();
    private final String deviceId;
    private final String deviceName;

    public PairingManager(Context context) {
        preferences = context.getSharedPreferences(
            PREFERENCES_NAME,
            Context.MODE_PRIVATE
        );
        String existingDeviceId = preferences.getString(DEVICE_ID_KEY, "");
        if (existingDeviceId == null || existingDeviceId.isEmpty()) {
            existingDeviceId = UUID.randomUUID().toString();
            preferences.edit().putString(DEVICE_ID_KEY, existingDeviceId).apply();
        }
        deviceId = existingDeviceId;
        deviceName = (Build.MANUFACTURER + " " + Build.MODEL).trim();
    }

    public String getDeviceId() {
        return deviceId;
    }

    public String getDeviceName() {
        return deviceName;
    }

    public Authentication authenticate(
        String hostId,
        String token,
        boolean consumeSessionToken
    ) {
        if (token == null || token.isEmpty()) {
            return Authentication.denied();
        }

        String persistentToken = preferences.getString(tokenKey(hostId), "");
        if (tokensEqual(token, persistentToken)) {
            sessionTokens.put(hostId, token);
            return new Authentication(true, true, token);
        }

        String sessionToken = sessionTokens.get(hostId);
        if (tokensEqual(token, sessionToken)) {
            if (consumeSessionToken) {
                sessionTokens.remove(hostId, sessionToken);
            }
            return new Authentication(true, false, token);
        }
        return Authentication.denied();
    }

    public Authentication authenticateNetwork(
        String hostId,
        byte[] hostNonce,
        byte[] proof,
        boolean consumeSessionToken
    ) throws GeneralSecurityException {
        String persistentToken = preferences.getString(
            tokenKey(hostId),
            ""
        );
        if (verifyNetworkProof(
                persistentToken,
                hostId,
                hostNonce,
                proof)) {
            sessionTokens.put(hostId, persistentToken);
            return new Authentication(
                true,
                true,
                persistentToken
            );
        }

        String sessionToken = sessionTokens.get(hostId);
        if (verifyNetworkProof(
                sessionToken,
                hostId,
                hostNonce,
                proof)) {
            if (consumeSessionToken) {
                sessionTokens.remove(hostId, sessionToken);
            }
            return new Authentication(
                true,
                false,
                sessionToken
            );
        }
        return Authentication.denied();
    }

    public PairingRequest createRequest(String hostId, String hostName) {
        String requestId = UUID.randomUUID().toString();
        String code = String.format(
            Locale.US,
            "%06d",
            random.nextInt(1_000_000)
        );
        return new PairingRequest(
            requestId,
            code,
            hostId,
            hostName,
            PAIRING_TIMEOUT_SECONDS
        );
    }

    public PairingRequest createSecureRequest(
        String hostId,
        String hostName,
        String code
    ) {
        return new PairingRequest(
            UUID.randomUUID().toString(),
            code,
            hostId,
            hostName,
            PAIRING_TIMEOUT_SECONDS
        );
    }

    public PairingGrant authorize(
        PairingRequest request,
        boolean rememberHost
    ) {
        byte[] bytes = new byte[TOKEN_BYTES];
        random.nextBytes(bytes);
        String token = Base64.encodeToString(bytes, Base64.NO_WRAP);
        sessionTokens.put(request.hostId, token);

        if (rememberHost) {
            preferences.edit()
                .putString(tokenKey(request.hostId), token)
                .putString(nameKey(request.hostId), request.hostName)
                .apply();
        } else {
            preferences.edit()
                .remove(tokenKey(request.hostId))
                .remove(nameKey(request.hostId))
                .apply();
        }
        return new PairingGrant(token, rememberHost);
    }

    private static String tokenKey(String hostId) {
        return "trusted_host." + hostId + ".token";
    }

    private static String nameKey(String hostId) {
        return "trusted_host." + hostId + ".name";
    }

    private static boolean tokensEqual(String left, String right) {
        if (left == null || right == null || left.isEmpty() || right.isEmpty()) {
            return false;
        }
        return MessageDigest.isEqual(
            left.getBytes(StandardCharsets.UTF_8),
            right.getBytes(StandardCharsets.UTF_8)
        );
    }

    private static boolean verifyNetworkProof(
        String token,
        String hostId,
        byte[] hostNonce,
        byte[] proof
    ) throws GeneralSecurityException {
        if (token == null
            || token.isEmpty()
            || hostNonce == null
            || hostNonce.length != NetworkSecurity.NONCE_SIZE
            || proof == null) {
            return false;
        }
        try {
            byte[] tokenBytes =
                NetworkSecurity.decodePairingToken(token);
            byte[] expected = NetworkSecurity.computeHostProof(
                tokenBytes,
                hostId,
                hostNonce
            );
            return NetworkSecurity.fixedTimeEquals(expected, proof);
        } catch (GeneralSecurityException error) {
            return false;
        }
    }

    public static final class PairingRequest {
        public final String requestId;
        public final String code;
        public final String hostId;
        public final String hostName;
        public final long expiresInSeconds;

        private final CompletableFuture<Approval> approval =
            new CompletableFuture<>();

        private PairingRequest(
            String requestId,
            String code,
            String hostId,
            String hostName,
            long expiresInSeconds
        ) {
            this.requestId = requestId;
            this.code = code;
            this.hostId = hostId;
            this.hostName = hostName;
            this.expiresInSeconds = expiresInSeconds;
        }

        public void approve(boolean rememberHost) {
            approval.complete(new Approval(true, rememberHost));
        }

        public void reject() {
            approval.complete(new Approval(false, false));
        }

        public void cancel() {
            approval.cancel(false);
        }

        public Approval awaitApproval() throws Exception {
            try {
                return approval.get(expiresInSeconds, TimeUnit.SECONDS);
            } catch (TimeoutException timeout) {
                throw new TimeoutException("Pairing confirmation expired");
            }
        }
    }

    public static final class Authentication {
        public final boolean authorized;
        public final boolean rememberedHost;
        public final String token;

        private Authentication(
            boolean authorized,
            boolean rememberedHost,
            String token
        ) {
            this.authorized = authorized;
            this.rememberedHost = rememberedHost;
            this.token = token;
        }

        private static Authentication denied() {
            return new Authentication(false, false, "");
        }
    }

    public static final class Approval {
        public final boolean approved;
        public final boolean rememberHost;

        private Approval(boolean approved, boolean rememberHost) {
            this.approved = approved;
            this.rememberHost = rememberHost;
        }
    }

    public static final class PairingGrant {
        public final String token;
        public final boolean rememberedHost;

        private PairingGrant(String token, boolean rememberedHost) {
            this.token = token;
            this.rememberedHost = rememberedHost;
        }
    }
}
