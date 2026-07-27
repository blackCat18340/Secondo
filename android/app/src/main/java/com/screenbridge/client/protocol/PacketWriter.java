package com.screenbridge.client.protocol;

import java.io.IOException;
import java.io.OutputStream;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.security.GeneralSecurityException;
import java.util.concurrent.atomic.AtomicLong;

import javax.crypto.Cipher;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.SecretKeySpec;

public final class PacketWriter {
    private static final int GCM_TAG_SIZE = 16;

    private final OutputStream output;
    private final AtomicLong sequence = new AtomicLong();
    private Cipher cipher;
    private SecretKeySpec encryptionKey;

    public PacketWriter(OutputStream output) {
        this.output = output;
    }

    public synchronized void enableEncryption(byte[] key)
        throws IOException {
        if (cipher != null) {
            throw new IOException("Packet encryption is already enabled");
        }
        if (key == null || key.length != 32) {
            throw new IOException(
                "Packet encryption requires a 256-bit key"
            );
        }
        try {
            cipher = Cipher.getInstance("AES/GCM/NoPadding");
            encryptionKey = new SecretKeySpec(key.clone(), "AES");
        } catch (GeneralSecurityException error) {
            throw new IOException(
                "AES-GCM is not available",
                error
            );
        }
    }

    public synchronized void write(short type, int flags, byte[] payload) throws IOException {
        write(type, flags, payload, payload.length);
    }

    public synchronized void write(
        short type,
        int flags,
        byte[] payload,
        int payloadLength
    ) throws IOException {
        if (payloadLength < 0
            || payloadLength > payload.length
            || payloadLength > Protocol.MAX_PAYLOAD_SIZE) {
            throw new IOException("Payload exceeds ScreenBridge v1 limit");
        }

        long packetSequence = sequence.getAndIncrement();
        int wirePayloadLength = payloadLength
            + (cipher == null ? 0 : GCM_TAG_SIZE);
        ByteBuffer header = ByteBuffer.allocate(Protocol.HEADER_SIZE)
            .order(ByteOrder.LITTLE_ENDIAN);
        header.putInt(Protocol.MAGIC);
        header.putShort(Protocol.VERSION);
        header.putShort(type);
        header.putInt(flags);
        header.putInt(wirePayloadLength);
        header.putLong(packetSequence);
        header.putLong(System.nanoTime() / 1_000L);

        byte[] headerBytes = header.array();
        output.write(headerBytes);
        if (cipher == null) {
            output.write(payload, 0, payloadLength);
        } else {
            output.write(
                encrypt(
                    payload,
                    payloadLength,
                    packetSequence,
                    headerBytes
                )
            );
        }
        output.flush();
    }

    private byte[] encrypt(
        byte[] payload,
        int payloadLength,
        long packetSequence,
        byte[] header
    ) throws IOException {
        byte[] nonce = ByteBuffer
            .allocate(12)
            .order(ByteOrder.LITTLE_ENDIAN)
            .putInt(0)
            .putLong(packetSequence)
            .array();
        try {
            cipher.init(
                Cipher.ENCRYPT_MODE,
                encryptionKey,
                new GCMParameterSpec(GCM_TAG_SIZE * 8, nonce)
            );
            cipher.updateAAD(header);
            return cipher.doFinal(payload, 0, payloadLength);
        } catch (GeneralSecurityException error) {
            throw new IOException(
                "Unable to encrypt the ScreenBridge control packet",
                error
            );
        }
    }
}
