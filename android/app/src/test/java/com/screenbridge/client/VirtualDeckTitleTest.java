package com.screenbridge.client;

import org.junit.Test;
import static org.junit.Assert.*;

public final class VirtualDeckTitleTest {
    private VirtualDeckLayout.Button button(String title, boolean showTitle, String action, String value, String mode) {
        return new VirtualDeckLayout.Button("key", 0, 0, 1, 1, title, showTitle,
            "playlist", "", 0, null, action, value, true, false, "key", mode,
            0, 100, false, false, false);
    }

    @Test public void generatedPlaylistLabelsAreHiddenInBothLanguages() {
        assertFalse(button("Spotify playlist", true, "spotify", "play", "").hasVisibleTitle());
        assertFalse(button(" Spotify PLAYLIST ", true, "spotify", "play", "").hasVisibleTitle());
        assertFalse(button("Spotify 播放清單", true, "spotify", "play", "").hasVisibleTitle());
    }

    @Test public void customPlaylistNamesRemainOptional() {
        assertTrue(button("Roadtrip", true, "spotify", "play", "").hasVisibleTitle());
        assertFalse(button("Roadtrip", false, "spotify", "play", "").hasVisibleTitle());
    }

    @Test public void emptyLabelsAndOtherComponentsAreUnaffected() {
        assertFalse(button("  ", true, "spotify", "play", "").hasVisibleTitle());
        assertTrue(button("Microphone", true, "microphone", "toggle", "").hasVisibleTitle());
        assertTrue(button("Mode", false, "smarthome", "toggle", "mode").hasVisibleTitle());
    }
}
