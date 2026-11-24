import 'dart:math' as math;

import 'package:flutter/material.dart';

import 'pairing.dart' show PairingStyle;

/// The receiver's confirmation dialogs share the pairing card's appearance.
class ReceiverDialog extends StatelessWidget {
  const ReceiverDialog({
    super.key,
    required this.title,
    required this.message,
    required this.cancel,
    required this.confirm,
  });

  final String title, message, cancel, confirm;

  @override
  Widget build(BuildContext context) => Dialog(
    backgroundColor: PairingStyle.background,
    surfaceTintColor: Colors.transparent,
    insetPadding: const EdgeInsets.symmetric(horizontal: 16, vertical: 16),
    shape: RoundedRectangleBorder(
      borderRadius: BorderRadius.circular(16),
      side: const BorderSide(color: PairingStyle.faceBorder),
    ),
    child: SizedBox(
      width: math.min(334, MediaQuery.sizeOf(context).width - 32),
      child: Padding(
        padding: const EdgeInsets.fromLTRB(23, 25, 23, 21),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Flexible(
              child: SingleChildScrollView(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Semantics(
                      header: true,
                      child: Text(
                        title,
                        style: const TextStyle(
                          color: PairingStyle.ink,
                          fontSize: 16,
                          fontWeight: FontWeight.w600,
                          height: 1.5,
                        ),
                      ),
                    ),
                    const SizedBox(height: 16),
                    Text(
                      message,
                      style: const TextStyle(
                        color: PairingStyle.muted,
                        fontSize: 13,
                        height: 1.5,
                      ),
                    ),
                  ],
                ),
              ),
            ),
            const Padding(
              padding: EdgeInsets.only(top: 22, bottom: 18),
              child: Divider(height: 1, color: PairingStyle.faceBorder),
            ),
            Row(
              children: [
                Expanded(
                  child: OutlinedButton(
                    onPressed: () => Navigator.pop(context, false),
                    child: FittedBox(
                      fit: BoxFit.scaleDown,
                      child: Text(cancel, maxLines: 1, softWrap: false),
                    ),
                  ),
                ),
                const SizedBox(width: 8),
                Expanded(
                  child: FilledButton(
                    onPressed: () => Navigator.pop(context, true),
                    child: FittedBox(
                      fit: BoxFit.scaleDown,
                      child: Text(confirm, maxLines: 1, softWrap: false),
                    ),
                  ),
                ),
              ],
            ),
          ],
        ),
      ),
    ),
  );
}
