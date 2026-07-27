package com.screenbridge.client;

import org.json.JSONObject;

import java.io.IOException;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.net.SocketException;
import java.nio.charset.StandardCharsets;
import java.util.function.BooleanSupplier;

final class NetworkBridgeServer implements AutoCloseable {
    interface Listener {
        void onConnected(Socket socket);
    }

    static final int DISCOVERY_PORT = 28182;
    static final int CONTROL_PORT = 28183;
    private static final String DISCOVERY_REQUEST =
        "SCREENBRIDGE_DISCOVER_V2 ";

    private final ServerSocket controlServer;
    private final DatagramSocket discoverySocket;
    private final JSONObject discoveryInfo;
    private final BooleanSupplier streamingSupplier;
    private final Listener listener;
    private final Thread controlThread;
    private final Thread discoveryThread;
    private volatile boolean closed;

    NetworkBridgeServer(
        JSONObject discoveryInfo,
        BooleanSupplier streamingSupplier,
        Listener listener
    ) throws IOException {
        this.discoveryInfo = discoveryInfo;
        this.streamingSupplier = streamingSupplier;
        this.listener = listener;

        ServerSocket newControlServer = new ServerSocket();
        DatagramSocket newDiscoverySocket = null;
        try {
            newControlServer.setReuseAddress(true);
            newControlServer.bind(new InetSocketAddress(CONTROL_PORT));

            newDiscoverySocket = new DatagramSocket(null);
            newDiscoverySocket.setReuseAddress(true);
            newDiscoverySocket.setBroadcast(true);
            newDiscoverySocket.bind(
                new InetSocketAddress(DISCOVERY_PORT)
            );
        } catch (IOException | RuntimeException error) {
            try {
                newControlServer.close();
            } catch (IOException ignored) {
            }
            if (newDiscoverySocket != null) {
                newDiscoverySocket.close();
            }
            throw error;
        }
        controlServer = newControlServer;
        discoverySocket = newDiscoverySocket;

        controlThread = new Thread(
            this::controlLoop,
            "ScreenBridge-Network-Control"
        );
        controlThread.setPriority(Thread.MAX_PRIORITY);
        discoveryThread = new Thread(
            this::discoveryLoop,
            "ScreenBridge-Network-Discovery"
        );
        controlThread.start();
        discoveryThread.start();
    }

    private void controlLoop() {
        while (!closed) {
            Socket socket = null;
            try {
                socket = controlServer.accept();
                socket.setTcpNoDelay(true);
                socket.setKeepAlive(true);
                socket.setReceiveBufferSize(64 * 1024);
                socket.setSendBufferSize(64 * 1024);
                socket.setTrafficClass(0xB8);
                listener.onConnected(socket);
                socket = null;
            } catch (IOException ignored) {
            } finally {
                if (socket != null) {
                    closeSocket(socket);
                }
            }
        }
    }

    private void discoveryLoop() {
        byte[] buffer = new byte[1_024];
        DatagramPacket request = new DatagramPacket(
            buffer,
            buffer.length
        );
        while (!closed) {
            try {
                request.setLength(buffer.length);
                discoverySocket.receive(request);
                String message = new String(
                    request.getData(),
                    request.getOffset(),
                    request.getLength(),
                    StandardCharsets.UTF_8
                );
                if (!message.startsWith(DISCOVERY_REQUEST)) {
                    continue;
                }
                String nonce = message
                    .substring(DISCOVERY_REQUEST.length())
                    .trim();
                if (nonce.length() < 8 || nonce.length() > 80) {
                    continue;
                }
                JSONObject response = new JSONObject(discoveryInfo.toString());
                response.put("protocol", 2);
                response.put("nonce", nonce);
                response.put("controlPort", CONTROL_PORT);
                response.put("streaming", streamingSupplier.getAsBoolean());
                byte[] payload = response
                    .toString()
                    .getBytes(StandardCharsets.UTF_8);
                DatagramPacket reply = new DatagramPacket(
                    payload,
                    payload.length,
                    request.getAddress(),
                    request.getPort()
                );
                discoverySocket.send(reply);
                discoverySocket.send(reply);
            } catch (SocketException error) {
                if (!closed) {
                    continue;
                }
            } catch (Exception ignored) {
            }
        }
    }

    private static void closeSocket(Socket socket) {
        try {
            socket.close();
        } catch (IOException ignored) {
        }
    }

    @Override
    public void close() {
        closed = true;
        try {
            controlServer.close();
        } catch (IOException ignored) {
        }
        discoverySocket.close();
        controlThread.interrupt();
        discoveryThread.interrupt();
        join(controlThread);
        join(discoveryThread);
    }

    private static void join(Thread thread) {
        try {
            thread.join(1_000);
        } catch (InterruptedException interrupted) {
            Thread.currentThread().interrupt();
        }
    }
}
