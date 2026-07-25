package com.screenbridge.client;

import android.net.LocalServerSocket;
import android.net.LocalSocket;

import java.io.IOException;

public final class AdbBridgeServer implements AutoCloseable {
    private static final String SOCKET_NAME = "screenbridge";

    public interface Listener {
        void onConnected(LocalSocket socket);
    }

    private final LocalServerSocket server;
    private final Listener listener;
    private final Thread thread;
    private volatile boolean closed;

    public AdbBridgeServer(Listener listener) throws IOException {
        this.listener = listener;
        server = new LocalServerSocket(SOCKET_NAME);
        thread = new Thread(this::acceptLoop, "ScreenBridge-ADB");
        thread.setPriority(Thread.MAX_PRIORITY);
        thread.start();
    }

    private void acceptLoop() {
        while (!closed) {
            LocalSocket socket = null;
            try {
                socket = server.accept();
                // Bound ADB's userspace queue so backpressure reaches capture
                // quickly instead of accumulating stale video frames.
                socket.setReceiveBufferSize(128 * 1024);
                socket.setSendBufferSize(128 * 1024);
                listener.onConnected(socket);
                socket = null;
            } catch (IOException ignored) {
            } finally {
                if (socket != null) {
                    try {
                        socket.close();
                    } catch (IOException ignored) {
                    }
                }
            }
        }
    }

    @Override
    public void close() {
        closed = true;
        try {
            server.close();
        } catch (IOException ignored) {
        }
        try {
            thread.join(1_000);
        } catch (InterruptedException interrupted) {
            Thread.currentThread().interrupt();
        }
    }
}
