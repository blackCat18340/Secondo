package com.screenbridge.client.protocol;

import java.io.IOException;
import java.io.OutputStream;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.util.concurrent.atomic.AtomicLong;

public final class PacketWriter {
    private final OutputStream output;
    private final AtomicLong sequence = new AtomicLong();

    public PacketWriter(OutputStream output) {
        this.output = output;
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

        ByteBuffer header = ByteBuffer.allocate(Protocol.HEADER_SIZE)
            .order(ByteOrder.LITTLE_ENDIAN);
        header.putInt(Protocol.MAGIC);
        header.putShort(Protocol.VERSION);
        header.putShort(type);
        header.putInt(flags);
        header.putInt(payloadLength);
        header.putLong(sequence.getAndIncrement());
        header.putLong(System.nanoTime() / 1_000L);

        output.write(header.array());
        output.write(payload, 0, payloadLength);
        output.flush();
    }
}
