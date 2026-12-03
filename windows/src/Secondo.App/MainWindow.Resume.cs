using System.Windows.Threading;
using Microsoft.Win32;

namespace Secondo.App;

/// <summary>
/// Bringing a session back after something took it away.
/// </summary>
/// <remarks>
/// Every competing second-screen app is marked down for the same three
/// things: the link drops and stays dropped, the PC sleeps and wakes with
/// nothing on the tablet, and the app is reopened to a blank list. None of
/// them are about picture quality. A session that came up once can come up
/// again on its own, so this remembers how each one was started and replays
/// it, backing off so a device that is genuinely gone is not hammered.
/// </remarks>
public partial class MainWindow
{
    /// <summary>How long to wait before each attempt. The last value repeats.</summary>
    private static readonly TimeSpan[] ResumeBackoff =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(30),
    ];

    /// <summary>
    /// Roughly five minutes of trying. Past that the device is off, out of
    /// range or unplugged, and retrying forever only burns battery and fills
    /// the log.
    /// </summary>
    private const int MaximumResumeAttempts = 15;

    /// <summary>How long to wait before attempt number <paramref name="attempt"/>,
    /// counting from zero. The longest wait repeats from then on.</summary>
    internal static TimeSpan ResumeDelayFor(int attempt) =>
        ResumeBackoff[Math.Clamp(attempt, 0, ResumeBackoff.Length - 1)];

    /// <summary>
    /// Where the live-session list is kept. The UI harness points this at a
    /// throwaway file so a check cannot overwrite what the user had running.
    /// </summary>
    internal static string? ResumeKeysTargetPath { get; set; }

    private readonly Dictionary<string, Func<Task>> _resumePlans =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, int> _resumeAttempts =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _resuming =
        new(StringComparer.OrdinalIgnoreCase);

    private bool _powerHooked;

    /// <summary>
    /// Records how to start this session again. Called once a session is
    /// actually running, so a start that failed is not replayed.
    /// </summary>
    private void RememberSession(string sessionKey, Func<Task> restart)
    {
        _resumePlans[sessionKey] = restart;
        _resumeAttempts.Remove(sessionKey);
        HookPowerEvents();
        SaveResumeKeys();
    }

    /// <summary>Stopping a session on purpose means not bringing it back.</summary>
    private void ForgetSession(string sessionKey)
    {
        _resumePlans.Remove(sessionKey);
        _resumeAttempts.Remove(sessionKey);
        SaveResumeKeys();
    }

    /// <summary>
    /// The session went away without being asked to. Try again, later each
    /// time, until it comes back or the attempts run out.
    /// </summary>
    private void ScheduleResume(string sessionKey)
    {
        if (_closing || !_resumePlans.ContainsKey(sessionKey)) return;
        int attempt = _resumeAttempts.TryGetValue(sessionKey, out int previous)
            ? previous
            : 0;
        if (attempt >= MaximumResumeAttempts)
        {
            DiagnosticLog.Warning(
                "SessionResumeGaveUp",
                $"Gave up bringing '{sessionKey}' back after "
                    + $"{MaximumResumeAttempts} attempts.");
            ForgetSession(sessionKey);
            return;
        }
        _resumeAttempts[sessionKey] = attempt + 1;
        TimeSpan wait = ResumeDelayFor(attempt);
        DiagnosticLog.Info(
            "SessionResumeScheduled",
            $"'{sessionKey}' dropped; trying again in {wait.TotalSeconds:0}s "
                + $"(attempt {attempt + 1} of {MaximumResumeAttempts}).");
        var timer = new DispatcherTimer { Interval = wait };
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            await ResumeSessionAsync(sessionKey);
        };
        timer.Start();
    }

    private async Task ResumeSessionAsync(string sessionKey)
    {
        if (_closing
            || !_resumePlans.TryGetValue(sessionKey, out Func<Task>? restart)
            || HasActiveStream(sessionKey)
            || !_resuming.Add(sessionKey))
        {
            return;
        }
        try
        {
            await restart();
            // A start that returns without a running session has not
            // recovered anything; the exit handler schedules the next try.
            if (HasActiveStream(sessionKey))
            {
                _resumeAttempts.Remove(sessionKey);
                DiagnosticLog.Info("SessionResumed", $"'{sessionKey}' is back.");
            }
            else
            {
                ScheduleResume(sessionKey);
            }
        }
        catch (Exception error)
        {
            DiagnosticLog.Warning(
                "SessionResumeFailed",
                $"'{sessionKey}' could not be brought back: {error.Message}");
            ScheduleResume(sessionKey);
        }
        finally
        {
            _resuming.Remove(sessionKey);
        }
    }

    /// <summary>
    /// Waking is not a drop with a delay: the sockets died minutes ago and
    /// the backoff from before the sleep is meaningless, so the count starts
    /// over and every remembered session is tried at once.
    /// </summary>
    private void HookPowerEvents()
    {
        if (_powerHooked) return;
        _powerHooked = true;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Closed += (_, _) => SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs args)
    {
        _ = sender;
        if (args.Mode != PowerModes.Resume) return;
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(async () =>
            {
                if (_closing) return;
                DiagnosticLog.Info(
                    "PowerResume",
                    "Windows woke up; bringing sessions back.");
                foreach (string sessionKey in _resumePlans.Keys.ToArray())
                {
                    _resumeAttempts.Remove(sessionKey);
                    if (HasActiveStream(sessionKey))
                    {
                        // The host survived the sleep on paper but its socket
                        // did not; stopping it first makes the restart real.
                        await StopHostForResumeAsync(sessionKey);
                    }
                    await ResumeSessionAsync(sessionKey);
                }
            }));
    }

    /// <summary>
    /// Ends a session without forgetting it, so the resume that follows is
    /// not mistaken for the user switching it off.
    /// </summary>
    private async Task StopHostForResumeAsync(string sessionKey)
    {
        Func<Task>? plan = _resumePlans.TryGetValue(sessionKey, out Func<Task>? restart)
            ? restart
            : null;
        await StopStreamingAsync(sessionKey);
        if (plan != null) _resumePlans[sessionKey] = plan;
    }

    // ---- what was running last time -------------------------------------

    private static string ResumeKeysPath =>
        ResumeKeysTargetPath ?? JsonStore.PathFor("live-sessions.json");

    private void SaveResumeKeys()
    {
        try
        {
            JsonStore.Write(
                ResumeKeysPath,
                new LiveSessionsData { Sessions = [.. _resumePlans.Keys] });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            DiagnosticLog.Warning(
                "LiveSessionsNotSaved",
                $"Could not record which sessions were live: {error.Message}");
        }
    }

    /// <summary>
    /// The sessions that were live when the app last closed. They are started
    /// through the same path a dropped session takes, so a device that is not
    /// plugged in or awake yet is simply retried rather than reported broken.
    /// </summary>
    private IReadOnlyList<string> LastLiveSessions()
    {
        LiveSessionsData? data = JsonStore.Read<LiveSessionsData>(ResumeKeysPath);
        return data?.Sessions ?? [];
    }

    /// <summary>
    /// Starts what was live when the app last closed. Each one goes through
    /// the same retry the dropped sessions use, so a tablet that is not
    /// plugged in or awake yet is waited for rather than reported broken.
    /// </summary>
    private async Task RestoreLastSessionsAsync()
    {
        foreach (string sessionKey in LastLiveSessions())
        {
            if (_closing || HasActiveStream(sessionKey)) continue;
            Func<Task>? restart = PlanFor(sessionKey);
            if (restart == null) continue;
            _resumePlans[sessionKey] = restart;
            _resumeAttempts.Remove(sessionKey);
            HookPowerEvents();
            await ResumeSessionAsync(sessionKey);
        }
    }

    /// <summary>
    /// How to start a session named only by its key, from what the settings
    /// stores already remember. Null when the thing it named is gone — a
    /// media panel that was deleted, a display that no longer exists.
    /// </summary>
    private Func<Task>? PlanFor(string sessionKey)
    {
        if (sessionKey.Equals(TouchpadSessionKey, StringComparison.OrdinalIgnoreCase))
            return () => StartTouchpadAsync(_touchpadPreference);
        if (sessionKey.Equals(VirtualDeckSessionKey, StringComparison.OrdinalIgnoreCase))
            return () => StartVirtualDeckAsync(_virtualDeckPreference);
        if (IsMediaPanelSession(sessionKey))
        {
            MediaPanelPreference? panel = _mediaPanelPreferences.FirstOrDefault(
                preference => MediaPanelSessionKey(preference.Id)
                    .Equals(sessionKey, StringComparison.OrdinalIgnoreCase));
            return panel == null ? null : () => StartSavedMediaPanelAsync(panel.Id);
        }
        // Not a display. Bringing one back means creating the virtual screen
        // again, which rearranges the desktop; doing that unasked at login is
        // worse than leaving it to a click. A display that drops while it is
        // running still comes back, because its plan is already in hand.
        return null;
    }

    private sealed class LiveSessionsData
    {
        public List<string> Sessions { get; set; } = [];
    }
}
