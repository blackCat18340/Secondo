package com.screenbridge.client.protocol;

import java.nio.ByteBuffer;
import java.nio.ByteOrder;

public final class Protocol {
    private Protocol() {}

    public static final int MAGIC = 0x31474253; // ASCII SBG1, little-endian
    public static final short VERSION = 1;
    public static final int HEADER_SIZE = 32;
    public static final int MAX_PAYLOAD_SIZE = 16 * 1024 * 1024;

    public static final short HELLO = 1;
    public static final short CAPABILITIES = 2;
    public static final short VIDEO_CONFIG = 3;
    public static final short VIDEO_FRAME = 4;
    public static final short PAIRING_REQUIRED = 5;
    public static final short PAIRING_CONFIRM = 6;
    public static final short PAIRING_RESULT = 7;
    public static final short TOUCH_FRAME = 8;
    public static final short STREAM_FEEDBACK = 9;
    public static final short TIME_SYNC = 10;
    public static final short UPDATE_PACKAGE = 11;
    public static final short UPDATE_RESULT = 12;
    public static final short TOUCHPAD_CONTACTS = 14;
    public static final short TOUCHPAD_FEEDBACK = 15;
    public static final short SESSION_END = 16;
    public static final short MEDIA_CONFIG = 17;
    public static final short MEDIA_CHUNK = 18;
    public static final short MEDIA_COMMIT = 19;
    public static final short MEDIA_RESULT = 20;
    public static final short MEDIA_METRICS = 21;
    public static final short VIRTUAL_DECK_CONFIG = 22;
    public static final short VIRTUAL_DECK_EVENT = 23;
    public static final short VIRTUAL_DECK_RESULT = 24;
    public static final short VIRTUAL_DECK_STATE = 25;

    public static final int FLAG_KEY_FRAME = 1;

    public static final int NETWORK_VIDEO_MAGIC = 0x314E4253;
    public static final short NETWORK_VIDEO_VERSION = 2;
    public static final int NETWORK_VIDEO_HEADER_SIZE = 44;
    public static final int NETWORK_VIDEO_DATAGRAM_SIZE = 1200;
    public static final int NETWORK_VIDEO_ENCODED_SHARD_SIZE =
        NETWORK_VIDEO_DATAGRAM_SIZE - NETWORK_VIDEO_HEADER_SIZE;
    public static final int NETWORK_VIDEO_GCM_TAG_SIZE = 16;
    public static final int NETWORK_VIDEO_FRAGMENT_SIZE =
        NETWORK_VIDEO_ENCODED_SHARD_SIZE;
    public static final int NETWORK_VIDEO_DATA_SHARDS = 16;
    public static final int NETWORK_VIDEO_MAX_PARITY_SHARDS = 4;
    public static final int NETWORK_VIDEO_PARITY_FLAG = 0x80000000;

    public static byte[] createNetworkVideoNonce(
        long sessionId,
        int frameId
    ) {
        return ByteBuffer
            .allocate(12)
            .order(ByteOrder.LITTLE_ENDIAN)
            .putInt(frameId)
            .putLong(sessionId)
            .array();
    }

    public static byte[] createNetworkVideoAssociatedData(
        long sessionId,
        int frameId,
        int frameLength,
        long timestampUs,
        int fragmentCount,
        int frameFlags
    ) {
        return ByteBuffer
            .allocate(40)
            .order(ByteOrder.LITTLE_ENDIAN)
            .putInt(NETWORK_VIDEO_MAGIC)
            .putShort(NETWORK_VIDEO_VERSION)
            .putShort((short) 0)
            .putLong(sessionId)
            .putInt(frameId)
            .putInt(frameLength)
            .putLong(timestampUs)
            .putInt(frameFlags)
            .putShort((short) fragmentCount)
            .putShort((short) 0)
            .array();
    }
}
