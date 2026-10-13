using System.Text.Json;
using ScreenBridge.Protocol;
using System.Diagnostics;

namespace ScreenBridge.Host.Input;

internal static class VirtualDeckPluginRunner
{
    private static readonly string PluginRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScreenBridge",
        "DeckPlugins");

    internal static async Task<VirtualDeckState?> ExecuteAsync(
        VirtualDeckAction action,
        StreamDeckPluginContext? pluginContext,
        CancellationToken cancellationToken)
    {
        action.Settings.TryGetValue("pluginId", out string? pluginId);
        action.Settings.TryGetValue("actionId", out string? actionId);
        if ((string.IsNullOrWhiteSpace(pluginId)
                || string.IsNullOrWhiteSpace(actionId))
            && action.Value.Split(
                '/',
                2,
                StringSplitOptions.RemoveEmptyEntries
                    | StringSplitOptions.TrimEntries) is { Length: 2 } parts)
        {
            pluginId = parts[0];
            actionId = parts[1];
        }
        if (pluginId == null
            || actionId == null
            || !ValidId(pluginId)
            || !ValidId(actionId))
        {
            throw new InvalidOperationException(
                "The Virtual Deck plugin action is incomplete.");
        }
        if (StreamDeckPluginRuntime.IsStreamDeckPlugin(pluginId))
        {
            return await StreamDeckPluginRuntime.PressAsync(
                action,
                pluginContext ?? StreamDeckPluginContext.Default,
                cancellationToken).ConfigureAwait(false);
        }
        string pluginDirectory = Path.GetFullPath(
            Path.Combine(PluginRoot, pluginId));
        string root = Path.GetFullPath(PluginRoot)
            + Path.DirectorySeparatorChar;
        if (!pluginDirectory.StartsWith(
                root,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Invalid plugin path.");
        }
        string manifestPath = Path.Combine(pluginDirectory, "manifest.json");
        PluginManifest? manifest = JsonSerializer.Deserialize<PluginManifest>(
            await File.ReadAllTextAsync(manifestPath, cancellationToken)
                .ConfigureAwait(false),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (manifest == null
            || !manifest.Id.Equals(pluginId, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(manifest.Executable)
            || !manifest.Actions.Any(action => action.Id.Equals(
                actionId,
                StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException("Invalid Deck plugin manifest.");
        }
        string executable = Path.GetFullPath(
            Path.Combine(pluginDirectory, manifest.Executable));
        if (!executable.StartsWith(
                pluginDirectory + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase)
            || !File.Exists(executable))
        {
            throw new FileNotFoundException(
                "Deck plugin executable was not found.",
                executable);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = pluginDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException(
                "Unable to start the Deck plugin.");
        string request = JsonSerializer.Serialize(new
        {
            type = "keyDown",
            action = actionId,
            value = action.Value,
            settings = action.Settings,
        });
        await process.StandardInput.WriteLineAsync(request)
            .ConfigureAwait(false);
        process.StandardInput.Close();
        Task<string> outputTask = process.StandardOutput.ReadToEndAsync(
            cancellationToken);
        Task<string> errorTask = process.StandardError.ReadToEndAsync(
            cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        string output = await outputTask.ConfigureAwait(false);
        string error = await errorTask.ConfigureAwait(false);
        if (output.Length > 2 * 1024 * 1024 || error.Length > 64 * 1024)
        {
            throw new InvalidDataException(
                "Deck plugin output exceeded the permitted size.");
        }
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                error.Length == 0
                    ? $"Deck plugin exited with code {process.ExitCode}."
                    : error.Trim());
        }
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }
        VirtualDeckState? state = JsonSerializer.Deserialize<VirtualDeckState>(
            output,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (state == null
            || state.Title.Length > 80
            || state.Icon.Length > 160
            || state.Color.Length > 16
            || state.IconData.Length > 2 * 1024 * 1024)
        {
            throw new InvalidDataException(
                "Deck plugin returned an invalid state.");
        }
        return state;
    }

    private static bool ValidId(string value)
    {
        return value.Length is > 0 and <= 100
            && value.All(character =>
                char.IsAsciiLetterOrDigit(character)
                || character is '.' or '-' or '_');
    }

    private sealed class PluginManifest
    {
        public string Id { get; set; } = string.Empty;
        public string Executable { get; set; } = string.Empty;
        public List<PluginAction> Actions { get; set; } = [];
    }

    private sealed class PluginAction
    {
        public string Id { get; set; } = string.Empty;
    }
}
