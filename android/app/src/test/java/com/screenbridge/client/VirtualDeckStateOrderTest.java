package com.screenbridge.client;

import org.junit.Test;
import static org.junit.Assert.*;

public final class VirtualDeckStateOrderTest {
    @Test public void rejectsDuplicatesAndOldObservations() {
        VirtualDeckStateOrder order = new VirtualDeckStateOrder();
        assertTrue(order.accept("current", 2, "play"));
        assertFalse(order.accept("current", 2, "play"));
        assertFalse(order.accept("current", 1, "play"));
        assertTrue(order.accept("current", 1, "repeat"));
        assertTrue(order.accept("current", 3, "play"));
    }
    @Test public void aConnectionCannotChangeItsOwnerOrDowngrade() {
        VirtualDeckStateOrder order = new VirtualDeckStateOrder();
        assertTrue(order.accept("", 0, "play"));
        assertTrue(order.accept("current", 1, "play"));
        assertFalse(order.accept("old", 100, "play"));
        assertFalse(order.accept("", 0, "play"));
        assertFalse(order.accept("current", 0, "play"));
        assertTrue(new VirtualDeckStateOrder().accept("new", 1, "play"));
    }
    @Test public void profileAndButtonsHaveIndependentSequences() {
        VirtualDeckStateOrder order = new VirtualDeckStateOrder();
        assertTrue(order.accept("current", 10, ""));
        assertTrue(order.accept("current", 2, "play"));
        assertFalse(order.accept("current", 9, ""));
    }
}
