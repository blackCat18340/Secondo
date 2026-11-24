import Flutter
import UIKit
import AVFoundation
import VideoToolbox
import CryptoKit

@main
@objc class AppDelegate: FlutterAppDelegate, FlutterImplicitEngineDelegate {
  override func application(
    _ application: UIApplication,
    didFinishLaunchingWithOptions launchOptions: [UIApplication.LaunchOptionsKey: Any]?
  ) -> Bool {
    return super.application(application, didFinishLaunchingWithOptions: launchOptions)
  }

  func didInitializeImplicitFlutterEngine(_ engineBridge: FlutterImplicitEngineBridge) {
    GeneratedPluginRegistrant.register(with: engineBridge.pluginRegistry)
    guard let registrar = engineBridge.pluginRegistry.registrar(forPlugin: "ScreenBridgeReceiver") else { return }
    let receiver = ReceiverBridge()
    registrar.register(receiver, withId: "screenbridge/video")
    let channel = FlutterMethodChannel(name: "screenbridge/receiver", binaryMessenger: registrar.messenger())
    channel.setMethodCallHandler { call, result in receiver.handle(call, result) }
    // Video frames use a channel of their own, which Android answers off the
    // UI thread. Here the same handler already hands them to its own queue.
    let frames = FlutterMethodChannel(name: "screenbridge/frames", binaryMessenger: registrar.messenger())
    frames.setMethodCallHandler { call, result in receiver.handle(call, result) }
  }
}

// AVSampleBufferDisplayLayer performs hardware decoding and presentation without
// passing decoded pixel buffers through Dart. Control and UDP assembly stay shared.
private final class ReceiverBridge: NSObject, FlutterPlatformViewFactory {
  private weak var display: VideoSurface?
  private var key: SymmetricKey?
  private var hevc = false
  private var parameterSets: [Int: Data] = [:]
  private var format: CMVideoFormatDescription?
  private var configured = false
  private let queue = DispatchQueue(label: "ScreenBridge.video", qos: .userInteractive)

  func createArgsCodec() -> FlutterMessageCodec & NSObjectProtocol { FlutterStandardMessageCodec.sharedInstance() }
  func create(withFrame frame: CGRect, viewIdentifier viewId: Int64, arguments args: Any?) -> FlutterPlatformView {
    let surface = VideoSurface(frame: frame)
    display = surface
    return surface
  }
  func handle(_ call: FlutterMethodCall, _ result: @escaping FlutterResult) {
    let args = call.arguments as? [String: Any] ?? [:]
    switch call.method {
    case "deviceInfo":
      let screen = UIScreen.main
      let codecs: [(String, CMVideoCodecType)] = [("video/avc", kCMVideoCodecType_H264), ("video/hevc", kCMVideoCodecType_HEVC)]
      let bundle = Bundle.main.infoDictionary ?? [:]
      result(["deviceName": UIDevice.current.name, "model": UIDevice.current.model,
        "versionCode": Int(bundle["CFBundleVersion"] as? String ?? "") ?? 0,
        "versionName": bundle["CFBundleShortVersionString"] as? String ?? "",
        "manufacturer": "Apple", "platform": "ios",
        "nativeWidth": Int(screen.nativeBounds.width), "nativeHeight": Int(screen.nativeBounds.height),
        "physicalWidthMm": 0, "physicalHeightMm": 0, "maximumRefreshRate": screen.maximumFramesPerSecond,
        "decoders": codecs.filter { VTIsHardwareDecodeSupported($0.1) }.map { mime, _ in
          ["mime": mime, "hardwareAccelerated": true, "targets": []] as [String: Any]
        }])
    case "setAwake": UIApplication.shared.isIdleTimerDisabled = args["enabled"] as? Bool ?? false; result(nil)
    case "startUsbBridge", "stopUsbBridge": result(nil) // usbmux connects to the shared TCP listener directly.
    // iOS installs apps only through the App Store; the desktop is told that
    // in the update result it is waiting for. Android installs it for real.
    case "installUpdate", "installUpdateFile":
      result("Update this receiver through the App Store.")
    case "videoStats": result([:]) // No fabricated decode/presentation timing.
    case "configureVideo":
      display?.videoLayer.flushAndRemoveImage()
      queue.async {
        self.hevc = args["mime"] as? String == "video/hevc"
        self.key = (args["key"] as? FlutterStandardTypedData).map { SymmetricKey(data: $0.data) }
        self.parameterSets.removeAll(); self.format = nil; self.configured = true
        DispatchQueue.main.async { result(nil) }
      }
    case "stopVideo":
      display?.videoLayer.flushAndRemoveImage()
      queue.async {
        self.key = nil; self.format = nil; self.configured = false; self.parameterSets.removeAll()
        DispatchQueue.main.async { result(nil) }
      }
    case "videoFrame":
      queue.async {
        do {
          guard self.configured, let typed = args["data"] as? FlutterStandardTypedData else {
            DispatchQueue.main.async { result(false) }; return
          }
          let bytes = try self.decrypt(typed.data, args)
          let sample = try self.sample(bytes)
          DispatchQueue.main.async {
            guard let layer = self.display?.videoLayer, let sample = sample else { result(false); return }
            if layer.status == .failed { layer.flush() }
            guard layer.isReadyForMoreMediaData else { result(false); return }
            layer.enqueue(sample); result(true)
          }
        } catch {
          DispatchQueue.main.async { result(FlutterError(code: "video", message: "\(error)", details: nil)) }
        }
      }
    default: result(FlutterMethodNotImplemented)
    }
  }
  private enum VideoError: Error { case invalidFrame, invalidFormat(OSStatus) }
  private func decrypt(_ bytes: Data, _ args: [String: Any]) throws -> Data {
    if args["encrypted"] as? Bool != true { return bytes }
    guard let key = key, bytes.count >= 16 else { throw VideoError.invalidFrame }
    func n(_ name: String) throws -> UInt64 {
      guard let value = args[name] as? NSNumber else { throw VideoError.invalidFrame }
      return value.uint64Value
    }
    var nonce = Data(); nonce.le(UInt32(truncatingIfNeeded: try n("frameId"))); nonce.le(try n("session"))
    var aad = Data()
    aad.le(UInt32(0x314e4253)); aad.le(UInt16(2)); aad.le(UInt16(0)); aad.le(try n("session"))
    aad.le(UInt32(truncatingIfNeeded: try n("frameId"))); aad.le(UInt32(truncatingIfNeeded: try n("length")))
    aad.le(try n("timestampUs")); aad.le(UInt32(truncatingIfNeeded: try n("flags")))
    aad.le(UInt16(truncatingIfNeeded: try n("fragments"))); aad.le(UInt16(0))
    let box = try AES.GCM.SealedBox(nonce: AES.GCM.Nonce(data: nonce),
      ciphertext: bytes.dropLast(16), tag: bytes.suffix(16))
    return try AES.GCM.open(box, using: key, authenticating: aad)
  }
  private func sample(_ data: Data) throws -> CMSampleBuffer? {
    let bytes = [UInt8](data)
    var starts: [(Int, Int)] = [], index = 0
    while index + 3 <= bytes.count {
      if bytes[index] == 0 && bytes[index + 1] == 0 {
        let size = bytes[index + 2] == 1 ? 3 :
          index + 4 <= bytes.count && bytes[index + 2] == 0 && bytes[index + 3] == 1 ? 4 : 0
        if size > 0 { starts.append((index, size)); index += size; continue }
      }
      index += 1
    }
    guard !starts.isEmpty else { throw VideoError.invalidFrame }
    var packet = Data(), changed = false, hasPicture = false
    for i in starts.indices {
      let begin = starts[i].0 + starts[i].1, end = i + 1 < starts.count ? starts[i + 1].0 : bytes.count
      if begin >= end { continue }
      let nal = Data(bytes[begin..<end]), type = hevc ? Int((bytes[begin] >> 1) & 63) : Int(bytes[begin] & 31)
      if hevc ? [32, 33, 34].contains(type) : [7, 8].contains(type) {
        if parameterSets[type] != nal { parameterSets[type] = nal; changed = true }
      } else {
        var length = UInt32(nal.count).bigEndian
        withUnsafeBytes(of: &length) { packet.append(contentsOf: $0) }; packet.append(nal)
        if hevc ? type <= 31 : [1, 5].contains(type) { hasPicture = true }
      }
    }
    if changed || format == nil { try makeFormat() }
    guard hasPicture, let format = format else { return nil }
    var block: CMBlockBuffer?
    var status = CMBlockBufferCreateWithMemoryBlock(allocator: kCFAllocatorDefault, memoryBlock: nil,
      blockLength: packet.count, blockAllocator: kCFAllocatorDefault, customBlockSource: nil,
      offsetToData: 0, dataLength: packet.count, flags: 0, blockBufferOut: &block)
    guard status == noErr, let block = block else { throw VideoError.invalidFormat(status) }
    status = packet.withUnsafeBytes { p in CMBlockBufferReplaceDataBytes(with: p.baseAddress!,
      blockBuffer: block, offsetIntoDestination: 0, dataLength: packet.count) }
    guard status == noErr else { throw VideoError.invalidFormat(status) }
    var sample: CMSampleBuffer?, length = packet.count
    status = CMSampleBufferCreateReady(allocator: kCFAllocatorDefault, dataBuffer: block,
      formatDescription: format, sampleCount: 1, sampleTimingEntryCount: 0, sampleTimingArray: nil,
      sampleSizeEntryCount: 1, sampleSizeArray: &length, sampleBufferOut: &sample)
    guard status == noErr, let sample = sample else { throw VideoError.invalidFormat(status) }
    if let attachments = CMSampleBufferGetSampleAttachmentsArray(sample, createIfNecessary: true) {
      let dict = unsafeBitCast(CFArrayGetValueAtIndex(attachments, 0), to: CFMutableDictionary.self)
      CFDictionarySetValue(dict, Unmanaged.passUnretained(kCMSampleAttachmentKey_DisplayImmediately).toOpaque(),
        Unmanaged.passUnretained(kCFBooleanTrue).toOpaque())
    }
    return sample
  }
  private func makeFormat() throws {
    let types = hevc ? [32, 33, 34] : [7, 8]
    guard types.allSatisfy({ parameterSets[$0] != nil }) else { return }
    let sets = types.map { parameterSets[$0]! as NSData }
    let pointers = sets.map { $0.bytes.assumingMemoryBound(to: UInt8.self) }
    let sizes = sets.map { $0.length }
    var created: CMVideoFormatDescription?
    let status = pointers.withUnsafeBufferPointer { ptr in sizes.withUnsafeBufferPointer { lengths in
      if hevc {
        return CMVideoFormatDescriptionCreateFromHEVCParameterSets(allocator: kCFAllocatorDefault,
          parameterSetCount: sets.count, parameterSetPointers: ptr.baseAddress!, parameterSetSizes: lengths.baseAddress!,
          nalUnitHeaderLength: 4, extensions: nil, formatDescriptionOut: &created)
      }
      return CMVideoFormatDescriptionCreateFromH264ParameterSets(allocator: kCFAllocatorDefault,
        parameterSetCount: sets.count, parameterSetPointers: ptr.baseAddress!, parameterSetSizes: lengths.baseAddress!,
        nalUnitHeaderLength: 4, formatDescriptionOut: &created)
    } }
    guard status == noErr else { throw VideoError.invalidFormat(status) }
    format = created
  }
}

private final class VideoSurface: NSObject, FlutterPlatformView {
  private let surface: VideoLayerView
  init(frame: CGRect) { surface = VideoLayerView(frame: frame); super.init() }
  var videoLayer: AVSampleBufferDisplayLayer { surface.layer as! AVSampleBufferDisplayLayer }
  func view() -> UIView { surface }
}
private final class VideoLayerView: UIView {
  override class var layerClass: AnyClass { AVSampleBufferDisplayLayer.self }
  override init(frame: CGRect) {
    super.init(frame: frame); backgroundColor = .black
    (layer as! AVSampleBufferDisplayLayer).videoGravity = .resizeAspect
  }
  required init?(coder: NSCoder) { fatalError("init(coder:) has not been implemented") }
}
private extension Data {
  mutating func le<T: FixedWidthInteger>(_ value: T) {
    var encoded = value.littleEndian
    Swift.withUnsafeBytes(of: &encoded) { append(contentsOf: $0) }
  }
}
