package com.screenbridge.client;

import android.content.ContextWrapper;
import com.screenbridge.client.protocol.Packet;
import com.screenbridge.client.protocol.PacketWriter;
import com.screenbridge.client.protocol.Protocol;
import org.json.JSONArray;
import org.json.JSONObject;
import org.junit.Rule;
import org.junit.Test;
import org.junit.rules.TemporaryFolder;
import java.io.ByteArrayOutputStream;
import java.io.File;
import java.lang.reflect.Field;
import java.lang.reflect.Method;
import java.lang.reflect.Proxy;
import java.security.MessageDigest;
import static org.junit.Assert.*;

public class DeckAssetCacheTest {
    @Rule public TemporaryFolder temporary = new TemporaryFolder();
    private final byte[] image = { 1, 2, 3, 4, 5, 6 };

    @Test public void undeclaredCachedImageIsStillReceived() throws Exception {
        Fixture fixture = new Fixture();
        fixture.cache();
        fixture.configure(false, false);
        assertEquals(0, field(fixture.session, "pendingAssetIndex"));
        fixture.receive();
        assertNull(field(fixture.session, "pendingDeck"));
        assertEquals(1, fixture.ready);
    }

    @Test public void declaredCachedImageActivatesWithoutTransfer() throws Exception {
        Fixture fixture = new Fixture();
        fixture.cache();
        fixture.configure(true, false);
        assertNull(field(fixture.session, "pendingDeck"));
        assertEquals(1, fixture.ready);
    }

    @Test public void repeatedContentFollowsDeclaredOrder() throws Exception {
        Fixture fixture = new Fixture();
        fixture.configure(false, true);
        fixture.receive();
        assertEquals(1, field(fixture.session, "pendingAssetIndex"));
        assertNotNull(field(fixture.session, "pendingDeck"));
        fixture.receive();
        assertNull(field(fixture.session, "pendingDeck"));
        assertEquals(1, fixture.ready);
    }

    @Test public void missingDeclaredCacheIsRejected() throws Exception {
        Fixture fixture = new Fixture();
        try {
            fixture.configure(true, false);
            fail("Missing declared cache was accepted");
        } catch (java.lang.reflect.InvocationTargetException error) {
            assertTrue(error.getCause().getMessage().contains("cached key image is unavailable"));
        }
    }

    private class Fixture {
        final MediaPanelStore store;
        final StreamSession session;
        final String hash;
        int ready;

        Fixture() throws Exception {
            File root = temporary.newFolder();
            store = new MediaPanelStore(new ContextWrapper(null) {
                @Override public File getFilesDir() { return root; }
            });
            hash = java.util.HexFormat.of().formatHex(MessageDigest.getInstance("SHA-256").digest(image));
            Class<?> allocator = Class.forName("sun.misc.Unsafe");
            Field singleton = allocator.getDeclaredField("theUnsafe");
            singleton.setAccessible(true);
            session = (StreamSession)allocator.getMethod("allocateInstance", Class.class)
                .invoke(singleton.get(null), StreamSession.class);
            set(session, "mediaPanelStore", store);
            set(session, "purpose", "deck");
            set(session, "streamAuthorized", true);
            set(session, "writer", new PacketWriter(new ByteArrayOutputStream()));
            set(session, "listener", Proxy.newProxyInstance(StreamSession.Listener.class.getClassLoader(),
                new Class<?>[] { StreamSession.Listener.class }, (proxy, method, args) -> {
                    if (method.getName().equals("onVirtualDeckReady")) ready++;
                    return null;
                }));
        }

        void cache() throws Exception {
            store.beginAsset("image/png", image.length, hash);
            store.append(image, image.length);
            store.commit();
        }

        void configure(boolean cached, boolean duplicate) throws Exception {
            JSONArray assets = new JSONArray().put(asset("first", cached));
            if (duplicate) assets.put(asset("second", cached));
            JSONObject layout = new JSONObject().put("version", 3).put("columns", 1).put("rows", 1)
                .put("pages", new JSONArray().put(new JSONObject().put("id", "main").put("buttons", new JSONArray())))
                .put("assets", assets);
            invoke(session, "handleVirtualDeckConfig", JSONObject.class, layout);
        }

        JSONObject asset(String id, boolean cached) throws Exception {
            return new JSONObject().put("id", id).put("mime", "image/png")
                .put("length", image.length).put("sha256", hash).put("cached", cached);
        }

        void receive() throws Exception {
            var constructor = Packet.class.getDeclaredConstructors()[0];
            constructor.setAccessible(true);
            invoke(session, "handleMediaChunk", Packet.class,
                constructor.newInstance(Protocol.MEDIA_CHUNK, 0, 0L, 0L, image, image.length, false));
            invoke(session, "handleMediaCommit", Packet.class,
                constructor.newInstance(Protocol.MEDIA_COMMIT, 0, 0L, 0L, new byte[0], 0, false));
        }
    }

    private static void invoke(Object object, String name, Class<?> type, Object value) throws Exception {
        Method method = object.getClass().getDeclaredMethod(name, type);
        method.setAccessible(true);
        method.invoke(object, value);
    }
    private static Object field(Object object, String name) throws Exception {
        Field field = object.getClass().getDeclaredField(name);
        field.setAccessible(true);
        return field.get(object);
    }
    private static void set(Object object, String name, Object value) throws Exception {
        Field field = object.getClass().getDeclaredField(name);
        field.setAccessible(true);
        field.set(object, value);
    }
}
