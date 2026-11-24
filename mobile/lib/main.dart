import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import 'receiver/controller.dart';
import 'receiver/models.dart';
import 'ui/deck.dart';
import 'ui/input_surface.dart';
import 'ui/media.dart';
import 'ui/pairing.dart';
import 'ui/waiting.dart';

void main() async {
  WidgetsFlutterBinding.ensureInitialized();
  await DeckArtwork.icons;
  await SystemChrome.setEnabledSystemUIMode(SystemUiMode.immersiveSticky);
  runApp(ScreenBridgeApp(controller: ReceiverController()));
}

class ScreenBridgeApp extends StatefulWidget {
  const ScreenBridgeApp({
    super.key,
    required this.controller,
    this.start = true,
  });
  final ReceiverController controller;
  final bool start;
  @override
  State<ScreenBridgeApp> createState() => _ScreenBridgeAppState();
}

class _ScreenBridgeAppState extends State<ScreenBridgeApp>
    with WidgetsBindingObserver {
  ReceiverController get r => widget.controller;
  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    if (widget.start) unawaited(r.start());
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    super.dispose();
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    if (!widget.start) return;
    if (state == AppLifecycleState.paused ||
        state == AppLifecycleState.detached) {
      unawaited(r.suspend());
    } else if (state == AppLifecycleState.resumed) {
      unawaited(r.resume());
    }
  }

  @override
  Widget build(BuildContext context) => MaterialApp(
    title: 'ScreenBridge',
    debugShowCheckedModeBanner: false,
    theme: ThemeData(
      brightness: Brightness.dark,
      useMaterial3: true,
      // The Windows application's own colours. The Material default seed
      // painted every control mint green, which belongs to no part of this
      // product.
      scaffoldBackgroundColor: WindowsStyle.well,
      colorScheme:
          ColorScheme.fromSeed(
            seedColor: WindowsStyle.accent,
            brightness: Brightness.dark,
          ).copyWith(
            primary: WindowsStyle.accent,
            surface: WindowsStyle.panel,
            onSurface: WindowsStyle.text,
          ),
      popupMenuTheme: const PopupMenuThemeData(
        color: PairingStyle.background,
        surfaceTintColor: Colors.transparent,
        textStyle: TextStyle(color: PairingStyle.ink, fontSize: 14),
        shape: RoundedRectangleBorder(
          borderRadius: BorderRadius.all(Radius.circular(12)),
          side: BorderSide(color: PairingStyle.faceBorder),
        ),
      ),
      dialogTheme: const DialogThemeData(
        backgroundColor: PairingStyle.background,
        surfaceTintColor: Colors.transparent,
        shape: RoundedRectangleBorder(
          borderRadius: BorderRadius.all(Radius.circular(16)),
          side: BorderSide(color: PairingStyle.faceBorder),
        ),
      ),
      filledButtonTheme: FilledButtonThemeData(
        style: FilledButton.styleFrom(
          minimumSize: const Size(48, 48),
          padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 12),
          backgroundColor: PairingStyle.ink,
          foregroundColor: PairingStyle.faceTop,
          textStyle: const TextStyle(
            fontFamily: 'Roboto',
            fontSize: 14,
            fontWeight: FontWeight.w600,
          ),
          shape: const RoundedRectangleBorder(
            borderRadius: BorderRadius.all(WindowsStyle.radiusCard),
          ),
        ),
      ),
      outlinedButtonTheme: OutlinedButtonThemeData(
        style: OutlinedButton.styleFrom(
          minimumSize: const Size(48, 48),
          padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 12),
          foregroundColor: PairingStyle.ink,
          backgroundColor: PairingStyle.button,
          side: const BorderSide(color: PairingStyle.faceBorder),
          textStyle: const TextStyle(
            fontFamily: 'Roboto',
            fontSize: 14,
            fontWeight: FontWeight.w600,
          ),
          shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(8)),
        ),
      ),
    ),
    home: ListenableBuilder(
      listenable: r,
      builder: (context, _) => PopScope(
        canPop: r.prompt == null && r.mode == ReceiverMode.waiting,
        onPopInvokedWithResult: (didPop, _) {
          if (!didPop) {
            r.prompt?.respond(false, false);
            r.disconnect();
          }
        },
        child: Scaffold(
          body: Stack(
            children: [
              Positioned.fill(
                child: switch (r.mode) {
                  ReceiverMode.waiting => WaitingView(receiver: r),
                  ReceiverMode.display => InputSurface(receiver: r),
                  ReceiverMode.touchpad => InputSurface(
                    receiver: r,
                    touchpad: true,
                  ),
                  ReceiverMode.deck =>
                    r.content == null
                        ? const Center(child: CircularProgressIndicator())
                        : DeckView(receiver: r),
                  ReceiverMode.media =>
                    r.content == null
                        ? const Center(child: CircularProgressIndicator())
                        : MediaView(receiver: r),
                },
              ),
              if (r.prompt != null)
                Positioned.fill(
                  child: ColoredBox(
                    color: const Color(0xcc000000),
                    child: PairingView(key: ObjectKey(r.prompt), receiver: r),
                  ),
                ),
            ],
          ),
        ),
      ),
    ),
  );
}
