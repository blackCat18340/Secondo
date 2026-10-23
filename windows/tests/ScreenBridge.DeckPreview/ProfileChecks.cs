using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

/// <summary>
/// Imports a Stream Deck profile built here from the shapes Elgato writes,
/// so the importer is checked without needing a profile from the store.
/// </summary>
internal static class ProfileChecks
{
    private static int _checks;
    private static int _failures;

    internal static int Run()
    {
        var action = new VirtualDeckAction();
        Check("missing settings use the fallback", action.GetSetting("missing", "fallback") == "fallback", "");
        action.Settings["operation"] = "  playPause  ";
        Check("settings are trimmed and case-insensitive", action.GetSetting("OPERATION") == "playPause", "");
        action.Settings["operation"] = "  ";
        Check("blank settings use the fallback", action.GetSetting("operation", "fallback") == "fallback", "");
        string path = Path.Combine(
            Path.GetTempPath(),
            "screenbridge-check.streamDeckProfile");
        Build(path);
        try
        {
            VirtualDeckLayout layout = VirtualDeckPackage.Import(path);
            Inspect(layout);
        }
        catch (Exception error)
        {
            Check("the profile imports", false, error.Message);
        }
        finally
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
                // A leftover in the temp folder is not worth failing over.
            }
        }
        CheckActionModes();
        Console.WriteLine();
        Console.WriteLine(_failures == 0
            ? $"All {_checks} profile checks passed."
            : $"{_failures} of {_checks} profile checks FAILED.");
        return _failures == 0 ? 0 : 1;
    }

    private static void Inspect(VirtualDeckLayout layout)
    {
        // Four keys across one row: the smallest real deck that holds that
        // is the four by two, not a one-row sliver.
        Check("a sparse profile grows to a real deck size",
            layout.Columns == 4 && layout.Rows == 2,
            $"{layout.Columns} x {layout.Rows}");

        VirtualDeckPage page = layout.Pages[0];
        Check("every key is placed", page.Buttons.Count == 4,
            page.Buttons.Count.ToString());

        VirtualDeckButton? hotkey = page.Buttons.FirstOrDefault(
            button => button.Title == "Mute");
        Check("a hotkey key keeps its title and position",
            hotkey is { Column: 0, Row: 0 },
            hotkey == null ? "missing" : $"{hotkey.Column},{hotkey.Row}");
        Check("and becomes a hotkey action",
            hotkey?.Actions.FirstOrDefault()?.Type == "hotkey",
            hotkey?.Actions.FirstOrDefault()?.Type ?? "none");

        VirtualDeckButton? open = page.Buttons.FirstOrDefault(
            button => button.Title == "Notepad");
        Check("an open key carries what it opens",
            open?.Actions.FirstOrDefault()?.Type == "launch"
                && (open?.Actions[0].Value.Contains(
                    "notepad",
                    StringComparison.OrdinalIgnoreCase) ?? false),
            open?.Actions.FirstOrDefault()?.Value ?? "none");

        VirtualDeckButton? site = page.Buttons.FirstOrDefault(
            button => button.Title == "Site");
        Check("a website key carries its address",
            site?.Actions.FirstOrDefault()?.Value == "https://example.com",
            site?.Actions.FirstOrDefault()?.Value ?? "none");

        VirtualDeckButton? text = page.Buttons.FirstOrDefault(
            button => button.Title == "Sign off");
        Check("a text key types its text",
            text?.Actions.FirstOrDefault()?.Type == "text",
            text?.Actions.FirstOrDefault()?.Type ?? "none");
        Check("and presses enter when the profile said to",
            text?.Actions.Count == 2
                && text.Actions[1].Value == "ENTER",
            text == null ? "missing" : string.Join(
                " + ",
                text.Actions.Select(action => action.Type)));
    }

    private static void Build(string path)
    {
        // The shape Elgato writes: a folder per profile, a manifest inside,
        // and keys addressed by "column,row".
        const string manifest = """
        {
          "Name": "Check profile",
          "Device": { "Model": "20GAT9901", "UUID": "check" },
          "DeviceModel": "20GAT9901",
          "DeviceUUID": "check",
          "Version": "1.0",
          "Actions": {
            "0,0": {
              "UUID": "com.elgato.streamdeck.system.hotkey",
              "States": [ { "Title": "Mute", "TitleShow": true } ],
              "Settings": {
                "Hotkeys": [ {
                  "KeyCmd": false, "KeyCtrl": true, "KeyModifiers": 2,
                  "KeyShift": true, "KeyOption": false, "NativeCode": 46,
                  "QTKeyCode": 77, "VKeyCode": 77
                } ]
              }
            },
            "1,0": {
              "UUID": "com.elgato.streamdeck.system.open",
              "States": [ { "Title": "Notepad", "TitleShow": true } ],
              "Settings": { "path": "C:\\Windows\\notepad.exe" }
            },
            "2,0": {
              "UUID": "com.elgato.streamdeck.system.website",
              "States": [ { "Title": "Site", "TitleShow": true } ],
              "Settings": { "path": "https://example.com", "openInBrowser": true }
            },
            "3,0": {
              "UUID": "com.elgato.streamdeck.system.text",
              "States": [ { "Title": "Sign off", "TitleShow": true } ],
              "Settings": { "text": "Thanks!", "sendEnter": true }
            }
          }
        }
        """;
        if (File.Exists(path))
        {
            File.Delete(path);
        }
        using FileStream file = File.Create(path);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create);
        ZipArchiveEntry entry = archive.CreateEntry(
            "Check.sdProfile/manifest.json");
        using Stream stream = entry.Open();
        byte[] bytes = Encoding.UTF8.GetBytes(manifest);
        stream.Write(bytes, 0, bytes.Length);
    }

    /// <summary>
    /// Sequence waits for each action; parallel starts them together. Delay
    /// actions make the difference measurable without touching audio, a
    /// device or the network.
    /// </summary>
    private static void CheckActionModes()
    {
        VirtualDeckButton Key(string mode) => new()
        {
            ExecutionMode = mode,
            Actions =
            [
                new VirtualDeckAction { Type = "delay", Value = "300" },
                new VirtualDeckAction { Type = "delay", Value = "300" },
                new VirtualDeckAction { Type = "delay", Value = "300" },
            ],
        };
        long Run(VirtualDeckButton key)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            ScreenBridge.Host.Input.VirtualDeckActionExecutor
                .ExecuteWithStateAsync(key, null, "single", null, default)
                .GetAwaiter().GetResult();
            return clock.ElapsedMilliseconds;
        }
        long sequence = Run(Key(VirtualDeckButton.SequenceMode));
        Check("sequence waits for each action in turn", sequence >= 850, $"{sequence} ms");
        long parallel = Run(Key(VirtualDeckButton.ParallelMode));
        Check("parallel starts every action at once", parallel < 600, $"{parallel} ms");

        // A delay is still each action's own offset from the press, not a
        // pause the rest of the key sits through.
        var staggered = new VirtualDeckButton
        {
            ExecutionMode = VirtualDeckButton.ParallelMode,
            Actions =
            [
                new VirtualDeckAction { Type = "none", DelayMs = 500 },
                new VirtualDeckAction { Type = "none" },
            ],
        };
        long offsets = Run(staggered);
        Check("a delay still holds its own action back", offsets >= 450, $"{offsets} ms");

        var single = new VirtualDeckButton
        {
            ExecutionMode = VirtualDeckButton.ParallelMode,
            Actions = [new VirtualDeckAction { Type = "delay", Value = "300" }],
        };
        long alone = Run(single);
        Check("one action behaves the same in either mode", alone >= 250, $"{alone} ms");
    }

    private static void Check(string what, bool ok, string detail = "")
    {
        _checks++;
        if (!ok)
        {
            _failures++;
        }
        Console.WriteLine("  {0}  {1}{2}",
            ok ? "PASS" : "FAIL",
            what,
            ok || detail.Length == 0 ? string.Empty : "   <- " + detail);
    }
}
