package com.screenbridge.client;

import org.junit.Test;
import static org.junit.Assert.assertEquals;

public class VirtualDeckLevelPreviewTest {
    @Test public void oldReadbackDoesNotUndoReleasedDrag() {
        VirtualDeckLevelPreview preview = new VirtualDeckLevelPreview();
        preview.hold("volume", .73f, 100);
        assertEquals(.73f, preview.resolve("volume", .20f, 200, true, true), .001f);
    }
    @Test public void acknowledgmentIsNotConfirmation() {
        VirtualDeckLevelPreview preview = new VirtualDeckLevelPreview();
        preview.hold("volume", .73f, 100);
        preview.resolve("volume", .73f, 200, false, true);
        assertEquals(.73f, preview.resolve("volume", .20f, 300, true, true), .001f);
    }
    @Test public void confirmationReleasesPreviewForExternalChanges() {
        VirtualDeckLevelPreview preview = new VirtualDeckLevelPreview();
        preview.hold("volume", .73f, 100);
        preview.resolve("volume", .73f, 200, true, true);
        assertEquals(.20f, preview.resolve("volume", .20f, 300, true, true), .001f);
    }
    @Test public void expiryAndUnavailableStatesNeverInventALevel() {
        VirtualDeckLevelPreview preview = new VirtualDeckLevelPreview();
        preview.hold("volume", .73f, 100);
        assertEquals(.20f, preview.resolve("volume", .20f, 5100, true, true), .001f);
        preview.hold("volume", .73f, 6000);
        assertEquals(-1f, preview.resolve("volume", -1f, 6100, false, false), .001f);
    }
    @Test public void latestInputWinsWithoutChangingOtherControls() {
        VirtualDeckLevelPreview preview = new VirtualDeckLevelPreview();
        preview.hold("volume", .20f, 100);
        preview.hold("volume", .80f, 120);
        assertEquals(.80f, preview.resolve("volume", .20f, 200, true, true), .001f);
        assertEquals(.40f, preview.resolve("brightness", .40f, 200, true, true), .001f);
        preview.clear();
        assertEquals(.20f, preview.resolve("volume", .20f, 300, true, true), .001f);
    }
}
