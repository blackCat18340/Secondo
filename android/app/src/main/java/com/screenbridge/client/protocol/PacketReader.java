package com.screenbridge.client.protocol;

import java.io.EOFException;
import java.io.IOException;
import java.io.InputStream;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.security.GeneralSecurityException;
import java.util.concurrent.ArrayBlockingQueue;

import javax.crypto.Cipher;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.SecretKeySpec;

public final class PacketReader {
    private static final int VIDEO_BUFFER_SIZE = 4 * 1024 * 1024;
    private static final int VIDEO_BUFFER_COUNT = 3;
    private static final int GCM_TAG_SIZE = 16;

    private final InputStream input;
    private final byte[] header = new byte[Protocol.HEADER_SIZE];
    private final ArrayBlockingQueue<byte[]> payloadPool =
        new ArrayBlockingQueue<>(VIDEO_BUFFER_COUNT);
    private Cipher cipher;
    private SecretKeySpec encryptionKey;
    private long expectedSequence;

    public PacketReader(InputStream input) {
        this.input = input;
        for (int index = 0; index < VIDEO_BUFFER_COUNT; index++) {
            payloadPool.add(new byte[VIDEO_BUFFER_SIZE]);
        }
    }

    public void enableEncryption(byte[] key) throws IOException {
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

    public Packet read() throws IOException {
        readFully(header, 0, header.length);

        ByteBuffer buffer = ByteBuffer.wrap(header).order(ByteOrder.LITTLE_ENDIAN);
        int magic = buffer.getInt();
        short version = buffer.getShort();
        short type = buffer.getShort();
        int flags = buffer.getInt();
        int payloadLength = buffer.getInt();
        long sequence = buffer.getLong();
        long timestampUs = buffer.getLong();

        if (magic != Protocol.MAGIC) {
            throw new IOException(String.format("Invalid ScreenBridge magic: 0x%08x", magic));
        }
        if (version != Protocol.VERSION) {
            throw new IOException("Unsupported ScreenBridge protocol version: " + version);
        }
        int maximumPayload = Protocol.MAX_PAYLOAD_SIZE
            + (cipher == null ? 0 : GCM_TAG_SIZE);
        if (payloadLength < 0 || payloadLength > maximumPayload) {
            throw new IOException("Invalid payload length: " + payloadLength);
        }
        if (sequence != expectedSequence++) {
            throw new IOException(
                "Unexpected ScreenBridge packet sequence: "
                    + Long.toUnsignedString(sequence)
            );
        }

        boolean pooled = payloadLength <= VIDEO_BUFFER_SIZE;
        byte[] payload;
        if (pooled) {
            try {
                payload = payloadPool.take();
            } catch (InterruptedException interrupted) {
                Thread.currentThread().interrupt();
                throw new IOException(
                    "Interrupted while waiting for a video buffer",
                    interrupted
                );
            }
        } else {
            payload = new byte[payloadLength];
        }

        try {
            readFully(payload, 0, payloadLength);
            if (cipher != null) {
                byte[] plaintext = decrypt(
                    payload,
                    payloadLength,
                    sequence
                );
                if (pooled) {
                    payloadPool.offer(payload);
                }
                return new Packet(
                    type,
                    flags,
                    sequence,
                    timestampUs,
                    plaintext,
                    plaintext.length,
                    false
                );
            }
            return new Packet(
                type,
                flags,
                sequence,
                timestampUs,
                payload,
                payloadLength,
                pooled
            );
        } catch (IOException error) {
            if (pooled) {
                payloadPool.offer(payload);
            }
            throw error;
        }
    }

    private byte[] decrypt(
        byte[] payload,
        int payloadLength,
        long sequence
    ) throws IOException {
        if (payloadLength < GCM_TAG_SIZE) {
            throw new IOException(
                "Encrypted ScreenBridge packet is shorter than its tag"
            );
        }
        byte[] nonce = ByteBuffer
            .allocate(12)
            .order(ByteOrder.LITTLE_ENDIAN)
            .putInt(0)
            .putLong(sequence)
            .array();
        try {
            cipher.init(
                Cipher.DECRYPT_MODE,
                encryptionKey,
                new GCMParameterSpec(GCM_TAG_SIZE * 8, nonce)
            );
            cipher.updateAAD(header);
            return cipher.doFinal(payload, 0, payloadLength);
        } catch (GeneralSecurityException error) {
            throw new IOException(
                "ScreenBridge control packet authentication failed",
                error
            );
        }
    }

    public void release(Packet packet) {
        if (packet.pooledPayload) {
            payloadPool.offer(packet.payload);
        }
    }

    private void readFully(byte[] target, int offset, int length) throws IOException {
        int total = 0;
        while (total < length) {
            int read = input.read(target, offset + total, length - total);
            if (read < 0) {
                throw new EOFException("ScreenBridge transport closed");
            }
            total += read;
        }
    }
}
