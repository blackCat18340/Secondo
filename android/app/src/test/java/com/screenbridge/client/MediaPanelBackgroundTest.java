package com.screenbridge.client;

import org.json.JSONArray;
import org.json.JSONObject;
import org.junit.Test;
import java.io.IOException;
import static org.junit.Assert.*;

public final class MediaPanelBackgroundTest {
    private JSONObject layout() throws Exception {
        return new JSONObject().put("name", "Panel").put("orientation", "portrait")
            .put("layers", new JSONArray().put(new JSONObject().put("mime", "image/png")
                .put("length", 1).put("sha256", "a".repeat(64))));
    }

    @Test public void legacyLayoutKeepsBlackBackground() throws Exception {
        assertEquals(0xff000000, MediaPanelStore.Layout.from(layout()).backgroundColor);
    }

    @Test public void chosenBackgroundSurvivesWireJson() throws Exception {
        JSONObject json = layout().put("backgroundColor", "#26304A");
        assertEquals(0xff26304a, MediaPanelStore.Layout.from(new JSONObject(json.toString())).backgroundColor);
    }

    @Test public void backgroundChangeDoesNotInvalidateAssetCache() throws Exception {
        MediaPanelStore.Layout first = MediaPanelStore.Layout.from(layout());
        MediaPanelStore.Layout second = MediaPanelStore.Layout.from(layout().put("backgroundColor", "#ABCDEF"));
        assertTrue(first.sameAssets(second));
        assertNotEquals(first.backgroundColor, second.backgroundColor);
    }

    @Test public void malformedColoursAreRejectedInsteadOfSilentlyRenderedAsBlack() throws Exception {
        for (String value : new String[] { "red", "#12", "#GG0000", "#FFFFFFFF", "" }) {
            try { MediaPanelStore.Layout.from(layout().put("backgroundColor", value)); fail(value); }
            catch (IOException expected) { assertTrue(expected.getMessage().contains("background")); }
        }
    }
}
