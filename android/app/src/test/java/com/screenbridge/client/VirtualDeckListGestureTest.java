package com.screenbridge.client;

import org.junit.Test;
import static org.junit.Assert.*;

public class VirtualDeckListGestureTest {
    @Test public void shortTapSelectsOneRow() {
        VirtualDeckListGesture gesture = new VirtualDeckListGesture(8);
        gesture.begin(30, 50, "one");
        assertEquals("one", gesture.release(33, 52, "one"));
        assertEquals("", gesture.release(33, 52, "one"));
    }
    @Test public void swipeDoesNotPlayEvenAfterReturningToStart() {
        VirtualDeckListGesture gesture = new VirtualDeckListGesture(8);
        gesture.begin(30, 100, "one");
        assertEquals(0, gesture.move(30, 96), .01);
        assertEquals(30, gesture.move(30, 70), .01);
        gesture.move(30, 100);
        assertEquals("", gesture.release(30, 100, "one"));
    }
    @Test public void releaseOutsideRowDoesNotPlay() {
        VirtualDeckListGesture gesture = new VirtualDeckListGesture(8);
        gesture.begin(30, 50, "one");
        assertEquals("", gesture.release(30, 51, "two"));
    }
    @Test public void horizontalDragDoesNotPlay() {
        VirtualDeckListGesture gesture = new VirtualDeckListGesture(8);
        gesture.begin(30, 50, "one"); gesture.move(50, 50);
        assertEquals("", gesture.release(50, 50, "one"));
    }
    @Test public void cancelAndMultiTouchNeverPlay() {
        VirtualDeckListGesture gesture = new VirtualDeckListGesture(8);
        gesture.begin(30, 50, "one"); gesture.cancel();
        assertEquals("", gesture.release(30, 50, "one"));
        gesture.begin(30, 50, "one");
        assertEquals("one", gesture.release(30, 50, "one"));
    }
    @Test public void missingOrChangedRowDoesNotPlay() {
        VirtualDeckListGesture gesture = new VirtualDeckListGesture(8);
        gesture.begin(30, 50, "old-row");
        assertEquals("", gesture.release(30, 50, "new-row"));
        gesture.begin(30, 50, "");
        assertEquals("", gesture.release(30, 50, ""));
    }
}
