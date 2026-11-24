import 'package:flutter/material.dart';

import '../receiver/controller.dart';
import 'dialogs.dart';
import 'pairing.dart' show PairingStyle;

/// The receiver waits for Windows; all mode selection stays on the computer.
class WaitingView extends StatelessWidget {
  const WaitingView({super.key, required this.receiver});
  final ReceiverController receiver;

  Future<void> _action(BuildContext context, String action) async {
    final r = receiver;
    if (action == 'licenses') {
      showLicensePage(context: context, applicationName: 'ScreenBridge');
    } else if (action == 'forget') {
      final approved = await showDialog<bool>(
        context: context,
        builder: (context) => ReceiverDialog(
          title: r.tr('Forget paired computers?', '清除已配對的電腦？'),
          message: r.tr(
            'You will need to pair again on Windows.',
            '下次連線需要重新在 Windows 配對。',
          ),
          cancel: r.tr('Cancel', '取消'),
          confirm: r.tr('Forget', '清除'),
        ),
      );
      if (approved == true) await r.identity.forgetAll();
    }
  }

  @override
  Widget build(BuildContext context) {
    final r = receiver;
    final failed = !r.ready && r.error.isNotEmpty;
    final discoveryFailed = r.discoveryError.isNotEmpty;
    final message = failed
        ? r.tr('Could not start. Please retry.', '啟動失敗，請重試。')
        : discoveryFailed
        ? r.tr(
            'Allow local network access in Settings, then retry.',
            '請在系統設定允許本機網路存取後重試。',
          )
        : '';
    return SafeArea(
      child: Stack(
        children: [
          Positioned.fill(
            child: Center(
              child: SingleChildScrollView(
                padding: const EdgeInsets.all(32),
                child: ConstrainedBox(
                  constraints: const BoxConstraints(maxWidth: 360),
                  child: Column(
                    mainAxisSize: MainAxisSize.min,
                    children: [
                      ClipRRect(
                        borderRadius: BorderRadius.circular(18),
                        child: Image.asset(
                          'packages/screenbridge_assets/screenbridge.png',
                          key: const ValueKey('receiver-logo'),
                          width: 72,
                          height: 72,
                          excludeFromSemantics: true,
                        ),
                      ),
                      const SizedBox(height: 24),
                      const Text(
                        'ScreenBridge',
                        key: ValueKey('receiver-title'),
                        style: TextStyle(
                          fontSize: 22,
                          fontWeight: FontWeight.w500,
                        ),
                      ),
                      if (failed || discoveryFailed) ...[
                        const SizedBox(height: 8),
                        Semantics(
                          liveRegion: true,
                          child: Text(
                            message,
                            key: const ValueKey('receiver-status'),
                            textAlign: TextAlign.center,
                            style: const TextStyle(
                              fontSize: 14,
                              color: PairingStyle.muted,
                            ),
                          ),
                        ),
                      ],
                      if (failed || discoveryFailed) ...[
                        const SizedBox(height: 24),
                        FilledButton(
                          onPressed: r.ready ? r.retryDiscovery : r.start,
                          child: Text(r.tr('Retry', '重試')),
                        ),
                      ],
                    ],
                  ),
                ),
              ),
            ),
          ),
          Positioned(
            top: 8,
            left: 8,
            child: PopupMenuButton<String>(
              tooltip: r.tr('More options', '更多選項'),
              icon: const Icon(Icons.more_vert, color: PairingStyle.muted),
              onSelected: (action) => _action(context, action),
              itemBuilder: (_) => [
                PopupMenuItem(
                  value: 'licenses',
                  child: Text(r.tr('Licenses', '授權條款')),
                ),
                PopupMenuItem(
                  value: 'forget',
                  child: Text(r.tr('Forget paired computers', '清除配對紀錄')),
                ),
              ],
            ),
          ),
        ],
      ),
    );
  }
}
