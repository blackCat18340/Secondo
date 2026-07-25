package com.screenbridge.client.protocol;

public final class Packet {
    public final short type;
    public final int flags;
    public final long sequence;
    public final long timestampUs;
    public final byte[] payload;
    public final int payloadLength;
    final boolean pooledPayload;

    Packet(
        short type,
        int flags,
        long sequence,
        long timestampUs,
        byte[] payload,
        int payloadLength,
        boolean pooledPayload
    ) {
        this.type = type;
        this.flags = flags;
        this.sequence = sequence;
        this.timestampUs = timestampUs;
        this.payload = payload;
        this.payloadLength = payloadLength;
        this.pooledPayload = pooledPayload;
    }
}
