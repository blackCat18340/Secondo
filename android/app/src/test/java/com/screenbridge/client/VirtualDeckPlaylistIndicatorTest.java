package com.screenbridge.client;

import org.junit.Test;
import static org.junit.Assert.*;

public final class VirtualDeckPlaylistIndicatorTest {
    private VirtualDeckLayout.Button button(boolean playlist) {
        return new VirtualDeckLayout.Button("key", 0, 0, 1, 1, "", false,
            "spotifylist", "", 0, null, "spotify", playlist ? "play" : "playpause",
            true, false, "key", "", 0, 100, false, false, playlist);
    }

    @Test public void onlyTheCurrentPlaylistHasAStateFace() {
        assertTrue(button(true).showsStateFace(true, true, "confirmed"));
        assertFalse(button(true).showsStateFace(false, true, "confirmed"));
    }

    @Test public void aBoundedStaleContextKeepsItsIndicator() {
        assertTrue(button(true).showsStateFace(true, false, "stale"));
        assertFalse(button(true).showsStateFace(false, false, "stale"));
        assertFalse(button(true).showsStateFace(true, false, "unknown"));
    }

    @Test public void playbackTogglesKeepTheirOnAndOffFaces() {
        assertTrue(button(false).showsStateFace(true, true, "confirmed"));
        assertTrue(button(false).showsStateFace(false, true, "confirmed"));
        assertFalse(button(false).showsStateFace(true, false, "stale"));
    }
}
