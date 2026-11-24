package com.screenbridge.client

import android.app.GameManager
import android.app.GameState
import android.content.Context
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
    private val worker = Executors.newSingleThreadExecutor()
    private val decoderGate = Any()
    private var decoder: VideoDecoder? = null
    @Volatile private var config: JSONObject? = null
    @Volatile private var streamFps = 60f
    private var video: NetworkVideoReceiver? = null
    @Volatile private var feedback: Map<String, Any>? = null
    private var videoView: SurfaceView? = null
    private var usb: LocalServerSocket? = null
    private val usbPeers = java.util.concurrent.CopyOnWriteArrayList<java.io.Closeable>()

    override fun configureFlutterEngine(engine: FlutterEngine) {
        super.configureFlutterEngine(engine)
        engine.platformViewsController.registry.registerViewFactory("screenbridge/video",
            object : PlatformViewFactory(StandardMessageCodec.INSTANCE) {
                override fun create(context: Context, id: Int, args: Any?): PlatformView {
                    val view = SurfaceView(context)
                    videoView = view
                    view.holder.addCallback(object : SurfaceHolder.Callback {
                        override fun surfaceCreated(holder: SurfaceHolder) { if (!worker.isShutdown) worker.execute {
                            synchronized(decoderGate) {
                                decoder?.close()
                                decoder = VideoDecoder(holder.surface, display?.appVsyncOffsetNanos ?: 0)
                                config?.let { decoder?.configure(it) }
                            }
                            runOnUiThread { applyFrameRate() }
                        } }
                        override fun surfaceChanged(holder: SurfaceHolder, f: Int, w: Int, h: Int) {}
                        override fun surfaceDestroyed(holder: SurfaceHolder) { if (!worker.isShutdown) worker.execute {
                            synchronized(decoderGate) { decoder?.close(); decoder = null }
                        } }
                    })
                    return object : PlatformView {
                        override fun getView(): View = view
                        override fun dispose() { if (videoView === view) videoView = null }
                    }
                }
            })
        val messenger = engine.dartExecutor.binaryMessenger
        // USB video arrives on the control connection, so those frames still
        // cross this boundary. On the default channel each one costs two trips
        // through the Android UI thread; a background task queue hands them to
        // the decoder on a thread of its own, serially, like the Wi-Fi path.
        MethodChannel(messenger, "screenbridge/frames", StandardMethodCodec.INSTANCE,
            messenger.makeBackgroundTaskQueue()).setMethodCallHandler { call, result ->
            try {
                val args = call.arguments as Map<*, *>
                when (call.method) {
                    "configureVideo" -> {
                        config = JSONObject(args.filterKeys { it != "key" })
                        streamFps =
                            ((args["fps"] as? Number)?.toFloat() ?: 60f).coerceAtLeast(1f)
                        runOnUiThread {
                            selectDisplayMode(streamFps)
                            applyFrameRate()
                            setGameState(true)
                        }
                        synchronized(decoderGate) { decoder?.configure(config!!) }
                        video?.let { receiver ->
                            receiver.setTargetFps((args["fps"] as? Number)?.toInt() ?: 60)
                            (args["key"] as ByteArray?)?.let(receiver::configureSecurity)
                        }
                        result.success(null)
                    }
                    "videoFrame" -> {
                        // Wi-Fi frames never come through here: they are
                        // received, reassembled and decrypted in the platform.
                        if (args["encrypted"] == true) error("Encrypted frames are the platform receiver's.")
                        val bytes = args["data"] as ByteArray
                        result.success(offer(bytes, bytes.size,
                            (args["timestampUs"] as Number).toLong(),
                            (args["flags"] as Number).toInt(), {}))
                    }
                    else -> result.notImplemented()
                }
            } catch (e: Exception) { result.error("video", e.message, null) }
        }
        MethodChannel(messenger, "screenbridge/receiver").setMethodCallHandler { call, result ->
            when (call.method) {
                "deviceInfo" -> result.success(deviceInfo())
                "setAwake" -> {
                    if (call.argument<Boolean>("enabled") == true) window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                    else window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                    result.success(null)
                }
                "startUsbBridge" -> try { startUsb(call.argument<Int>("port") ?: 28183); result.success(null) }
                    catch (e: Exception) { result.error("usb", e.message, null) }
                "stopUsbBridge" -> { stopUsb(); result.success(null) }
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
                            "videoFeedback" -> feedback.also { feedback = null } ?: emptyMap<String, Any>()
                            "videoStats" -> mapOf(
                                "decodeLatencyUs" to (decoder?.decodeLatencyUs() ?: 0),
                                "presentLatencyUs" to (decoder?.presentLatencyUs() ?: 0),
                                // The share of the decode latency that is our
                                // own queue, and which decoder we were given.
                                "inputLatencyUs" to (decoder?.inputLatencyUs() ?: 0),
                                "decoderName" to (decoder?.decoderName() ?: ""))
                            "stopVideo" -> {
                                runOnUiThread { setGameState(false) }
                                video?.close(); video = null; feedback = null
                                synchronized(decoderGate) { decoder?.close(); decoder = null }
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

    /// The decoder is replaced whenever the surface is, so a frame that
    /// arrives in between is refused rather than queued at a dead codec.
    private fun offer(data: ByteArray, length: Int, timestampUs: Long, flags: Int, release: Runnable): Boolean {
        val target = synchronized(decoderGate) { decoder } ?: return false
        return target.offerFrame(data, length, timestampUs, flags, release)
    }

    /// The panel's own refresh rate, picked to match the stream the way the
    /// Java receiver picked it. Left alone, Android keeps a 144 Hz screen at
    /// whatever rate it chose for a still interface and presents well under
    /// half the frames that arrive.
    private fun selectDisplayMode(target: Float) {
        val screen = display ?: return
        val current = screen.mode
        val best = screen.supportedModes
            .filter { mode ->
                (mode.physicalWidth == current.physicalWidth &&
                    mode.physicalHeight == current.physicalHeight) ||
                    (mode.physicalWidth == current.physicalHeight &&
                        mode.physicalHeight == current.physicalWidth)
            }
            .minWithOrNull(
                compareBy(
                    { modeScore(it.refreshRate, target) },
                    { if (it.modeId == current.modeId) 0 else 1 }
                )
            ) ?: return
        window.attributes = window.attributes.apply {
            preferredDisplayModeId = best.modeId
            preferredRefreshRate = best.refreshRate
        }
    }

    /// An exact match first, then an integer multiple such as 120 Hz for a
    /// 60 FPS stream, so every frame gets the same number of refreshes.
    private fun modeScore(refreshRate: Float, targetRate: Float): Double {
        val target = maxOf(1f, targetRate)
        val fastEnough = refreshRate + .5f >= target
        val multiple = maxOf(1, Math.round(refreshRate / target))
        val cadence = kotlin.math.abs(refreshRate - target * multiple).toDouble()
        return when {
            fastEnough && multiple == 1 && cadence <= 3.0 ->
                cadence * 10.0 + refreshRate / 10_000.0
            fastEnough && cadence <= 3.0 ->
                100.0 + cadence * 10.0 + refreshRate / 1_000.0
            fastEnough -> 1_000.0 + kotlin.math.abs(refreshRate - target).toDouble()
            else -> 2_000.0 + (target - refreshRate).toDouble()
        }
    }

    /// The content's real rate, so the compositor stops inventing a cadence
    /// for it and the panel switches to match.
    private fun applyFrameRate() {
        val surface = videoView?.holder?.surface ?: return
        if (!surface.isValid) return
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            surface.setFrameRate(
                streamFps,
                Surface.FRAME_RATE_COMPATIBILITY_FIXED_SOURCE,
                Surface.CHANGE_FRAME_RATE_ALWAYS
            )
        } else {
            @Suppress("DEPRECATION")
            surface.setFrameRate(streamFps, Surface.FRAME_RATE_COMPATIBILITY_FIXED_SOURCE)
        }
    }

    /// While a stream is on screen this is gameplay as far as the scheduler
    /// is concerned, not an interface it may throttle between touches.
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

    /// The original receiver, unchanged: a MAX_PRIORITY receive thread, a 4 MB
    /// socket buffer, video DSCP marking, the low-latency Wi-Fi lock and pooled
    /// buffers. None of that is reachable from a Dart isolate.
    private fun startVideo(peer: String): Map<String, Any> {
        video?.close()
        val receiver = NetworkVideoReceiver(
            applicationContext,
            InetAddress.getByName(peer),
            { data, length, timestampUs, flags, release -> offer(data, length, timestampUs, flags, release) },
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
        val prefs = getSharedPreferences("screenbridge_pairing", Context.MODE_PRIVATE)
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

    private fun startUsb(port: Int) {
        if (usb != null) return
        val server = LocalServerSocket("screenbridge_${Process.myUid() / 100000}")
        usb = server
        Thread({
            while (usb === server) {
                try {
                    val local = server.accept()
                    val tcp = Socket("127.0.0.1", port).apply { tcpNoDelay = true }
                    usbPeers.add(local); usbPeers.add(tcp)
                    fun pump(from: java.io.InputStream, to: java.io.OutputStream) {
                        try { from.copyTo(to, 32768) } catch (_: Exception) {}
                        finally { runCatching { local.close() }; runCatching { tcp.close() }; usbPeers.remove(local); usbPeers.remove(tcp) }
                    }
                    Thread({ pump(local.inputStream, tcp.getOutputStream()) }, "ScreenBridge-USB-in").start()
                    Thread({ pump(tcp.getInputStream(), local.outputStream) }, "ScreenBridge-USB-out").start()
                } catch (_: Exception) { if (usb !== server) break }
            }
        }, "ScreenBridge-USB").start()
    }
    private fun stopUsb() {
        val server = usb; usb = null; runCatching { server?.close() }
        usbPeers.forEach { runCatching { it.close() } }; usbPeers.clear()
    }
    override fun onDestroy() {
        setGameState(false)
        stopUsb()
        video?.close(); video = null
        worker.execute { synchronized(decoderGate) { decoder?.close(); decoder = null } }
        worker.shutdown()
        super.onDestroy()
    }
}
