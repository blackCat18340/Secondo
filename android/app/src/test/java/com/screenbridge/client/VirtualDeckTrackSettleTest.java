package com.screenbridge.client;

import org.junit.Test;
import static org.junit.Assert.*;

/** Where the track list comes to rest after a flick. */
public class VirtualDeckTrackSettleTest {
    @Test public void settlesOnTheNearestRow() {
        assertEquals(120, VirtualDeckTrackList.settleTarget(131, 60, 600), .01);
        assertEquals(180, VirtualDeckTrackList.settleTarget(154, 60, 600), .01);
    }
    @Test public void aListAlreadyOnARowDoesNotMove() {
        assertEquals(240, VirtualDeckTrackList.settleTarget(240, 60, 600), .01);
    }
    @Test public void theEndOfTheListRestsFlushAgainstIt() {
        // 610 is not a multiple of the row height, and there is no row
        // boundary past it to settle onto.
        assertEquals(610, VirtualDeckTrackList.settleTarget(608, 60, 610), .01);
        assertEquals(0, VirtualDeckTrackList.settleTarget(-20, 60, 610), .01);
    }
    @Test public void aListThatDoesNotScrollStaysAtTheTop() {
        assertEquals(0, VirtualDeckTrackList.settleTarget(40, 60, 0), .01);
        assertEquals(0, VirtualDeckTrackList.settleTarget(40, 0, 600), .01);
    }
}
