package com.screenbridge.client;

import android.util.Base64;

import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.KeyFactory;
import java.security.KeyPair;
import java.security.KeyPairGenerator;
import java.security.MessageDigest;
import java.security.PrivateKey;
import java.security.SecureRandom;
import java.security.spec.ECGenParameterSpec;
import java.security.spec.X509EncodedKeySpec;
import java.util.Arrays;

import javax.crypto.Cipher;
import javax.crypto.KeyAgreement;
import javax.crypto.Mac;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.SecretKeySpec;

final class NetworkSecurity {
    static final String PAIRING_SCHEME =
        "sb-ecdh-p256-aes256-gcm-v2";
    static final String SESSION_SCHEME =
        "sb-psk-aes256-gcm-v2";
    static final int NONCE_SIZE = 32;
    static final int KEY_SIZE = 32;
    static final int GCM_NONCE_SIZE = 12;
    static final int GCM_TAG_SIZE = 16;

    private static final byte[] HOST_PROOF_LABEL =
        utf8("ScreenBridge host proof v2\n");
    private static final byte[] DEVICE_PROOF_LABEL =
        utf8("ScreenBridge device proof v2\n");
    private static final byte[] PAIRING_TRANSCRIPT_LABEL =
        utf8("ScreenBridge pairing v2\n");
    private static final byte[] SESSION_TRANSCRIPT_LABEL =
        utf8("ScreenBridge session v2\n");
    private static final SecureRandom RANDOM = new SecureRandom();

    private NetworkSecurity() {
    }

    static byte[] createNonce() {
        byte[] nonce = new byte[NONCE_SIZE];
        RANDOM.nextBytes(nonce);
        return nonce;
    }

    static byte[] createGcmNonce() {
        byte[] nonce = new byte[GCM_NONCE_SIZE];
        RANDOM.nextBytes(nonce);
        return nonce;
    }

    static KeyPair createEphemeralKeyPair()
        throws GeneralSecurityException {
        KeyPairGenerator generator = KeyPairGenerator.getInstance("EC");
        generator.initialize(new ECGenParameterSpec("secp256r1"));
        return generator.generateKeyPair();
    }

    static byte[] deriveSharedSecret(
        PrivateKey privateKey,
        byte[] encodedPeerPublicKey
    ) throws GeneralSecurityException {
        KeyFactory factory = KeyFactory.getInstance("EC");
        KeyAgreement agreement = KeyAgreement.getInstance("ECDH");
        agreement.init(privateKey);
        agreement.doPhase(
            factory.generatePublic(
                new X509EncodedKeySpec(encodedPeerPublicKey)
            ),
            true
        );
        return agreement.generateSecret();
    }

    static byte[] decodePairingToken(String token)
        throws GeneralSecurityException {
        byte[] decoded;
        try {
            decoded = Base64.decode(token, Base64.NO_WRAP);
        } catch (IllegalArgumentException error) {
            throw new GeneralSecurityException(
                "The pairing token is not valid Base64",
                error
            );
        }
        if (decoded.length != KEY_SIZE) {
            throw new GeneralSecurityException(
                "The pairing token has an invalid length"
            );
        }
        return decoded;
    }

    static byte[] computeHostProof(
        byte[] pairingToken,
        String hostId,
        byte[] hostNonce
    ) throws GeneralSecurityException {
        return hmac(
            pairingToken,
            join(
                HOST_PROOF_LABEL,
                utf8Line(hostId),
                utf8Line(base64(hostNonce))
            )
        );
    }

    static byte[] computeDeviceProof(
        byte[] pairingToken,
        String hostId,
        String deviceId,
        byte[] hostNonce,
        byte[] deviceNonce
    ) throws GeneralSecurityException {
        byte[] transcript = buildSessionTranscript(
            hostId,
            deviceId,
            hostNonce,
            deviceNonce
        );
        return hmac(
            pairingToken,
            join(DEVICE_PROOF_LABEL, transcript)
        );
    }

    static SessionKeys deriveSessionKeys(
        byte[] pairingToken,
        String hostId,
        String deviceId,
        byte[] hostNonce,
        byte[] deviceNonce
    ) throws GeneralSecurityException {
        byte[] transcript = buildSessionTranscript(
            hostId,
            deviceId,
            hostNonce,
            deviceNonce
        );
        byte[] salt = sha256(transcript);
        byte[] pseudoRandomKey = hmac(salt, pairingToken);
        try {
            return new SessionKeys(
                hkdfExpand(
                    pseudoRandomKey,
                    "ScreenBridge host to device control v2",
                    KEY_SIZE
                ),
                hkdfExpand(
                    pseudoRandomKey,
                    "ScreenBridge device to host control v2",
                    KEY_SIZE
                ),
                hkdfExpand(
                    pseudoRandomKey,
                    "ScreenBridge video v2",
                    KEY_SIZE
                )
            );
        } finally {
            Arrays.fill(pseudoRandomKey, (byte) 0);
        }
    }

    static byte[] buildPairingTranscript(
        String hostId,
        String deviceId,
        byte[] hostNonce,
        byte[] hostPublicKey,
        byte[] deviceNonce,
        byte[] devicePublicKey
    ) {
        return join(
            PAIRING_TRANSCRIPT_LABEL,
            utf8Line(hostId),
            utf8Line(deviceId),
            utf8Line(base64(hostNonce)),
            utf8Line(base64(hostPublicKey)),
            utf8Line(base64(deviceNonce)),
            utf8(base64(devicePublicKey))
        );
    }

    static PairingKeys derivePairingKeys(
        byte[] sharedSecret,
        byte[] transcript
    ) throws GeneralSecurityException {
        byte[] salt = sha256(transcript);
        byte[] pseudoRandomKey = hmac(salt, sharedSecret);
        try {
            return new PairingKeys(
                hkdfExpand(
                    pseudoRandomKey,
                    "ScreenBridge pairing code v2",
                    KEY_SIZE
                ),
                hkdfExpand(
                    pseudoRandomKey,
                    "ScreenBridge pairing confirm v2",
                    KEY_SIZE
                ),
                hkdfExpand(
                    pseudoRandomKey,
                    "ScreenBridge pairing token v2",
                    KEY_SIZE
                ),
                hkdfExpand(
                    pseudoRandomKey,
                    "ScreenBridge pairing result v2",
                    KEY_SIZE
                )
            );
        } finally {
            Arrays.fill(pseudoRandomKey, (byte) 0);
        }
    }

    static String computePairingCode(
        byte[] codeKey,
        byte[] transcript
    ) throws GeneralSecurityException {
        byte[] digest = hmac(codeKey, transcript);
        long value = Integer.toUnsignedLong(
            ByteBuffer
                .wrap(digest, 0, Integer.BYTES)
                .order(ByteOrder.BIG_ENDIAN)
                .getInt()
        );
        return String.format(java.util.Locale.US, "%06d", value % 1_000_000L);
    }

    static byte[] computePairingConfirmation(
        byte[] confirmationKey,
        byte[] transcript
    ) throws GeneralSecurityException {
        return hmac(confirmationKey, transcript);
    }

    static byte[] computePairingResultProof(
        byte[] resultKey,
        byte[] transcript,
        byte[] nonce,
        byte[] encryptedToken
    ) throws GeneralSecurityException {
        return hmac(
            resultKey,
            join(transcript, nonce, encryptedToken)
        );
    }

    static byte[] encryptPairingToken(
        byte[] tokenKey,
        byte[] nonce,
        byte[] transcript,
        byte[] pairingToken
    ) throws GeneralSecurityException {
        if (nonce.length != GCM_NONCE_SIZE) {
            throw new GeneralSecurityException(
                "AES-GCM requires a 12-byte nonce"
            );
        }
        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(
            Cipher.ENCRYPT_MODE,
            new SecretKeySpec(tokenKey, "AES"),
            new GCMParameterSpec(GCM_TAG_SIZE * 8, nonce)
        );
        cipher.updateAAD(transcript);
        return cipher.doFinal(pairingToken);
    }

    static boolean fixedTimeEquals(byte[] left, byte[] right) {
        return left != null
            && right != null
            && MessageDigest.isEqual(left, right);
    }

    static String base64(byte[] value) {
        return Base64.encodeToString(value, Base64.NO_WRAP);
    }

    static byte[] fromBase64(String value)
        throws GeneralSecurityException {
        try {
            return Base64.decode(value, Base64.NO_WRAP);
        } catch (IllegalArgumentException error) {
            throw new GeneralSecurityException(
                "Invalid Base64 value",
                error
            );
        }
    }

    private static byte[] buildSessionTranscript(
        String hostId,
        String deviceId,
        byte[] hostNonce,
        byte[] deviceNonce
    ) {
        return join(
            SESSION_TRANSCRIPT_LABEL,
            utf8Line(hostId),
            utf8Line(deviceId),
            utf8Line(base64(hostNonce)),
            utf8(base64(deviceNonce))
        );
    }

    private static byte[] hkdfExpand(
        byte[] pseudoRandomKey,
        String info,
        int length
    ) throws GeneralSecurityException {
        byte[] infoBytes = utf8(info);
        byte[] result = new byte[length];
        byte[] previous = new byte[0];
        int offset = 0;
        int counter = 1;
        while (offset < length) {
            byte[] input = join(
                previous,
                infoBytes,
                new byte[]{(byte) counter++}
            );
            byte[] block = hmac(pseudoRandomKey, input);
            int copied = Math.min(block.length, length - offset);
            System.arraycopy(block, 0, result, offset, copied);
            offset += copied;
            Arrays.fill(previous, (byte) 0);
            previous = block;
        }
        Arrays.fill(previous, (byte) 0);
        return result;
    }

    private static byte[] hmac(byte[] key, byte[] value)
        throws GeneralSecurityException {
        Mac mac = Mac.getInstance("HmacSHA256");
        mac.init(new SecretKeySpec(key, "HmacSHA256"));
        return mac.doFinal(value);
    }

    private static byte[] sha256(byte[] value)
        throws GeneralSecurityException {
        return MessageDigest.getInstance("SHA-256").digest(value);
    }

    private static byte[] utf8Line(String value) {
        return utf8(value + "\n");
    }

    private static byte[] utf8(String value) {
        return value.getBytes(StandardCharsets.UTF_8);
    }

    private static byte[] join(byte[]... values) {
        int length = 0;
        for (byte[] value : values) {
            length = Math.addExact(length, value.length);
        }
        byte[] result = new byte[length];
        int offset = 0;
        for (byte[] value : values) {
            System.arraycopy(value, 0, result, offset, value.length);
            offset += value.length;
        }
        return result;
    }

    static final class SessionKeys {
        final byte[] hostToDeviceControlKey;
        final byte[] deviceToHostControlKey;
        final byte[] videoKey;

        SessionKeys(
            byte[] hostToDeviceControlKey,
            byte[] deviceToHostControlKey,
            byte[] videoKey
        ) {
            this.hostToDeviceControlKey = hostToDeviceControlKey;
            this.deviceToHostControlKey = deviceToHostControlKey;
            this.videoKey = videoKey;
        }
    }

    static final class PairingKeys {
        final byte[] codeKey;
        final byte[] confirmationKey;
        final byte[] tokenKey;
        final byte[] resultKey;

        PairingKeys(
            byte[] codeKey,
            byte[] confirmationKey,
            byte[] tokenKey,
            byte[] resultKey
        ) {
            this.codeKey = codeKey;
            this.confirmationKey = confirmationKey;
            this.tokenKey = tokenKey;
            this.resultKey = resultKey;
        }
    }
}
