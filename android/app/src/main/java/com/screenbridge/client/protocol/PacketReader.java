package com.screenbridge.client.protocol;

import java.io.EOFException;
import java.io.IOException;
import java.io.InputStream;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.util.concurrent.ArrayBlockingQueue;

public final class PacketReader {
    private static final int VIDEO_BUFFER_SIZE = 4 * 1024 * 1024;
    private static final int VIDEO_BUFFER_COUNT = 3;

    private final InputStream input;
    private final byte[] header = new byte[Protocol.HEADER_SIZE];
    private final ArrayBlockingQueue<byte[]> payloadPool =
        new ArrayBlockingQueue<>(VIDEO_BUFFER_COUNT);

    public PacketReader(InputStream input) {
        this.input = input;
        for (int index = 0; index < VIDEO_BUFFER_COUNT; index++) {
            payloadPool.add(new byte[VIDEO_BUFFER_SIZE]);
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
        if (payloadLength < 0 || payloadLength > Protocol.MAX_PAYLOAD_SIZE) {
            throw new IOException("Invalid payload length: " + payloadLength);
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
                throw new EOFException("USB stream closed");
            }
            total += read;
        }
    }
}
