package com.screenbridge.client;

final class VirtualDeckListGesture {
    private final float slop;
    private float downX, downY, lastY;
    private String row = "";
    private boolean moved;

    VirtualDeckListGesture(float slop) { this.slop = slop; }
    void begin(float x, float y, String row) {
        downX = x; downY = lastY = y; this.row = row; moved = false;
    }
    float move(float x, float y) {
        boolean wasMoving = moved;
        if (Math.abs(x - downX) > slop || Math.abs(y - downY) > slop) moved = true;
        float delta = moved ? (wasMoving ? lastY : downY) - y : 0;
        lastY = y;
        return delta;
    }
    void cancel() { moved = true; row = ""; }
    String release(float x, float y, String underPointer) {
        move(x, y);
        String selected = !moved && row.equals(underPointer) ? row : "";
        row = "";
        return selected;
    }
    boolean isScrolling() { return moved; }
}
