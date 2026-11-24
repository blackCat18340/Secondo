import 'dart:math' as math;

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import '../receiver/controller.dart';
import 'deck.dart' show DeckMarquee;

/// The existing application theme, also used by the waiting screen.
abstract final class WindowsStyle {
  // PairingDialog.xaml and App.xaml, kept to the same names.
  static const page = Color(0xff1a1816);
  static const panel = Color(0xff201e1b);
  static const well = Color(0xff121110);
  static const border = Color(0xff3a3531);
  static const text = Color(0xfff0f3f5);
  static const muted = Color(0xff929ca2);
  static const accent = Color(0xff147d8e);
  static const chip = Color(0xff17292d);

  static const radiusCard = Radius.circular(10);

  static const caption = 11.0;
  static const body = 13.0;
  static const subhead = 17.0;
  static const display = 34.0;
}

/// Mirrors the editor resources in Windows App.xaml.
abstract final class PairingStyle {
  static const background = Color(0xff2a2724); // EditorCanvasBrush
  static const ink = Color(0xffedeae4); // EditorInkBrush
  static const muted = Color(0xff9a938a); // EditorMutedBrush
  static const faceBorder = Color(0xff3a3531); // EditorRuleBrush
  static const faceTop = Color(0xff1a1816); // EditorRailBrush
  static const button = Color(0xff2c2926); // CardHoverBrush
  static const buttonInk = Color(0xfff0f3f5); // TextBrush
  static const accent = Color(0xff147d8e); // AccentBrush
  static const request = Color(0xff34c99a); // SuccessBrush: a live request
}

class PairingView extends StatefulWidget {
  const PairingView({super.key, required this.receiver});
  final ReceiverController receiver;
  @override
  State<PairingView> createState() => _PairingViewState();
}

class _PairingViewState extends State<PairingView> {
  bool remember = true, approved = false;

  void _cancel() {
    if (approved) {
      widget.receiver.disconnect();
    } else {
      widget.receiver.prompt?.respond(false, false);
    }
  }

  void _approve() {
    if (approved) return;
    setState(() => approved = true);
    widget.receiver.prompt?.respond(true, remember);
  }

  TextStyle _buttonText(BuildContext context) =>
      Theme.of(context).textTheme.labelLarge!
          .copyWith(fontSize: 14, height: 1.5, fontWeight: FontWeight.w600);

  @override
  Widget build(BuildContext context) => SafeArea(
    child: LayoutBuilder(
      builder: (context, box) {
        const horizontalInset = 16.0;
        final verticalInset = math.min(
          16.0,
          math.max(8.0, (box.maxHeight - 298) / 2),
        );
        final width = math.min(334.0, box.maxWidth - horizontalInset * 2);
        final height = box.maxHeight - verticalInset * 2;
        final scale = _fitText(context, width - 46, height);
        return MediaQuery(
          data: MediaQuery.of(context)
              .copyWith(textScaler: TextScaler.linear(scale)),
          child: Builder(
            builder: (context) => Semantics(
              scopesRoute: true,
              explicitChildNodes: true,
              child: FocusScope(
                autofocus: true,
                child: Shortcuts(
                  shortcuts: {
                    LogicalKeySet(LogicalKeyboardKey.escape):
                        const DismissIntent(),
                  },
                  child: Actions(
                    actions: {
                      DismissIntent: CallbackAction<DismissIntent>(
                        onInvoke: (_) {
                          _cancel();
                          return null;
                        },
                      ),
                    },
                    child: Center(
                      child: Padding(
                        padding: EdgeInsets.symmetric(
                          horizontal: horizontalInset,
                          vertical: verticalInset,
                        ),
                        child: SizedBox(
                          width: width,
                          child: Material(
                            color: PairingStyle.background,
                            shape: RoundedRectangleBorder(
                              borderRadius: BorderRadius.circular(16),
                              side: const BorderSide(
                                color: PairingStyle.faceBorder,
                              ),
                            ),
                            child: Padding(
                              padding: const EdgeInsets.fromLTRB(
                                23,
                                25,
                                23,
                                21,
                              ),
                              child: Column(
                                mainAxisSize: MainAxisSize.min,
                                crossAxisAlignment: CrossAxisAlignment.stretch,
                                children: [
                                  _header(context),
                                  const SizedBox(height: 20),
                                  _code(),
                                  const SizedBox(height: 8),
                                  Text(
                                    approved
                                        ? widget.receiver.tr(
                                            'Waiting for the computer.',
                                            '等待電腦確認。',
                                          )
                                        : widget.receiver.tr(
                                            'Match this code on your PC.',
                                            '確認電腦上顯示相同代碼。',
                                          ),
                                    maxLines: 1,
                                    softWrap: false,
                                    style: const TextStyle(
                                      color: PairingStyle.muted,
                                      fontSize: 12,
                                      height: 1.5,
                                    ),
                                  ),
                                  const Padding(
                                    padding: EdgeInsets.only(top: 22),
                                    child: Divider(
                                      height: 1,
                                      color: PairingStyle.faceBorder,
                                    ),
                                  ),
                                  _remember(context),
                                  _actions(context),
                                ],
                              ),
                            ),
                          ),
                        ),
                      ),
                    ),
                  ),
                ),
              ),
            ),
          ),
        );
      },
    ),
  );

  // Every viewport keeps the approved B composition. Fit the text to the
  // available space instead of changing the order or stacking the actions.
  double _fitText(BuildContext context, double width, double height) {
    final receiver = widget.receiver;
    final requested = math.min(
      1.0,
      MediaQuery.textScalerOf(context).scale(14) / 14,
    );
    final hint = approved
        ? receiver.tr('Waiting for the computer.', '等待電腦確認。')
        : receiver.tr('Match this code on your PC.', '確認電腦上顯示相同代碼。');
    final rememberText = receiver.tr('Remember this PC', '記住這台電腦');
    const caption = TextStyle(fontSize: 12, height: 1.5);
    const rememberStyle = TextStyle(fontSize: 13);
    Size measure(String text, TextStyle style, double scale) {
      final painter = TextPainter(
        text: TextSpan(
          text: text,
          style: DefaultTextStyle.of(context).style.merge(style),
        ),
        textDirection: Directionality.of(context),
        textScaler: TextScaler.linear(scale),
        maxLines: 1,
      )..layout();
      final size = painter.size;
      painter.dispose();
      return size;
    }

    bool fits(double scale) {
      final header = measure(
        receiver.tr('wants to pair', '要求配對'),
        caption,
        scale,
      );
      final instruction = measure(hint, caption, scale);
      final remembered = measure(rememberText, rememberStyle, scale);
      final labels = [
        receiver.tr('Cancel', '取消'),
        approved ? receiver.tr('Waiting', '等待中') : receiver.tr('Pair', '配對'),
      ].map((text) => measure(text, _buttonText(context), scale)).toList();
      final requiredHeight =
          25 +
          header.height +
          20 +
          60 +
          8 +
          instruction.height +
          22 +
          1 +
          math.max(56, remembered.height + 16) +
          math.max(48, labels.first.height + 24) +
          21;
      return instruction.width <= width - 1 &&
          remembered.width <= width - 57 &&
          labels.every((label) => label.width + 36 <= (width - 8) / 2) &&
          header.width + 51 <= width &&
          requiredHeight <= height - 1;
    }

    if (fits(requested)) return requested;
    var low = .5, high = requested;
    for (var i = 0; i < 14; i++) {
      final mid = (low + high) / 2;
      if (fits(mid)) {
        low = mid;
      } else {
        high = mid;
      }
    }
    return low;
  }

  Widget _header(BuildContext context) {
    final receiver = widget.receiver;
    final prompt = receiver.prompt!;
    const style = TextStyle(
      color: PairingStyle.muted,
      fontSize: 12,
      height: 1.5,
      fontWeight: FontWeight.normal,
    );
    return Semantics(
      header: true,
      label: receiver.tr('${prompt.host} wants to pair', '${prompt.host} 要求配對'),
      child: ExcludeSemantics(
        child: LayoutBuilder(
          builder: (context, box) {
            final suffix = receiver.tr('wants to pair', '要求配對');
            final available = math.max(
              1.0,
              box.maxWidth - _labelWidth(context, suffix, style) - 19,
            );
            final nameWidth = math.min(
              _labelWidth(context, prompt.host, style),
              available,
            );
            return Row(
              children: [
                Container(
                  width: 6,
                  height: 6,
                  decoration: const BoxDecoration(
                    color: PairingStyle.request,
                    shape: BoxShape.circle,
                  ),
                ),
                const SizedBox(width: 9),
                SizedBox(
                  width: nameWidth,
                  child: Tooltip(
                    message: prompt.host,
                    child: DeckMarquee(
                      prompt.host,
                      key: const ValueKey('pairing-device-name'),
                      centered: false,
                      style: style,
                    ),
                  ),
                ),
                const SizedBox(width: 4),
                Text(
                  suffix,
                  key: const ValueKey('pairing-request'),
                  style: style,
                ),
              ],
            );
          },
        ),
      ),
    );
  }

  Widget _remember(BuildContext context) => ListTileTheme(
    data: ListTileTheme.of(context)
        .copyWith(horizontalTitleGap: 8, minLeadingWidth: 0),
    child: CheckboxListTile(
      value: remember,
      onChanged: approved ? null : (value) => setState(() => remember = value!),
      contentPadding: EdgeInsets.zero,
      controlAffinity: ListTileControlAffinity.leading,
      activeColor: PairingStyle.accent,
      checkColor: const Color(0xffffffff),
      side: const BorderSide(color: PairingStyle.muted),
      title: Text(
        widget.receiver.tr('Remember this PC', '記住這台電腦'),
        maxLines: 1,
        softWrap: false,
        style: const TextStyle(color: PairingStyle.muted, fontSize: 13),
      ),
    ),
  );

  Widget _actions(BuildContext context) {
    final receiver = widget.receiver;
    final shape = RoundedRectangleBorder(
      borderRadius: BorderRadius.circular(8),
    );
    final common = OutlinedButton.styleFrom(
      foregroundColor: PairingStyle.buttonInk,
      backgroundColor: PairingStyle.button,
      overlayColor: PairingStyle.ink,
      side: const BorderSide(color: PairingStyle.faceBorder),
      minimumSize: const Size(48, 48),
      padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 12),
      shape: shape,
      textStyle: _buttonText(context),
    );
    return Row(
      children: [
        Expanded(
          child: OutlinedButton(
            autofocus: true,
            onPressed: _cancel,
            style: common,
            child: Text(
              receiver.tr('Cancel', '取消'),
              maxLines: 1,
              softWrap: false,
            ),
          ),
        ),
        const SizedBox(width: 8),
        Expanded(
          child: FilledButton(
            onPressed: approved ? null : _approve,
            style: FilledButton.styleFrom(
              backgroundColor: PairingStyle.ink,
              foregroundColor: PairingStyle.faceTop,
              side: const BorderSide(color: PairingStyle.faceBorder),
              disabledBackgroundColor: PairingStyle.button,
              disabledForegroundColor: PairingStyle.muted,
              minimumSize: const Size(48, 48),
              padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 12),
              shape: shape,
              textStyle: _buttonText(context),
            ),
            child: Text(
              approved
                  ? receiver.tr('Waiting', '等待中')
                  : receiver.tr('Pair', '配對'),
              maxLines: 1,
              softWrap: false,
            ),
          ),
        ),
      ],
    );
  }

  double _labelWidth(BuildContext context, String text, TextStyle style) {
    final painter = TextPainter(
      text: TextSpan(
        text: text,
        style: DefaultTextStyle.of(context).style.merge(style),
      ),
      textDirection: Directionality.of(context),
      textScaler: MediaQuery.textScalerOf(context),
      maxLines: 1,
    )..layout();
    final width = painter.width;
    painter.dispose();
    return width.ceilToDouble();
  }

  Widget _code() {
    final receiver = widget.receiver;
    final prompt = receiver.prompt!;
    return Semantics(
      key: const ValueKey('pairing-code'),
      label: receiver.tr('Pairing code', '配對碼'),
      value: prompt.code.split('').join(' '),
      readOnly: true,
      child: ExcludeSemantics(
        child: Row(
          children: [
            for (var i = 0; i < prompt.code.length; i++) ...[
              if (i > 0) const SizedBox(width: 8),
              Expanded(
                child: Container(
                  height: 60,
                  alignment: Alignment.center,
                  decoration: BoxDecoration(
                    color: PairingStyle.faceTop,
                    border: Border.all(color: PairingStyle.faceBorder),
                    borderRadius: BorderRadius.circular(10),
                  ),
                  child: Padding(
                    padding: const EdgeInsets.symmetric(horizontal: 4),
                    child: FittedBox(
                      fit: BoxFit.scaleDown,
                      child: Text(
                        prompt.code[i],
                        style: const TextStyle(
                          color: PairingStyle.ink,
                          fontSize: 26,
                          fontWeight: FontWeight.w500,
                          fontFeatures: [FontFeature.tabularFigures()],
                        ),
                      ),
                    ),
                  ),
                ),
              ),
            ],
          ],
        ),
      ),
    );
  }
}
