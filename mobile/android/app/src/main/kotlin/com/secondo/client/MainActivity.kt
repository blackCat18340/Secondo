package com.secondo.client

import android.app.GameManager
import android.app.GameState
import android.content.Context
import android.content.res.Configuration
import android.graphics.Point
import android.media.MediaCodecList
import android.net.LocalServerSocket
import android.os.Build
import android.os.Process
import android.view.Surface
import android.view.SurfaceHolder
import android.view.SurfaceView
import android.view.View
import android.view.WindowManager
import io.flutter.embedding.android.FlutterActivity
import io.flutter.embedding.engine.FlutterEngine
import io.flutter.plugin.common.MethodChannel
import io.flutter.plugin.common.StandardMessageCodec
import io.flutter.plugin.common.StandardMethodCodec
import io.flutter.plugin.platform.PlatformView
import io.flutter.plugin.platform.PlatformViewFactory
import org.json.JSONObject
import java.net.InetAddress
import java.net.Socket
import java.util.concurrent.Executors

class MainActivity : FlutterActivity() {
    private data class CachedFrame(
        val data: ByteArray,
        val timestampUs: Long,
        val flags: Int
    )

    private val worker = Executors.newSingleThreadExecutor()
    private val decoderGate = Any()
    private var decoder: VideoDecoder? = null
    private var decoderSurface: Surface? = null
    private var lastKeyFrame: CachedFrame? = null
    private val pendingUsbFrames = ArrayList<CachedFrame>()
    private var pendingUsbBytes = 0
    private var pendingFromKeyFrame = false
    private var framesDroppedSinceKeyFrame = false
    @Volatile private var forceKeyFrame = false
    @Volatile private var config: JSONObject? = null
    @Volatile private var streamFps = 60f
    @Volatile private var selectedRefreshRate = 60f
    private var video: NetworkVideoReceiver? = null
    @Volatile private var feedback: Map<String, Any>? = null
    private var videoView: SurfaceView? = null
    private var usb: LocalServerSocket? = null
    private val SHELL_UID = 2000
    private val usbPeers = java.util.concurrent.CopyOnWriteArrayList<java.io.Closeable>()
    private val mdns by lazy { MdnsBroadcaster(applicationContext) }

    override fun onStart() {
        super.onStart()
        mdns.setAllowed(true)
    }

    override fun onStop() {
        mdns.setAllowed(false)
        super.onStop()
    }

    override fun onConfigurationChanged(newConfig: Configuration) {
        super.onConfigurationChanged(newConfig)
        window.decorView.post {
            window.decorView.requestLayout()
            window.decorView.requestApplyInsets()
        }
    }

    override fun configureFlutterEngine(engine: FlutterEngine) {
        super.configureFlutterEngine(engine)
        engine.platformViewsController.registry.registerViewFactory("secondo/video",
            object : PlatformViewFactory(StandardMessageCodec.INSTANCE) {
                override fun create(context: Context, id: Int, args: Any?): PlatformView {
                    val view = SurfaceView(context)
                    videoView = view
                    view.holder.addCallback(object : SurfaceHolder.Callback {
                        override fun surfaceCreated(holder: SurfaceHolder) { if (!worker.isShutdown) worker.execute {
                            synchronized(decoderGate) {
                                if (videoView !== view) return@execute
                                decoder?.close()
                                val surface = holder.surface
                                decoderSurface = surface
                                val created = VideoDecoder(surface, display?.appVsyncOffsetNanos ?: 0)
                                decoder = created
                                config?.let { cfg ->
                                    created.configure(cfg)
                                    replayCachedFramesLocked(created)
                                }
                            }
                            runOnUiThread { applyFrameRate() }
                        } }
                        override fun surfaceChanged(holder: SurfaceHolder, f: Int, w: Int, h: Int) {
                            runOnUiThread { applyFrameRate() }
                        }
                        override fun surfaceDestroyed(holder: SurfaceHolder) { if (!worker.isShutdown) worker.execute {
                            synchronized(decoderGate) {
                                if (decoderSurface === holder.surface) {
                                    decoder?.close()
                                    decoder = null
                                    decoderSurface = null
                                }
                            }
                        } }
                    })
                    return object : PlatformView {
                        override fun getView(): View = view
                        override fun dispose() { if (videoView === view) videoView = null }
                    }
                }
            })
        val messenger = engine.dartExecutor.binaryMessenger
        MethodChannel(messenger, "secondo/frames", StandardMethodCodec.INSTANCE,
            messenger.makeBackgroundTaskQueue()).setMethodCallHandler { call, result ->
            try {
                val args = call.arguments as Map<*, *>
                when (call.method) {
                    "configureVideo" -> {
                        val incoming = JSONObject(args.filterKeys { it != "key" })
                        streamFps =
                            ((args["fps"] as? Number)?.toFloat() ?: 60f).coerceAtLeast(1f)
                        val displayReady = java.util.concurrent.CountDownLatch(1)
                        runOnUiThread {
                            try {
                                selectDisplayMode(streamFps)
                                applyFrameRate()
                                setGameState(true)
                            } finally {
                                displayReady.countDown()
                            }
                        }
                        displayReady.await(500, java.util.concurrent.TimeUnit.MILLISECONDS)
                        incoming.put("displayRefreshRate", selectedRefreshRate.toDouble())
                        config = incoming
                        synchronized(decoderGate) {
                            clearCachedFramesLocked()
                            decoder?.configure(incoming)
                        }
                        video?.let { receiver ->
                            receiver.setTargetFps((args["fps"] as? Number)?.toInt() ?: 60)
                            (args["key"] as ByteArray?)?.let(receiver::configureSecurity)
                        }
                        result.success(null)
                    }
                    "controlCryptoAesGcm" -> {
                        try {
                            val encrypt = (args["encrypt"] as? Boolean) ?: true
                            val key = args["key"] as ByteArray
                            val header = args["header"] as ByteArray
                            val payload = args["payload"] as ByteArray
                            result.success(
                                ControlChannelCrypto.crypt(encrypt, key, header, payload)
                            )
                        } catch (sec: java.security.GeneralSecurityException) {
                            result.error("crypto_auth_failed", sec.message ?: "AEAD auth failed", null)
                        }
                    }
                    "videoFrame" -> {
                        if (args["encrypted"] == true) error("Encrypted frames are the platform receiver's.")
                        val bytes = args["data"] as ByteArray
                        result.success(offer(bytes, bytes.size,
                            (args["timestampUs"] as Number).toLong(),
                            (args["flags"] as Number).toInt(),
                            -1L,
                            System.nanoTime(),
                            {}))
                    }
                    else -> result.notImplemented()
                }
            } catch (e: Exception) { result.error("video", e.message, null) }
        }
        MethodChannel(messenger, "secondo/receiver").setMethodCallHandler { call, result ->
            when (call.method) {
                "deviceInfo" -> result.success(deviceInfo())
                "setAwake" -> {
                    if (call.argument<Boolean>("enabled") == true) window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                    else window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                    result.success(null)
                }
                "startUsbBridge" -> try {
                    startUsb(call.argument<Int>("port") ?: 28183,
                        call.argument<ByteArray>("key") ?: throw IllegalArgumentException("The USB bridge needs its key."))
                    result.success(null)
                }
                    catch (e: Exception) { result.error("usb", e.message, null) }
                "stopUsbBridge" -> { stopUsb(); result.success(null) }
                "startMdnsBroadcast" -> try {
                    val name = call.argument<String>("name") ?: "Secondo"
                    val type = call.argument<String>("type") ?: "_secondo._tcp"
                    val port = call.argument<Int>("port") ?: 28183
                    val rawAttributes = call.argument<Map<*, *>>("attributes") ?: emptyMap<Any, Any>()
                    val attributes = HashMap<String, String>(rawAttributes.size)
                    for ((key, value) in rawAttributes) {
                        if (key is String && value != null) attributes[key] = value.toString()
                    }
                    mdns.start(name, type, port, attributes)
                    result.success(null)
                } catch (e: Exception) {
                    result.error("mdns", e.message, null)
                }
                "stopMdnsBroadcast" -> { mdns.stop(); result.success(null) }
                "installUpdate" -> worker.execute {
                    val reason = UpdateInstaller.install(
                        applicationContext,
                        call.argument<ByteArray>("package") ?: ByteArray(0)
                    )
                    runOnUiThread { result.success(reason) }
                }
                "installUpdateFile" -> worker.execute {
                    val reason = UpdateInstaller.install(
                        applicationContext,
                        java.io.File(call.argument<String>("path") ?: "")
                    )
                    runOnUiThread { result.success(reason) }
                }
                else -> worker.execute {
                    try {
                        val value: Any? = when (call.method) {
                            "startVideo" -> startVideo(call.argument<String>("peer") ?: "")
                            "videoFeedback" -> {
                                val base = feedback.also { feedback = null }
                                if (forceKeyFrame) {
                                    forceKeyFrame = false
                                    val merged = HashMap<String, Any>(base ?: emptyMap())
                                    merged["requestKeyFrame"] = true
                                    merged
                                } else {
                                    base ?: emptyMap<String, Any>()
                                }
                            }
                            "videoStats" -> {
                                val snapshot = HashMap<String, Any>()
                                decoder?.takeTelemetrySnapshot()?.let { snapshot.putAll(it) }
                                snapshot.putIfAbsent("decodeLatencyUs", 0L)
                                snapshot.putIfAbsent("presentLatencyUs", 0L)
                                snapshot.putIfAbsent("inputLatencyUs", 0L)
                                snapshot.putIfAbsent("decoderName", "")
                                snapshot
                            }
                            "stopVideo" -> {
                                runOnUiThread {
                                    setGameState(false)
                                    resetDisplayMode()
                                }
                                video?.close(); video = null; feedback = null
                                synchronized(decoderGate) {
                                    clearCachedFramesLocked()
                                    decoder?.close()
                                    decoder = null
                                    decoderSurface = null
                                }
                                config = null; null
                            }
                            else -> { runOnUiThread { result.notImplemented() }; return@execute }
                        }
                        runOnUiThread { result.success(value) }
                    } catch (e: Exception) { runOnUiThread { result.error("receiver", e.message, null) } }
                }
            }
        }
    }

    private fun clearCachedFramesLocked() {
        lastKeyFrame = null
        pendingUsbFrames.clear()
        pendingUsbBytes = 0
        pendingFromKeyFrame = false
        framesDroppedSinceKeyFrame = false
        forceKeyFrame = false
    }

    private fun replayCachedFramesLocked(target: VideoDecoder) {
        val keyFrame = lastKeyFrame ?: return
        target.offerFrame(
            keyFrame.data,
            keyFrame.data.size,
            keyFrame.timestampUs,
            keyFrame.flags,
            -1L,
            System.nanoTime(),
            {}
        )
        if (pendingFromKeyFrame) {
            for (frame in pendingUsbFrames) {
                target.offerFrame(
                    frame.data,
                    frame.data.size,
                    frame.timestampUs,
                    frame.flags,
                    -1L,
                    System.nanoTime(),
                    {}
                )
            }
        }
        pendingUsbFrames.clear()
        pendingUsbBytes = 0
        pendingFromKeyFrame = false
        if (framesDroppedSinceKeyFrame) {
            forceKeyFrame = true
        }
    }

    private fun offer(
        data: ByteArray,
        length: Int,
        timestampUs: Long,
        flags: Int,
        sourceFrameId: Long,
        clientRxCompleteNs: Long,
        release: Runnable
    ): Boolean {
        val isKeyFrame = (flags and 1) != 0
        val target = synchronized(decoderGate) {
            if (isKeyFrame && length > 0) {
                lastKeyFrame = CachedFrame(data.copyOf(length), timestampUs, flags)
                pendingUsbFrames.clear()
                pendingUsbBytes = 0
                pendingFromKeyFrame = decoder == null
                framesDroppedSinceKeyFrame = false
            } else if (decoder == null && length > 0) {
                if (video == null &&
                    pendingFromKeyFrame &&
                    pendingUsbFrames.size < 60 &&
                    pendingUsbBytes + length <= 8 * 1024 * 1024
                ) {
                    pendingUsbFrames.add(CachedFrame(data.copyOf(length), timestampUs, flags))
                    pendingUsbBytes += length
                } else {
                    pendingFromKeyFrame = false
                    pendingUsbFrames.clear()
                    pendingUsbBytes = 0
                    framesDroppedSinceKeyFrame = true
                    forceKeyFrame = true
                }
            }
            decoder
        } ?: return false
        return target.offerFrame(data, length, timestampUs, flags, sourceFrameId, clientRxCompleteNs, release)
    }

    private fun resetDisplayMode() {
        selectedRefreshRate = 60f
        window.attributes = window.attributes.apply {
            preferredDisplayModeId = 0
            preferredRefreshRate = 0f
        }
    }

    private fun selectDisplayMode(target: Float) {
        val screen = display ?: return
        val current = screen.mode
        val compatible = screen.supportedModes
            .filter { mode ->
                (mode.physicalWidth == current.physicalWidth &&
                    mode.physicalHeight == current.physicalHeight) ||
                    (mode.physicalWidth == current.physicalHeight &&
                        mode.physicalHeight == current.physicalWidth)
            }
        val best = compatible
            .minWithOrNull(
                compareBy(
                    { modeScore(it.refreshRate, target) },
                    { if (it.modeId == current.modeId) 0 else 1 }
                )
            ) ?: return
        selectedRefreshRate = best.refreshRate
        window.attributes = window.attributes.apply {
            preferredDisplayModeId = best.modeId
            preferredRefreshRate = best.refreshRate
        }
    }

    private fun modeScore(refreshRate: Float, targetRate: Float): Double {
        val target = maxOf(1f, targetRate)
        val fastEnough = refreshRate + .5f >= target
        val multiple = maxOf(1, Math.round(refreshRate / target))
        val cadence = kotlin.math.abs(refreshRate - target * multiple).toDouble()
        return when {
            fastEnough && cadence <= 3.0 && multiple >= 2 ->
                cadence * 10.0 - refreshRate / 100.0
            fastEnough && cadence <= 3.0 && target >= 85f ->
                50.0 + cadence * 10.0 - refreshRate / 100.0
            fastEnough && refreshRate + .5f >= target * 2f ->
                100.0 - refreshRate / 100.0
            fastEnough && cadence <= 3.0 ->
                200.0 + cadence * 10.0 + refreshRate / 10_000.0
            fastEnough -> 1_000.0 + kotlin.math.abs(refreshRate - target).toDouble()
            else -> 2_000.0 + (target - refreshRate).toDouble()
        }
    }

    private fun applyFrameRate() {
        val surface = videoView?.holder?.surface ?: return
        if (!surface.isValid) return
        val rate = selectedRefreshRate.coerceAtLeast(streamFps)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            surface.setFrameRate(
                rate,
                Surface.FRAME_RATE_COMPATIBILITY_FIXED_SOURCE,
                Surface.CHANGE_FRAME_RATE_ALWAYS
            )
        } else {
            @Suppress("DEPRECATION")
            surface.setFrameRate(rate, Surface.FRAME_RATE_COMPATIBILITY_FIXED_SOURCE)
        }
    }

    private fun setGameState(playing: Boolean) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) return
        getSystemService(GameManager::class.java)?.setGameState(
            GameState(
                false,
                if (playing) GameState.MODE_GAMEPLAY_UNINTERRUPTIBLE
                else GameState.MODE_NONE
            )
        )
    }

    private fun startVideo(peer: String): Map<String, Any> {
        video?.close()
        val receiver = NetworkVideoReceiver(
            applicationContext,
            InetAddress.getByName(peer),
            { data, length, timestampUs, flags, sourceFrameId, rxCompleteNs, release ->
                offer(data, length, timestampUs, flags, sourceFrameId, rxCompleteNs, release)
            },
            { value -> feedback = mapOf(
                "completedFrames" to value.completedFrames,
                "droppedFrames" to value.droppedFrames,
                "queueDrops" to value.queueDrops,
                "receivedFragments" to value.receivedFragments,
                "lostFragments" to value.lostFragments,
                "recoveredFragments" to value.recoveredFragments,
                "invalidPackets" to value.invalidPackets,
                "assemblyP95Us" to value.assemblyP95Us,
                "jitterP95Us" to value.jitterP95Us,
                "senderTimestampUs" to value.senderTimestampUs,
                "readyTimestampUs" to value.readyTimestampUs,
                "requestKeyFrame" to value.requestKeyFrame) },
            { feedback = mapOf("transportFailed" to true) }
        )
        video = receiver
        return mapOf("port" to receiver.getPort(), "session" to receiver.getSessionId())
    }

    private fun deviceInfo(): Map<String, Any> {
        val metrics = resources.displayMetrics
        val size = Point()
        @Suppress("DEPRECATION") windowManager.defaultDisplay.getRealSize(size)
        val prefs = getSharedPreferences("secondo_pairing", Context.MODE_PRIVATE)
        val id = prefs.getString("device_id", null) ?: java.util.UUID.randomUUID().toString().also {
            prefs.edit().putString("device_id", it).apply()
        }
        val decoders = MediaCodecList(MediaCodecList.ALL_CODECS).codecInfos.filter { !it.isEncoder }
            .flatMap { codec -> codec.supportedTypes.filter { it == "video/avc" || it == "video/hevc" }.map { mime ->
                mapOf("mime" to mime, "hardwareAccelerated" to codec.isHardwareAccelerated,
                    "targets" to listOf(mapOf("width" to 2560, "height" to 1600, "fps" to 120,
                        "declaredSupported" to runCatching { codec.getCapabilitiesForType(mime).videoCapabilities
                            .areSizeAndRateSupported(2560, 1600, 120.0) }.getOrDefault(false))))
            } }
        val self = packageManager.getPackageInfo(packageName, 0)
        return mapOf("deviceId" to id, "deviceName" to "${Build.MANUFACTURER} ${Build.MODEL}",
            "versionCode" to self.longVersionCode.toInt(),
            "versionName" to (self.versionName ?: ""),
            "manufacturer" to Build.MANUFACTURER, "model" to Build.MODEL, "platform" to "android",
            "nativeWidth" to size.x, "nativeHeight" to size.y,
            "physicalWidthMm" to size.x / metrics.xdpi * 25.4,
            "physicalHeightMm" to size.y / metrics.ydpi * 25.4,
            "maximumRefreshRate" to (display?.supportedModes?.maxOfOrNull { it.refreshRate } ?: 60),
            "decoders" to decoders)
    }

    private fun startUsb(port: Int, key: ByteArray) {
        if (usb != null) return
        val server = LocalServerSocket("secondo_${Process.myUid() / 100000}")
        usb = server
        Thread({
            while (usb === server) {
                try {
                    val local = server.accept()
                    val uid = runCatching { local.peerCredentials.uid }.getOrDefault(-1)
                    if (uid != SHELL_UID && uid != 0) {
                        runCatching { local.close() }
                        continue
                    }
                    val tcp = Socket("127.0.0.1", port).apply { tcpNoDelay = true }
                    tcp.getOutputStream().apply { write(key); flush() }
                    usbPeers.add(local); usbPeers.add(tcp)
                    fun pump(from: java.io.InputStream, to: java.io.OutputStream) {
                        try { from.copyTo(to, 32768) } catch (_: Exception) {}
                        finally { runCatching { local.close() }; runCatching { tcp.close() }; usbPeers.remove(local); usbPeers.remove(tcp) }
                    }
                    Thread({ pump(local.inputStream, tcp.getOutputStream()) }, "Secondo-USB-in").start()
                    Thread({ pump(tcp.getInputStream(), local.outputStream) }, "Secondo-USB-out").start()
                } catch (_: Exception) { if (usb !== server) break }
            }
        }, "Secondo-USB").start()
    }
    private fun stopUsb() {
        val server = usb; usb = null; runCatching { server?.close() }
        usbPeers.forEach { runCatching { it.close() } }; usbPeers.clear()
    }
    override fun onDestroy() {
        mdns.setAllowed(false)
        setGameState(false)
        resetDisplayMode()
        stopUsb()
        video?.close(); video = null
        worker.execute {
            synchronized(decoderGate) {
                clearCachedFramesLocked()
                decoder?.close()
                decoder = null
                decoderSurface = null
            }
        }
        worker.shutdown()
        super.onDestroy()
    }
}
