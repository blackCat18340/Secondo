using System.Windows.Threading;
using Microsoft.Win32;

namespace Secondo.App;

public partial class MainWindow
{
    private static readonly TimeSpan[] ResumeBackoff =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(30),
    ];

    private const int MaximumResumeAttempts = 15;

    internal static TimeSpan ResumeDelayFor(int attempt) =>
        ResumeBackoff[Math.Clamp(attempt, 0, ResumeBackoff.Length - 1)];

    internal static string? ResumeKeysTargetPath { get; set; }

    private readonly Dictionary<string, Func<Task>> _resumePlans =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, int> _resumeAttempts =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _resuming =
        new(StringComparer.OrdinalIgnoreCase);

    private bool _powerHooked;

    private void RememberSession(string sessionKey, Func<Task> restart)
    {
        _resumePlans[sessionKey] = restart;
        _resumeAttempts.Remove(sessionKey);
        HookPowerEvents();
        SaveResumeKeys();
    }

    private void ForgetSession(string sessionKey)
    {
        _resumePlans.Remove(sessionKey);
        _resumeAttempts.Remove(sessionKey);
        SaveResumeKeys();
    }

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
                        await StopHostForResumeAsync(sessionKey);
                    }
                    await ResumeSessionAsync(sessionKey);
                }
            }));
    }

    private async Task StopHostForResumeAsync(string sessionKey)
    {
        Func<Task>? plan = _resumePlans.TryGetValue(sessionKey, out Func<Task>? restart)
            ? restart
            : null;
        await StopStreamingAsync(sessionKey);
        if (plan != null) _resumePlans[sessionKey] = plan;
    }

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

    private IReadOnlyList<string> LastLiveSessions()
    {
        LiveSessionsData? data = JsonStore.Read<LiveSessionsData>(ResumeKeysPath);
        return data?.Sessions ?? [];
    }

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
        return null;
    }

    private sealed class LiveSessionsData
    {
        public List<string> Sessions { get; set; } = [];
    }
}
