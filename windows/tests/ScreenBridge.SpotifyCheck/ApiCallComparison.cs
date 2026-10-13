using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using ScreenBridge.Host.Input;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private static void InspectApiBaseline()
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        string path = @"C:\Program Files\ScreenBridge\app\host\ScreenBridge.Host.dll";
        var context = new BaselineContext(Path.GetDirectoryName(path)!);
        var assembly = context.LoadFromAssemblyPath(path);
        var type = assembly.GetType("ScreenBridge.Host.Input.SpotifyClient", true)!;
        Console.WriteLine("Baseline cache types: " + string.Join(",", assembly.GetTypes().Where(t => t.Name.Contains("Spotify")
            && t.Name.Contains("Cache")).Select(t => t.Name)));
        foreach (var method in type.GetMethods(flags).Where(m => m.Name is "GetAsync" or "PlayPauseAsync" or "ReadSnapshotAsync" or "SendAsync"))
        {
            var bodyMethod = method.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType
                .GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.NonPublic) ?? method;
            Console.WriteLine(method + "\n" + string.Join("\n", CalledMembers(bodyMethod).Where(member =>
                member.Contains("ScreenBridge.Host.Input.SpotifyClient.", StringComparison.Ordinal)
                || member.Contains("System.Net.Http.", StringComparison.Ordinal))));
        }
        context.Unload();
    }

    private static IEnumerable<string> CalledMembers(MethodInfo method)
    {
        var codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.FieldType == typeof(OpCode))
            .Select(f => (OpCode)f.GetValue(null)!).ToDictionary(code => unchecked((ushort)code.Value));
        byte[] body = method.GetMethodBody()?.GetILAsByteArray() ?? [];
        for (int offset = 0; offset < body.Length;)
        {
            ushort value = body[offset++];
            if (value == 0xfe) value = (ushort)(0xfe00 | body[offset++]);
            var code = codes[value];
            if (code.OperandType == OperandType.InlineMethod)
            {
                var member = method.Module.ResolveMethod(BitConverter.ToInt32(body, offset));
                yield return $"{code.Name} {member?.DeclaringType?.FullName}.{member?.Name}";
            }
            offset += code.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(body, offset),
                _ => 4,
            };
        }
    }
    // Verifies the installed binary's normal read flow and counts the new
    // backend's mocked HTTP. No credentials, network or real media commands.
    private sealed class BaselineContext(string folder) : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name?.StartsWith("ScreenBridge.", StringComparison.Ordinal) != true) return null;
            string path = Path.Combine(folder, name.Name + ".dll");
            return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }
    }

    private sealed class ApiComparisonClient : IDisposable
    {
        private const BindingFlags Flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly Type _client = typeof(SpotifyClient);
        private readonly HttpClient _http = new(new FakeSpotifyHandler());
        private readonly MethodInfo _get;
        internal readonly TimeSpan CacheAge;

        internal ApiComparisonClient()
        {
            Set("Http", _http);
            Set("ApiBase", Prefix + "v1/");
            Set("_localDeviceId", "device-1");
            _get = _client.GetMethod("GetAsync", Flags) ?? throw new InvalidOperationException("Baseline GET method missing.");
            CacheAge = _client.GetProperty("BackgroundReadMaxAge", Flags)?.GetValue(null) is TimeSpan age ? age : TimeSpan.Zero;
        }

        private void Set(string name, object value)
        {
            if (_client.GetProperty(name, Flags) is { } property) property.SetValue(null, value);
            else if (_client.GetField(name, Flags) is { IsInitOnly: false } field) field.SetValue(null, value);
            else throw new InvalidOperationException($"The current backend does not expose an injectable {name}; no live fallback permitted.");
        }

        internal async Task ReadAsync(string path)
        {
            object?[] arguments = _get.GetParameters().Length switch
            {
                3 => [path, "comparison-fixture", CancellationToken.None],
                4 => [path, "comparison-fixture", CancellationToken.None, CacheAge],
                _ => throw new InvalidOperationException("Unsupported GET signature."),
            };
            await (Task)_get.Invoke(null, arguments)!;
        }

        public void Dispose() => _http.Dispose();
    }

    private static async Task<int> CompareApiCallsAsync()
    {
        // The "before" side is a real pre-change binary, read with reflection.
        // It defaulted to whatever happened to be installed, which makes the
        // comparison impossible to repeat the moment a new build is deployed
        // over it -- and that is exactly when someone wants to run it.
        // SCREENBRIDGE_API_BASELINE names the binary instead.
        string baseline =
            Environment.GetEnvironmentVariable("SCREENBRIDGE_API_BASELINE")
                is { Length: > 0 } chosen
                ? chosen
                : @"C:\Program Files\ScreenBridge\app\host\ScreenBridge.Host.dll";
        InspectApiBaseline();
        // The installed binary's Http field is readonly. Verify its read path
        // statically instead of patching its field or contacting Spotify.
        var context = new BaselineContext(Path.GetDirectoryName(baseline)!);
        var assembly = context.LoadFromAssemblyPath(baseline);
        var oldClient = assembly.GetType("ScreenBridge.Host.Input.SpotifyClient", true)!;
        MethodInfo Body(MethodInfo method) => method.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType
            .GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.NonPublic) ?? method;
        const BindingFlags methods = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        string[] oldGetCalls = CalledMembers(Body(oldClient.GetMethod("GetAsync", methods)!)).ToArray();
        string[] oldToggleCalls = CalledMembers(Body(oldClient.GetMethod("PlayPauseAsync", methods)!)).ToArray();
        if (assembly.GetTypes().Any(type => type.Name.Contains("Spotify") && type.Name.Contains("Cache"))
            || oldGetCalls.Count(member => member.StartsWith("callvirt System.Net.Http.", StringComparison.Ordinal)
                && member.EndsWith(".SendAsync", StringComparison.Ordinal)) != 1
            || oldToggleCalls.Count(member => member == "call ScreenBridge.Host.Input.SpotifyClient.GetAsync") != 1
            || !oldToggleCalls.Contains("call ScreenBridge.Host.Input.SpotifyClient.SendAsync"))
            throw new InvalidOperationException("Installed baseline differs from the uncached normal-response model; counts cannot be inferred.");
        context.Unload();
        _playing = true; _paused = false; _localActive = true; _phoneActive = false;
        _trackPlaybackContext = ""; _trackListError = false; _playerFailure = 0;
        SpotifyClient.LimitStatePath = null;
        var rows = new List<object>();
        int Requests() => Seen.Count(path => path.Contains(" /v1/", StringComparison.Ordinal));
        async Task<int> RepeatReads(ApiComparisonClient[] clients, bool queue)
        {
            Seen.Clear();
            // Twenty reads within a single five-second cache window.
            for (int index = 0; index < 20; index++)
            {
                var client = clients[index % clients.Length];
                await client.ReadAsync("me/player");
                if (queue) await client.ReadAsync("me/player/queue");
            }
            return Requests();
        }
        int oldReads = 20, oldLists = 40, oldCommands = 20;
        using var current = new ApiComparisonClient();
        SpotifyClient.NotifyPlaybackChanged();
        int newReads = await RepeatReads([current], false);
        SpotifyClient.NotifyPlaybackChanged();
        int newLists = await RepeatReads([current], true);
        rows.Add(new { Scenario = "20 cloud player reads within 5 seconds", Before = oldReads, After = newReads });
        rows.Add(new { Scenario = "20 cloud player + queue reads within 5 seconds", Before = oldLists, After = newLists });

        var local = new FakeLocalMedia { Reading = new(true, "Around the World", "Daft Punk", "local:comparison",
            TimeSpan.FromSeconds(10).Ticks, TimeSpan.FromSeconds(200).Ticks, false, "off") };
        SpotifyClient.LocalMedia = local;
        SpotifyClient.DesktopApp = Desktop;
        Seen.Clear();
        for (int index = 0; index < 20; index++) await SpotifyClient.ReadSnapshotAsync(default, false);
        rows.Add(new { Scenario = "20 now-playing reads with a Windows local session", Before = oldReads, After = Requests() });
        Seen.Clear();
        for (int index = 0; index < 10; index++) await SpotifyClient.ExecuteAsync(Action("playpause", null), default);
        rows.Add(new { Scenario = "10 play/pause core actions; target already selected", Before = oldCommands, After = Requests() });
        Console.WriteLine(JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("Before: inferred from installed binary's uncached normal-success flow. After: measured with mocked HTTP and a shared in-process backend. No real Spotify requests or credentials. Cross-process IPC and full UI scheduling are not measured.");
        return 0;
    }
}
