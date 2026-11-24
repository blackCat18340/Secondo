using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using ScreenBridge.App;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    /// <summary>
    /// What happens to a session when nobody asked for it to end: the link
    /// drops, Windows sleeps, or the app is closed and opened again. The
    /// live-session file is pointed at the output folder, so a run cannot
    /// disturb what the user actually had running.
    /// </summary>
    private static int CheckSessionResume(string output)
    {
        Directory.CreateDirectory(output);
        MainWindow.ResumeKeysTargetPath = Path.Combine(output, "live-sessions.json");
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        string Constant(string name) => (string)typeof(MainWindow)
            .GetField(name, BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null)!;
        string touchpadKey = Constant("TouchpadSessionKey");
        string mediaPrefix = Constant("MediaPanelSessionPrefix");
        int checks = 0;
        int failures = 0;

        void Check(string what, bool ok, string detail = "")
        {
            checks++;
            if (!ok) failures++;
            Console.WriteLine("  {0}  {1}{2}", ok ? "PASS" : "FAIL", what,
                ok || detail.Length == 0 ? string.Empty : "   <- " + detail);
        }

        // Each attempt waits longer than the last, and the longest repeats
        // rather than growing without end.
        TimeSpan[] waits = [.. Enumerable.Range(0, 8).Select(MainWindow.ResumeDelayFor)];
        Check("every wait is at least as long as the one before",
            waits.Zip(waits.Skip(1)).All(pair => pair.Second >= pair.First),
            string.Join(", ", waits.Select(wait => wait.TotalSeconds + "s")));
        Check("the first try is quick and the longest wait is capped",
            waits[0] <= TimeSpan.FromSeconds(2)
            && waits[^1] == waits[4]
            && waits[^1] <= TimeSpan.FromSeconds(30),
            $"{waits[0].TotalSeconds}s … {waits[^1].TotalSeconds}s");
        Check("a run of attempts is minutes, not seconds or hours",
            Enumerable.Range(0, 15).Select(MainWindow.ResumeDelayFor)
                .Aggregate(TimeSpan.Zero, (total, wait) => total + wait)
                is { TotalMinutes: > 2 and < 15 });

        // Preview-only: no host process is hunted for or launched, so the
        // check stays inside the resume bookkeeping.
        var window = new MainWindow(true)
        {
            Left = -4000, Top = -4000, ShowInTaskbar = false, Width = 1200, Height = 800,
        };
        try
        {
            window.Show(); Pump();
            var plans = (IDictionary)typeof(MainWindow)
                .GetField("_resumePlans", Hidden)!.GetValue(window)!;
            var attempts = (IDictionary)typeof(MainWindow)
                .GetField("_resumeAttempts", Hidden)!.GetValue(window)!;
            void Remember(string key) => typeof(MainWindow)
                .GetMethod("RememberSession", Hidden)!
                .Invoke(window, [key, (Func<Task>)(() => Task.CompletedTask)]);
            void Forget(string key) => typeof(MainWindow)
                .GetMethod("ForgetSession", Hidden)!.Invoke(window, [key]);
            void Schedule(string key) => typeof(MainWindow)
                .GetMethod("ScheduleResume", Hidden)!.Invoke(window, [key]);
            string[] Saved() =>
                File.Exists(MainWindow.ResumeKeysTargetPath!)
                    ? [.. System.Text.Json.JsonDocument
                        .Parse(File.ReadAllText(MainWindow.ResumeKeysTargetPath!))
                        .RootElement.GetProperty("Sessions")
                        .EnumerateArray().Select(entry => entry.GetString()!)]
                    : [];

            Check("nothing is remembered before a session runs", plans.Count == 0);

            Remember(touchpadKey);
            Check("a running session is remembered", plans.Count == 1 && plans.Contains(touchpadKey));
            Check("what is running is written down for next launch",
                Saved().SequenceEqual([touchpadKey]), string.Join(",", Saved()));

            // A drop the user did not ask for is worth chasing, and each
            // chase counts so the attempts can run out.
            Schedule(touchpadKey);
            Check("a dropped session is queued to come back",
                attempts.Contains(touchpadKey) && (int)attempts[touchpadKey]! == 1);
            Schedule(touchpadKey);
            Check("each try counts towards giving up", (int)attempts[touchpadKey]! == 2);

            // Switching it off on purpose is the one case that must not come
            // back, and it must not be waiting for next launch either.
            Forget(touchpadKey);
            Check("stopping on purpose forgets the session", plans.Count == 0);
            Check("stopping on purpose clears the next-launch list", Saved().Length == 0);
            Schedule(touchpadKey);
            Check("a forgotten session is not brought back",
                !attempts.Contains(touchpadKey));

            // Attempts are finite: a tablet that is off should not be chased
            // forever.
            Remember(touchpadKey);
            for (int attempt = 0; attempt < 40 && plans.Contains(touchpadKey); attempt++)
            {
                Schedule(touchpadKey);
            }
            Check("a session that never comes back is eventually let go",
                !plans.Contains(touchpadKey));

            // Only what can actually be started again is restored at launch.
            var planFor = typeof(MainWindow).GetMethod("PlanFor", Hidden)!;
            Check("the touchpad can be restored at launch",
                planFor.Invoke(window, [touchpadKey]) != null);
            Check("a deleted media panel is not restored",
                planFor.Invoke(window, [mediaPrefix + "does-not-exist"]) == null);
            Check("a display is not recreated unasked at launch",
                planFor.Invoke(window, [@"\\.\DISPLAY7"]) == null);
        }
        finally
        {
            window.Close(); Pump();
            MainWindow.ResumeKeysTargetPath = null;
        }

        Console.WriteLine();
        Console.WriteLine(failures == 0
            ? $"All {checks} session-resume checks passed."
            : $"{failures} of {checks} session-resume checks FAILED.");
        return failures == 0 ? 0 : 1;
    }
}
