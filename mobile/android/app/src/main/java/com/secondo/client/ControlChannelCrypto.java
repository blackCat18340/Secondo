package com.secondo.client;

import java.security.GeneralSecurityException;
import java.util.Arrays;

import javax.crypto.Cipher;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.SecretKeySpec;

public final class ControlChannelCrypto {
    public static final int KEY_SIZE = 32;
    public static final int HEADER_SIZE = 32;
    public static final int NONCE_SIZE = 12;
    public static final int TAG_BITS = 128;
    public static final int TAG_BYTES = 16;

    private static final class ThreadState {
        Cipher cipher;
        byte[] lastKeyBytes;
        SecretKeySpec lastKeySpec;
        final byte[] nonce = new byte[NONCE_SIZE];
    }

    private static final ThreadLocal<ThreadState> THREAD_STATE =
        ThreadLocal.withInitial(ThreadState::new);

    private ControlChannelCrypto() {}

    public static byte[] crypt(
        boolean encrypt,
        byte[] key,
        byte[] header,
        byte[] payload
    ) throws GeneralSecurityException {
        if (key == null || key.length != KEY_SIZE || header == null || header.length != HEADER_SIZE) {
            throw new GeneralSecurityException("Invalid packet key or header.");
        }
        if (payload == null) {
            throw new GeneralSecurityException("Payload is null.");
        }
        if (!encrypt && payload.length < TAG_BYTES) {
            throw new GeneralSecurityException("Truncated ciphertext shorter than GCM tag.");
        }

        ThreadState st = THREAD_STATE.get();
        if (st.cipher == null) {
            st.cipher = Cipher.getInstance("AES/GCM/NoPadding");
        }
        if (st.lastKeySpec == null || !Arrays.equals(st.lastKeyBytes, key)) {
            st.lastKeyBytes = key.clone();
            st.lastKeySpec = new SecretKeySpec(st.lastKeyBytes, "AES");
        }

        st.nonce[0] = 0;
        st.nonce[1] = 0;
        st.nonce[2] = 0;
        st.nonce[3] = 0;
        System.arraycopy(header, 16, st.nonce, 4, 8);

        st.cipher.init(
            encrypt ? Cipher.ENCRYPT_MODE : Cipher.DECRYPT_MODE,
            st.lastKeySpec,
            new GCMParameterSpec(TAG_BITS, st.nonce)
        );
        st.cipher.updateAAD(header);
        return st.cipher.doFinal(payload);
    }
}
