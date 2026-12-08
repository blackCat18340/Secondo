package com.secondo.client;

import android.content.Context;
import android.net.wifi.WifiManager;
import android.os.Process;

import com.secondo.client.protocol.Protocol;

import java.io.IOException;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.SocketException;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.security.GeneralSecurityException;
import java.security.SecureRandom;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.concurrent.ArrayBlockingQueue;

import javax.crypto.Cipher;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.SecretKeySpec;

final class NetworkVideoReceiver implements AutoCloseable {
    private static final int KEY_SIZE = 32;

    interface FrameListener {
        boolean onFrame(
            byte[] data,
            int length,
            long timestampUs,
            int flags,
            long sourceFrameId,
            long clientRxCompleteNs,
            Runnable releaseBuffer
        );
    }

    interface FeedbackListener {
        void onFeedback(Feedback feedback);
    }

    private static final int FRAME_BUFFER_COUNT = 8;
    private static final int ASSEMBLY_BUFFER_COUNT = 4;
    private static final int MAX_IN_FLIGHT_FRAMES = 4;
    private static final int INITIAL_FRAME_BUFFER_SIZE = 4 * 1024 * 1024;
    private static final int MAXIMUM_FRAGMENT_COUNT =
        (Protocol.MAX_PAYLOAD_SIZE
            + Protocol.NETWORK_VIDEO_GCM_TAG_SIZE
            + Protocol.NETWORK_VIDEO_FRAGMENT_SIZE - 1)
            / Protocol.NETWORK_VIDEO_FRAGMENT_SIZE;
    private static final int INITIAL_FRAGMENT_COUNT =
        (INITIAL_FRAME_BUFFER_SIZE
            + Protocol.NETWORK_VIDEO_GCM_TAG_SIZE
            + Protocol.NETWORK_VIDEO_FRAGMENT_SIZE - 1)
            / Protocol.NETWORK_VIDEO_FRAGMENT_SIZE;
    private static final int INITIAL_ENCODED_BUFFER_SIZE =
        INITIAL_FRAGMENT_COUNT
            * Protocol.NETWORK_VIDEO_ENCODED_SHARD_SIZE;
    private static final int INITIAL_PARITY_BUFFER_SIZE =
        (INITIAL_FRAGMENT_COUNT
            + Protocol.NETWORK_VIDEO_DATA_SHARDS - 1)
            / Protocol.NETWORK_VIDEO_DATA_SHARDS
            * Protocol.NETWORK_VIDEO_MAX_PARITY_SHARDS
            * Protocol.NETWORK_VIDEO_ENCODED_SHARD_SIZE;

    private final DatagramSocket socket;
    private final InetAddress peerAddress;
    private final long sessionId;
    private final FrameListener listener;
    private final FeedbackListener feedbackListener;
    private final Runnable transportFailure;
    private final WifiManager.WifiLock wifiLock;
    private final ArrayBlockingQueue<byte[]> frameBuffers =
        new ArrayBlockingQueue<>(FRAME_BUFFER_COUNT);
    private final ArrayBlockingQueue<byte[]> encodedBuffers =
        new ArrayBlockingQueue<>(ASSEMBLY_BUFFER_COUNT);
    private final ArrayBlockingQueue<byte[]> parityBuffers =
        new ArrayBlockingQueue<>(ASSEMBLY_BUFFER_COUNT);
    private final ArrayBlockingQueue<CompletedFrame> deliveryQueue =
        new ArrayBlockingQueue<>(FRAME_BUFFER_COUNT - 2);
    private final ArrayList<FrameAssembly> assemblies =
        new ArrayList<>(MAX_IN_FLIGHT_FRAMES);
    private final Thread receiveThread;
    private final Thread deliveryThread;

    private volatile boolean closed;
    private volatile byte[] videoKey;
    private volatile long reorderDeadlineUs = 8_000L;
    private Cipher decryptCipher;
    private SecretKeySpec decryptKey;
    private boolean hasFinalizedFrame;
    private int lastFinalizedFrameId;
    private boolean waitingForKeyFrame;
    private boolean keyFrameRequestPending;
    private long completedFrames;
    private long droppedFrames;
    private long queueDrops;
    private long receivedFragments;
    private long lostFragments;
    private long recoveredFragments;
    private long invalidPackets;
    private long previousSenderTimestampUs;
    private long previousReadyTimestampUs;
    private long lastFeedbackTimestampUs;
    private long latestSenderTimestampUs;
    private long latestReadyTimestampUs;
    private final long[] assemblySamples = new long[256];
    private final long[] jitterSamples = new long[256];
    private int assemblySampleCount;
    private int jitterSampleCount;

    NetworkVideoReceiver(
        Context context,
        InetAddress peerAddress,
        FrameListener listener,
        FeedbackListener feedbackListener,
        Runnable transportFailure
    ) throws SocketException {
        this.peerAddress = peerAddress;
        this.listener = listener;
        this.feedbackListener = feedbackListener;
        this.transportFailure = transportFailure;
        wifiLock = acquireWifiLock(context);
        sessionId = new SecureRandom().nextLong();
        socket = new DatagramSocket(null);
        socket.setReuseAddress(false);
        socket.setReceiveBufferSize(4 * 1024 * 1024);
        socket.setTrafficClass(0x88);
        socket.bind(new InetSocketAddress(0));
        for (int index = 0; index < FRAME_BUFFER_COUNT; index++) {
            frameBuffers.add(
                new byte[INITIAL_FRAME_BUFFER_SIZE]
            );
        }
        for (int index = 0;
             index < ASSEMBLY_BUFFER_COUNT;
             index++) {
            encodedBuffers.add(
                new byte[INITIAL_ENCODED_BUFFER_SIZE]
            );
            parityBuffers.add(
                new byte[INITIAL_PARITY_BUFFER_SIZE]
            );
        }
        receiveThread = new Thread(
            this::receiveLoop,
            "Secondo-UDP-Receive"
        );
        receiveThread.setPriority(Thread.MAX_PRIORITY);
        deliveryThread = new Thread(
            this::deliveryLoop,
            "Secondo-UDP-Delivery"
        );
        deliveryThread.setPriority(Thread.MAX_PRIORITY);
        deliveryThread.start();
        receiveThread.start();
    }

    int getPort() {
        return socket.getLocalPort();
    }

    String getSessionId() {
        return Long.toUnsignedString(sessionId, 16);
    }

    void configureSecurity(byte[] key) throws IOException {
        if (key == null || key.length != KEY_SIZE) {
            throw new IOException(
                "Network video requires a 256-bit session key"
            );
        }
        if (videoKey != null) {
            throw new IOException(
                "Network video security is already configured"
            );
        }
        videoKey = key.clone();
    }

    void setTargetFps(int fps) {
        long frameIntervalUs = 1_000_000L / Math.max(1, fps);
        reorderDeadlineUs = Math.max(
            2_000L,
            Math.min(8_000L, frameIntervalUs * 3L / 4L)
        );
    }

    private void receiveLoop() {
        Process.setThreadPriority(Process.THREAD_PRIORITY_DISPLAY);
        byte[] datagram =
            new byte[Protocol.NETWORK_VIDEO_DATAGRAM_SIZE];
        DatagramPacket packet = new DatagramPacket(
            datagram,
            datagram.length
        );
        try {
            while (!closed) {
                packet.setLength(datagram.length);
                socket.receive(packet);
                if (!packet.getAddress().equals(peerAddress)) {
                    continue;
                }
                handleDatagram(datagram, packet.getLength());
            }
        } catch (IOException error) {
            if (!closed) {
                transportFailure.run();
            }
        } catch (RuntimeException error) {
            if (!closed) {
                transportFailure.run();
            }
        } finally {
            releaseAssemblies();
        }
    }

    private void deliveryLoop() {
        Process.setThreadPriority(Process.THREAD_PRIORITY_DISPLAY);
        try {
            while (!closed) {
                CompletedFrame frame = deliveryQueue.take();
                boolean retained = listener.onFrame(
                    frame.data,
                    frame.length,
                    frame.timestampUs,
                    frame.flags,
                    frame.sourceFrameId,
                    frame.clientRxCompleteNs,
                    () -> releaseFrameBuffer(frame.data)
                );
                if (!retained) {
                    releaseFrameBuffer(frame.data);
                }
            }
        } catch (InterruptedException interrupted) {
            Thread.currentThread().interrupt();
        } catch (RuntimeException error) {
            if (!closed) {
                transportFailure.run();
            }
        } finally {
            releaseCompletedFrames();
        }
    }

    private void handleDatagram(byte[] datagram, int length) {
        if (videoKey == null
            || length < Protocol.NETWORK_VIDEO_HEADER_SIZE) {
            return;
        }
        ByteBuffer header = ByteBuffer
            .wrap(datagram, 0, Protocol.NETWORK_VIDEO_HEADER_SIZE)
            .order(ByteOrder.LITTLE_ENDIAN);
        if (header.getInt() != Protocol.NETWORK_VIDEO_MAGIC
            || header.getShort() != Protocol.NETWORK_VIDEO_VERSION
            || Short.toUnsignedInt(header.getShort())
                != Protocol.NETWORK_VIDEO_HEADER_SIZE
            || header.getLong() != sessionId) {
            return;
        }

        int packetFrameId = header.getInt();
        int packetFrameLength = header.getInt();
        long packetTimestampUs = header.getLong();
        int fragmentIndex = Short.toUnsignedInt(header.getShort());
        int packetFragmentCount =
            Short.toUnsignedInt(header.getShort());
        int flags = header.getInt();
        int dataShards = Byte.toUnsignedInt(header.get());
        int parityShards = Byte.toUnsignedInt(header.get());
        int shardIndex = Byte.toUnsignedInt(header.get());
        int reserved = Byte.toUnsignedInt(header.get());
        int payloadLength =
            length - Protocol.NETWORK_VIDEO_HEADER_SIZE;

        int encryptedFrameLength = packetFrameLength <= 0
            ? 0
            : packetFrameLength
                + Protocol.NETWORK_VIDEO_GCM_TAG_SIZE;
        int expectedFragmentCount = encryptedFrameLength == 0
            ? 0
            : (encryptedFrameLength
                + Protocol.NETWORK_VIDEO_FRAGMENT_SIZE - 1)
                / Protocol.NETWORK_VIDEO_FRAGMENT_SIZE;
        boolean parity =
            (flags & Protocol.NETWORK_VIDEO_PARITY_FLAG) != 0;
        if (packetFrameLength <= 0
            || packetFrameLength > Protocol.MAX_PAYLOAD_SIZE
            || packetFragmentCount <= 0
            || packetFragmentCount > MAXIMUM_FRAGMENT_COUNT
            || packetFragmentCount != expectedFragmentCount
            || fragmentIndex >= packetFragmentCount
            || dataShards < 1
            || dataShards > Protocol.NETWORK_VIDEO_DATA_SHARDS
            || parityShards < 0
            || parityShards
                > Protocol.NETWORK_VIDEO_MAX_PARITY_SHARDS
            || shardIndex >= dataShards + parityShards
            || reserved != 0) {
            invalidPackets++;
            return;
        }

        int blockStart = parity
            ? fragmentIndex
            : fragmentIndex
                / Protocol.NETWORK_VIDEO_DATA_SHARDS
                * Protocol.NETWORK_VIDEO_DATA_SHARDS;
        int expectedDataShards = Math.min(
            Protocol.NETWORK_VIDEO_DATA_SHARDS,
            packetFragmentCount - blockStart
        );
        int localDataIndex = fragmentIndex - blockStart;
        if (blockStart % Protocol.NETWORK_VIDEO_DATA_SHARDS != 0
            || dataShards != expectedDataShards
            || (parity
                && (shardIndex < dataShards
                    || payloadLength
                        != Protocol.NETWORK_VIDEO_ENCODED_SHARD_SIZE))
            || (!parity
                && (shardIndex != localDataIndex
                    || payloadLength
                        != fragmentLength(
                            encryptedFrameLength,
                            fragmentIndex
                        )))) {
            invalidPackets++;
            return;
        }
        if (hasFinalizedFrame
            && !isNewerFrame(
                packetFrameId,
                lastFinalizedFrameId)) {
            return;
        }

        long nowUs = System.nanoTime() / 1_000L;
        FrameAssembly assembly = findAssembly(packetFrameId);
        if (assembly == null) {
            assembly = createAssembly(
                packetFrameId,
                packetFrameLength,
                packetFragmentCount,
                packetTimestampUs,
                flags & ~Protocol.NETWORK_VIDEO_PARITY_FLAG,
                nowUs
            );
            if (assembly == null) {
                emitFeedbackIfDue(nowUs, keyFrameRequestPending);
                return;
            }
        } else if (!assembly.matches(
                packetFrameLength,
                packetFragmentCount,
                packetTimestampUs,
                flags & ~Protocol.NETWORK_VIDEO_PARITY_FLAG)) {
            invalidPackets++;
            return;
        }

        int blockIndex =
            blockStart / Protocol.NETWORK_VIDEO_DATA_SHARDS;
        if (!assembly.acceptBlockLayout(
                blockIndex,
                parityShards)) {
            invalidPackets++;
            return;
        }
        if (parity) {
            storeParity(
                assembly,
                datagram,
                blockIndex,
                shardIndex - dataShards
            );
        } else {
            storeData(
                assembly,
                datagram,
                payloadLength,
                fragmentIndex
            );
        }
        tryRecoverBlock(assembly, blockIndex);
        drainAssemblies(nowUs);
        emitFeedbackIfDue(nowUs, keyFrameRequestPending);
    }

    private FrameAssembly createAssembly(
        int frameId,
        int frameLength,
        int fragmentCount,
        long timestampUs,
        int flags,
        long nowUs
    ) {
        while (assemblies.size() >= MAX_IN_FLIGHT_FRAMES) {
            dropAssembly(assemblies.get(0));
        }

        byte[] frameBuffer = frameBuffers.poll();
        byte[] encodedBuffer = encodedBuffers.poll();
        byte[] parityBuffer = parityBuffers.poll();
        if (frameBuffer == null
            || encodedBuffer == null
            || parityBuffer == null) {
            if (frameBuffer != null) {
                frameBuffers.offer(frameBuffer);
            }
            if (encodedBuffer != null) {
                encodedBuffers.offer(encodedBuffer);
            }
            if (parityBuffer != null) {
                parityBuffers.offer(parityBuffer);
            }
            if (!assemblies.isEmpty()) {
                dropAssembly(assemblies.get(0));
                return createAssembly(
                    frameId,
                    frameLength,
                    fragmentCount,
                    timestampUs,
                    flags,
                    nowUs
                );
            }
            droppedFrames++;
            keyFrameRequestPending = true;
            waitingForKeyFrame = true;
            hasFinalizedFrame = true;
            lastFinalizedFrameId = frameId;
            return null;
        }

        int encodedRequired = Math.multiplyExact(
            fragmentCount,
            Protocol.NETWORK_VIDEO_ENCODED_SHARD_SIZE
        );
        int blockCount = (
            fragmentCount
                + Protocol.NETWORK_VIDEO_DATA_SHARDS - 1
        ) / Protocol.NETWORK_VIDEO_DATA_SHARDS;
        int parityRequired = Math.multiplyExact(
            blockCount
                * Protocol.NETWORK_VIDEO_MAX_PARITY_SHARDS,
            Protocol.NETWORK_VIDEO_ENCODED_SHARD_SIZE
        );
        frameBuffer = ensureCapacity(
            frameBuffer,
            frameLength,
            INITIAL_FRAME_BUFFER_SIZE
        );
        encodedBuffer = ensureCapacity(
            encodedBuffer,
            encodedRequired,
            INITIAL_ENCODED_BUFFER_SIZE
        );
        parityBuffer = ensureCapacity(
            parityBuffer,
            parityRequired,
            INITIAL_PARITY_BUFFER_SIZE
        );
        FrameAssembly assembly = new FrameAssembly(
            frameId,
            frameLength,
            fragmentCount,
            timestampUs,
            flags,
            nowUs,
            frameBuffer,
            encodedBuffer,
            parityBuffer,
            blockCount
        );

        int insertion = assemblies.size();
        while (insertion > 0
            && Integer.compareUnsigned(
                assemblies.get(insertion - 1).frameId,
                frameId) > 0) {
            insertion--;
        }
        assemblies.add(insertion, assembly);
        return assembly;
    }

    private void storeData(
        FrameAssembly assembly,
        byte[] datagram,
        int payloadLength,
        int fragmentIndex
    ) {
        if (assembly.dataPresent[fragmentIndex]) {
            return;
        }
        int encodedOffset =
            fragmentIndex
                * Protocol.NETWORK_VIDEO_ENCODED_SHARD_SIZE;
        Arrays.fill(
            assembly.encodedBuffer,
            encodedOffset,
            encodedOffset
                + Protocol.NETWORK_VIDEO_ENCODED_SHARD_SIZE,
            (byte) 0
        );
        System.arraycopy(
            datagram,
            Protocol.NETWORK_VIDEO_HEADER_SIZE,
            assembly.encodedBuffer,
            encodedOffset,
            payloadLength
        );
        assembly.dataPresent[fragmentIndex] = true;
        assembly.receivedDataCount++;
        receivedFragments++;
    }

    private void storeParity(
        FrameAssembly assembly,
        byte[] datagram,
        int blockIndex,
        int parityIndex
    ) {
        if (assembly.parityPresent[blockIndex][parityIndex]) {
            return;
        }
        int offset = parityOffset(blockIndex, parityIndex);
        System.arraycopy(
            datagram,
            Protocol.NETWORK_VIDEO_HEADER_SIZE,
            assembly.parityBuffer,
            offset,
            Protocol.NETWORK_VIDEO_ENCODED_SHARD_SIZE
        );
        assembly.parityPresent[blockIndex][parityIndex] = true;
    }

    private void tryRecoverBlock(
        FrameAssembly assembly,
        int blockIndex
    ) {
        int blockStart =
            blockIndex * Protocol.NETWORK_VIDEO_DATA_SHARDS;
        int dataShards = Math.min(
            Protocol.NETWORK_VIDEO_DATA_SHARDS,
            assembly.fragmentCount - blockStart
        );
        int parityShards = assembly.parityShards[blockIndex];
        if (parityShards <= 0) {
            return;
        }

        int missing = 0;
        for (int index = 0; index < dataShards; index++) {
            if (!assembly.dataPresent[blockStart + index]) {
                missing++;
            }
        }
        if (missing == 0) {
            return;
        }
        int availableParity = 0;
        for (int index = 0; index < parityShards; index++) {
            if (assembly.parityPresent[blockIndex][index]) {
                availableParity++;
            }
        }
        if (availableParity < missing) {
            return;
        }

        int totalShards = dataShards + parityShards;
        byte[][] shards = new byte[totalShards][
            Protocol.NETWORK_VIDEO_ENCODED_SHARD_SIZE
        ];
        boolean[] present = new boolean[totalShards];
        boolean[] originallyMissing = new boolean[dataShards];
        for (int index = 0; index < dataShards; index++) {
            int fragmentIndex = blockStart + index;
            originallyMissing[index] =
                !assembly.dataPresent[fragmentIndex];
            if (!originallyMissing[index]) {
                System.arraycopy(
                    assembly.encodedBuffer,
                    fragmentIndex
                        * Protocol.NETWORK_VIDEO_ENCODED_SHARD_SIZE,
                    shards[index],
                    0,
                    Protocol.NETWORK_VIDEO_ENCODED_SHARD_SIZE
                );
                present[index] = true;
            }
        }
        for (int index = 0; index < parityShards; index++) {
            if (assembly.parityPresent[blockIndex][index]) {
                System.arraycopy(
                    assembly.parityBuffer,
                    parityOffset(blockIndex, index),
                    shards[dataShards + index],
                    0,
                    Protocol.NETWORK_VIDEO_ENCODED_SHARD_SIZE
                );
                present[dataShards + index] = true;
            }
        }

        int decoded = ReedSolomon.decodeMissing(
            shards,
            present,
            dataShards,
            parityShards,
            Protocol.NETWORK_VIDEO_ENCODED_SHARD_SIZE
        );
        if (decoded == 0) {
            return;
        }
        for (int index = 0; index < dataShards; index++) {
            if (!originallyMissing[index]) {
                continue;
            }
            int fragmentIndex = blockStart + index;
            int encodedOffset =
                fragmentIndex
                    * Protocol.NETWORK_VIDEO_ENCODED_SHARD_SIZE;
            System.arraycopy(
                shards[index],
                0,
                assembly.encodedBuffer,
                encodedOffset,
                Protocol.NETWORK_VIDEO_ENCODED_SHARD_SIZE
            );
            assembly.dataPresent[fragmentIndex] = true;
            assembly.receivedDataCount++;
            assembly.recoveredDataCount++;
            recoveredFragments++;
        }
    }

    private boolean decryptFrame(FrameAssembly assembly) {
        try {
            ensureDecryptCipher();
            byte[] nonce = Protocol.createNetworkVideoNonce(
                sessionId,
                assembly.frameId
            );
            decryptCipher.init(
                Cipher.DECRYPT_MODE,
                decryptKey,
                new GCMParameterSpec(
                    Protocol.NETWORK_VIDEO_GCM_TAG_SIZE * 8,
                    nonce
                )
            );
            decryptCipher.updateAAD(
                Protocol.createNetworkVideoAssociatedData(
                    sessionId,
                    assembly.frameId,
                    assembly.frameLength,
                    assembly.timestampUs,
                    assembly.fragmentCount,
                    assembly.flags
                )
            );
            int plaintextLength = decryptCipher.doFinal(
                assembly.encodedBuffer,
                0,
                assembly.frameLength
                    + Protocol.NETWORK_VIDEO_GCM_TAG_SIZE,
                assembly.frameBuffer,
                0
            );
            return plaintextLength == assembly.frameLength;
        } catch (GeneralSecurityException error) {
            return false;
        }
    }

    private void ensureDecryptCipher()
        throws GeneralSecurityException {
        if (decryptCipher != null) {
            return;
        }
        byte[] key = videoKey;
        if (key == null) {
            throw new GeneralSecurityException(
                "The network video key is unavailable"
            );
        }
        decryptCipher = Cipher.getInstance("AES/GCM/NoPadding");
        decryptKey = new SecretKeySpec(key, "AES");
    }

    private void drainAssemblies(long nowUs) {
        while (!assemblies.isEmpty()) {
            FrameAssembly first = assemblies.get(0);
            if (first.receivedDataCount == first.fragmentCount) {
                completeAssembly(first, nowUs);
                continue;
            }
            if (assemblies.size() == 1
                || nowUs - first.firstArrivalUs < reorderDeadlineUs) {
                return;
            }
            dropAssembly(first);
        }
    }

    private void completeAssembly(
        FrameAssembly assembly,
        long readyTimestampUs
    ) {
        assemblies.remove(assembly);
        if (!decryptFrame(assembly)) {
            invalidPackets++;
            droppedFrames++;
            lostFragments += assembly.recoveredDataCount;
            waitingForKeyFrame = true;
            keyFrameRequestPending = true;
            hasFinalizedFrame = true;
            lastFinalizedFrameId = assembly.frameId;
            releaseAssemblyBuffers(assembly, true);
            return;
        }
        completedFrames++;
        lostFragments += assembly.recoveredDataCount;
        addSample(
            assemblySamples,
            assemblySampleCount++,
            readyTimestampUs - assembly.firstArrivalUs
        );
        if (previousSenderTimestampUs != 0
            && previousReadyTimestampUs != 0) {
            long senderDelta =
                assembly.timestampUs - previousSenderTimestampUs;
            long readyDelta =
                readyTimestampUs - previousReadyTimestampUs;
            addSample(
                jitterSamples,
                jitterSampleCount++,
                Math.abs(readyDelta - senderDelta)
            );
        }
        previousSenderTimestampUs = assembly.timestampUs;
        previousReadyTimestampUs = readyTimestampUs;
        latestSenderTimestampUs = assembly.timestampUs;
        latestReadyTimestampUs = readyTimestampUs;
        hasFinalizedFrame = true;
        lastFinalizedFrameId = assembly.frameId;

        releaseAssemblyBuffers(assembly, false);
        boolean keyFrame =
            (assembly.flags & Protocol.FLAG_KEY_FRAME) != 0;
        boolean delivered = false;
        if (!waitingForKeyFrame || keyFrame) {
            waitingForKeyFrame = false;
            delivered = deliveryQueue.offer(
                new CompletedFrame(
                    assembly.frameBuffer,
                    assembly.frameLength,
                    assembly.timestampUs,
                    assembly.flags,
                    Integer.toUnsignedLong(assembly.frameId),
                    System.nanoTime()
                )
            );
            if (!delivered) {
                queueDrops++;
                droppedFrames++;
                waitingForKeyFrame = true;
                keyFrameRequestPending = true;
            }
        }
        if (!delivered) {
            releaseFrameBuffer(assembly.frameBuffer);
        }
    }

    private void dropAssembly(FrameAssembly assembly) {
        assemblies.remove(assembly);
        int unresolved =
            assembly.fragmentCount - assembly.receivedDataCount;
        lostFragments +=
            assembly.recoveredDataCount + Math.max(0, unresolved);
        droppedFrames++;
        waitingForKeyFrame = true;
        keyFrameRequestPending = true;
        hasFinalizedFrame = true;
        lastFinalizedFrameId = assembly.frameId;
        releaseAssemblyBuffers(assembly, true);
    }

    private FrameAssembly findAssembly(int frameId) {
        for (FrameAssembly assembly : assemblies) {
            if (assembly.frameId == frameId) {
                return assembly;
            }
        }
        return null;
    }

    private void releaseAssemblyBuffers(
        FrameAssembly assembly,
        boolean releaseFrame
    ) {
        if (releaseFrame) {
            releaseFrameBuffer(assembly.frameBuffer);
        }
        if (!closed) {
            encodedBuffers.offer(assembly.encodedBuffer);
            parityBuffers.offer(assembly.parityBuffer);
        }
    }

    private void releaseAssemblies() {
        while (!assemblies.isEmpty()) {
            FrameAssembly assembly = assemblies.remove(
                assemblies.size() - 1
            );
            releaseAssemblyBuffers(assembly, true);
        }
    }

    private void releaseFrameBuffer(byte[] buffer) {
        if (!closed) {
            frameBuffers.offer(buffer);
        }
    }

    private void releaseCompletedFrames() {
        CompletedFrame frame;
        while ((frame = deliveryQueue.poll()) != null) {
            releaseFrameBuffer(frame.data);
        }
    }

    private static int fragmentLength(
        int frameLength,
        int fragmentIndex
    ) {
        int offset =
            fragmentIndex * Protocol.NETWORK_VIDEO_FRAGMENT_SIZE;
        return Math.min(
            Protocol.NETWORK_VIDEO_FRAGMENT_SIZE,
            frameLength - offset
        );
    }

    private static int parityOffset(
        int blockIndex,
        int parityIndex
    ) {
        return (
            blockIndex * Protocol.NETWORK_VIDEO_MAX_PARITY_SHARDS
                + parityIndex
        ) * Protocol.NETWORK_VIDEO_ENCODED_SHARD_SIZE;
    }

    private static boolean isNewerFrame(
        int candidate,
        int reference
    ) {
        int difference = candidate - reference;
        return difference != 0 && difference > 0;
    }

    private static byte[] ensureCapacity(
        byte[] buffer,
        int required,
        int initialSize
    ) {
        if (buffer.length >= required) {
            return buffer;
        }
        int size = initialSize;
        while (size < required) {
            size = Math.multiplyExact(size, 2);
        }
        return new byte[size];
    }

    private static WifiManager.WifiLock acquireWifiLock(
        Context context
    ) {
        WifiManager manager = context
            .getApplicationContext()
            .getSystemService(WifiManager.class);
        if (manager == null) {
            return null;
        }
        WifiManager.WifiLock lock = manager.createWifiLock(
            WifiManager.WIFI_MODE_FULL_LOW_LATENCY,
            "Secondo:NetworkVideo"
        );
        lock.setReferenceCounted(false);
        try {
            lock.acquire();
            return lock;
        } catch (SecurityException error) {
            return null;
        }
    }

    private void emitFeedbackIfDue(long nowUs, boolean force) {
        if (!force
            && lastFeedbackTimestampUs != 0
            && nowUs - lastFeedbackTimestampUs < 1_000_000L) {
            return;
        }
        lastFeedbackTimestampUs = nowUs;
        Feedback feedback = new Feedback(
            completedFrames,
            droppedFrames,
            queueDrops,
            receivedFragments,
            lostFragments,
            recoveredFragments,
            invalidPackets,
            percentile95(assemblySamples, assemblySampleCount),
            percentile95(jitterSamples, jitterSampleCount),
            latestSenderTimestampUs,
            latestReadyTimestampUs,
            keyFrameRequestPending
        );
        completedFrames = 0;
        droppedFrames = 0;
        queueDrops = 0;
        receivedFragments = 0;
        lostFragments = 0;
        recoveredFragments = 0;
        invalidPackets = 0;
        assemblySampleCount = 0;
        jitterSampleCount = 0;
        keyFrameRequestPending = false;
        feedbackListener.onFeedback(feedback);
    }

    private static void addSample(
        long[] samples,
        int index,
        long value
    ) {
        samples[index % samples.length] = Math.max(0L, value);
    }

    private static long percentile95(long[] samples, int count) {
        int length = Math.min(count, samples.length);
        if (length == 0) {
            return 0L;
        }
        long[] sorted = Arrays.copyOf(samples, length);
        Arrays.sort(sorted);
        int index = Math.min(
            length - 1,
            (int) Math.ceil(length * 0.95) - 1
        );
        return sorted[index];
    }

    @Override
    public void close() {
        if (closed) {
            return;
        }
        closed = true;
        socket.close();
        receiveThread.interrupt();
        deliveryThread.interrupt();
        joinThread(receiveThread);
        joinThread(deliveryThread);
        if (wifiLock != null && wifiLock.isHeld()) {
            wifiLock.release();
        }
        byte[] key = videoKey;
        if (key != null) {
            Arrays.fill(key, (byte) 0);
        }
    }

    private static void joinThread(Thread thread) {
        if (Thread.currentThread() == thread) {
            return;
        }
        try {
            thread.join(1_000);
        } catch (InterruptedException interrupted) {
            Thread.currentThread().interrupt();
        }
    }

    private static final class FrameAssembly {
        final int frameId;
        final int frameLength;
        final int fragmentCount;
        final long timestampUs;
        final int flags;
        final long firstArrivalUs;
        final byte[] frameBuffer;
        final byte[] encodedBuffer;
        final byte[] parityBuffer;
        final boolean[] dataPresent;
        final boolean[][] parityPresent;
        final int[] parityShards;
        int receivedDataCount;
        int recoveredDataCount;

        FrameAssembly(
            int frameId,
            int frameLength,
            int fragmentCount,
            long timestampUs,
            int flags,
            long firstArrivalUs,
            byte[] frameBuffer,
            byte[] encodedBuffer,
            byte[] parityBuffer,
            int blockCount
        ) {
            this.frameId = frameId;
            this.frameLength = frameLength;
            this.fragmentCount = fragmentCount;
            this.timestampUs = timestampUs;
            this.flags = flags;
            this.firstArrivalUs = firstArrivalUs;
            this.frameBuffer = frameBuffer;
            this.encodedBuffer = encodedBuffer;
            this.parityBuffer = parityBuffer;
            dataPresent = new boolean[fragmentCount];
            parityPresent = new boolean[blockCount][
                Protocol.NETWORK_VIDEO_MAX_PARITY_SHARDS
            ];
            parityShards = new int[blockCount];
            Arrays.fill(parityShards, -1);
        }

        boolean matches(
            int candidateLength,
            int candidateFragments,
            long candidateTimestampUs,
            int candidateFlags
        ) {
            return frameLength == candidateLength
                && fragmentCount == candidateFragments
                && timestampUs == candidateTimestampUs
                && flags == candidateFlags;
        }

        boolean acceptBlockLayout(
            int blockIndex,
            int candidateParityShards
        ) {
            if (parityShards[blockIndex] < 0) {
                parityShards[blockIndex] = candidateParityShards;
                return true;
            }
            return parityShards[blockIndex]
                == candidateParityShards;
        }
    }

    private static final class CompletedFrame {
        final byte[] data;
        final int length;
        final long timestampUs;
        final int flags;
        final long sourceFrameId;
        final long clientRxCompleteNs;

        CompletedFrame(
            byte[] data,
            int length,
            long timestampUs,
            int flags,
            long sourceFrameId,
            long clientRxCompleteNs
        ) {
            this.data = data;
            this.length = length;
            this.timestampUs = timestampUs;
            this.flags = flags;
            this.sourceFrameId = sourceFrameId;
            this.clientRxCompleteNs = clientRxCompleteNs;
        }
    }

    static final class Feedback {
        final long completedFrames;
        final long droppedFrames;
        final long queueDrops;
        final long receivedFragments;
        final long lostFragments;
        final long recoveredFragments;
        final long invalidPackets;
        final long assemblyP95Us;
        final long jitterP95Us;
        final long senderTimestampUs;
        final long readyTimestampUs;
        final boolean requestKeyFrame;

        Feedback(
            long completedFrames,
            long droppedFrames,
            long queueDrops,
            long receivedFragments,
            long lostFragments,
            long recoveredFragments,
            long invalidPackets,
            long assemblyP95Us,
            long jitterP95Us,
            long senderTimestampUs,
            long readyTimestampUs,
            boolean requestKeyFrame
        ) {
            this.completedFrames = completedFrames;
            this.droppedFrames = droppedFrames;
            this.queueDrops = queueDrops;
            this.receivedFragments = receivedFragments;
            this.lostFragments = lostFragments;
            this.recoveredFragments = recoveredFragments;
            this.invalidPackets = invalidPackets;
            this.assemblyP95Us = assemblyP95Us;
            this.jitterP95Us = jitterP95Us;
            this.senderTimestampUs = senderTimestampUs;
            this.readyTimestampUs = readyTimestampUs;
            this.requestKeyFrame = requestKeyFrame;
        }
    }
}
