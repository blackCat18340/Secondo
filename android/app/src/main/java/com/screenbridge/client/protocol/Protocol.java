package com.screenbridge.client.protocol;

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

    public static final int FLAG_KEY_FRAME = 1;
}
