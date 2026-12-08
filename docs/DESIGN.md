# Design Notes

How Secondo should look and how design work on it is done. These are the
owner's preferences and the decisions behind the current screens; they are
not rules a build checks.

## Interface copy

Keep text in the interface to a minimum: no subtitle under a panel or dialog
title, no helper sentence under each row, no reassurance lines such as
"changes apply right away". Hints go in tooltips. Text stays only where it is
needed to act, such as a confirmation's consequence or the pairing "match the
code" line. Wordy screens read as machine-made even when the visuals are clean.

## Virtual Deck

The Virtual Deck is meant to be a Stream Deck, on the phone and in its editor.

- Keys are physical caps with an inset LCD face. Key art is full-bleed:
  coloured backgrounds, bold filled glyphs, the title in white at the bottom
  with a shadow. Every grid slot shows a key; empty ones are a dark LCD.
- Key titles have a fixed size and are never shrunk or ellipsized. The editor
  stops input at the key's width (one cell holds about 5 CJK or 10 Latin
  characters) and shows a used/maximum counter.
- State is shown by swapping the key image. On/off and colour keys (switches,
  RGB, colour temperature) carry a status LED in the cap's lower band with a
  strong glow: green when on, dark when off, the light's own colour on colour
  keys. The cap itself is never tinted.
- Monitor keys are key art too: the glyph and the reading's name at the top,
  the bottom free for a sparkline, a linear bar, text or an arc.
- Dials are the one control that is not a key: a drawn knob in a 21-LED ring
  on the panel, no cap behind it, always square (1×1 or 2×2).
- Key glyphs come from `assets/deck-icons.json`; sound keys use their
  pictures. Mock-ups use only the icons the product ships.
- The editor follows the Stream Deck app: a large key grid, the action list,
  and the key's settings in a popup dialog over the editor (not a docked
  panel). The header keeps its profile and page pickers and the bottom key
  bar. Inside the dialog, the press (single, double, long) is chosen by three
  small press marks beside the key's name, and every key shows its steps as a
  tray of small numbered keys, whether it has one step or several.

## Visual work

- Start from references: show two directions backed by real examples, get a
  pick, then build one or two before making many. Check first that the
  product's building blocks (fonts, widget looks) can express the chosen
  style.
- When a built screen implements a chosen draft, take sizes and colours from
  the draft itself and compare screenshots side by side before calling it
  done.
- Media panel layouts are shown as animated clips of at least three seconds,
  taken after the charts already hold history, at the device's native
  resolution. Stills hide how live widgets and animated layers behave.
- With Superdesign, drafts are written as HTML by hand and imported
  (`import-design-draft`), which costs no generation credits; two variants
  per screen unless asked otherwise.
