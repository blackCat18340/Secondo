using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace ScreenBridge.Windows.Diagnostics;

public static class DiagnosticLog
{
    private const long MaximumFileBytes = 5L * 1024 * 1024;
    private const long MaximumDirectoryBytes = 50L * 1024 * 1024;
    private static readonly TimeSpan Retention = TimeSpan.FromDays(7);
    private static readonly object StateGate = new();
    private static readonly SemaphoreSlim FileGate = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters =
        {
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase),
        },
    };
    private static readonly string RunIdentifier =
        Guid.NewGuid().ToString("N");
    private static Channel<DiagnosticLogEntry>? _channel;
    private static Task? _writerTask;
    private static string _component = "Unknown";
    private static string? _defaultSessionId;
    private static string? _currentPath;
    private static int _fileSequence;
    private static DiagnosticLogLevel _minimumLevel =
        DiagnosticLogLevel.Info;

    public static string LogDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData),
        "ScreenBridge",
        "Logs");

    public static void Initialize(
        string component,
        DiagnosticLogLevel minimumLevel = DiagnosticLogLevel.Info,
        string? defaultSessionId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(component);
        lock (StateGate)
        {
            _component = SanitizeFileName(component);
            _minimumLevel = minimumLevel;
            _defaultSessionId = EmptyToNull(defaultSessionId);
            if (_channel != null)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(LogDirectory);
                RemoveExpiredFiles();
                _currentPath = CreateLogPath();
                _channel = Channel.CreateBounded<DiagnosticLogEntry>(
                    new BoundedChannelOptions(4096)
                    {
                        FullMode = BoundedChannelFullMode.DropWrite,
                        SingleReader = true,
                        SingleWriter = false,
                    });
                _writerTask = Task.Run(
                    () => WriteLoopAsync(_channel.Reader));
            }
            catch (IOException)
            {
                _channel = null;
                _writerTask = null;
            }
            catch (UnauthorizedAccessException)
            {
                _channel = null;
                _writerTask = null;
            }
        }
    }

    public static void Debug(
        string eventName,
        string message,
        DiagnosticLogContext? context = null)
    {
        Write(DiagnosticLogLevel.Debug, eventName, message, context);
    }

    public static void Info(
        string eventName,
        string message,
        DiagnosticLogContext? context = null)
    {
        Write(DiagnosticLogLevel.Info, eventName, message, context);
    }

    public static void Warning(
        string eventName,
        string message,
        DiagnosticLogContext? context = null)
    {
        Write(DiagnosticLogLevel.Warning, eventName, message, context);
    }

    public static void Error(
        string eventName,
        string message,
        Exception? error = null,
        DiagnosticLogContext? context = null)
    {
        Write(
            DiagnosticLogLevel.Error,
            eventName,
            message,
            context,
            error);
    }

    public static void Write(
        DiagnosticLogLevel level,
        string eventName,
        string message,
        DiagnosticLogContext? context = null,
        Exception? error = null)
    {
        Channel<DiagnosticLogEntry>? channel = _channel;
        if (channel == null || level < _minimumLevel)
        {
            return;
        }

        var entry = new DiagnosticLogEntry
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            Level = level,
            Component = EmptyToNull(context?.Component) ?? _component,
            Event = eventName,
            Message = message,
            ProcessId = Environment.ProcessId,
            RunId = RunIdentifier,
            SessionId = EmptyToNull(context?.SessionId)
                ?? _defaultSessionId,
            DisplaySlot = EmptyToNull(context?.DisplaySlot),
            DeviceIdHash = EmptyToNull(context?.DeviceIdHash),
            Transport = EmptyToNull(context?.Transport),
            ErrorCode = EmptyToNull(context?.ErrorCode)
                ?? (error == null ? null : $"0x{error.HResult:X8}"),
            DurationMs = context?.DurationMs,
            ExceptionType = error?.GetType().FullName,
            StackTrace = error?.ToString(),
        };
        _ = channel.Writer.TryWrite(entry);
    }

    public static string HashIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }
        byte[] hash = SHA256.HashData(
            Encoding.UTF8.GetBytes(value.Trim()));
        return Convert.ToHexString(hash.AsSpan(0, 6));
    }

    public static IReadOnlyList<DiagnosticLogEntry> ReadEntries(
        int maximumEntries = 20_000)
    {
        if (maximumEntries < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumEntries));
        }
        var entries = new List<DiagnosticLogEntry>();
        try
        {
            Directory.CreateDirectory(LogDirectory);
            foreach (FileInfo file in Directory
                         .EnumerateFiles(LogDirectory, "*.jsonl")
                         .Select(path => new FileInfo(path))
                         .OrderByDescending(file => file.LastWriteTimeUtc))
            {
                try
                {
                    using var stream = new FileStream(
                        file.FullName,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    while (reader.ReadLine() is string line)
                    {
                        if (line.Length == 0)
                        {
                            continue;
                        }
                        try
                        {
                            DiagnosticLogEntry? entry =
                                JsonSerializer.Deserialize<DiagnosticLogEntry>(
                                    line,
                                    JsonOptions);
                            if (entry != null)
                            {
                                entries.Add(entry);
                            }
                        }
                        catch (JsonException)
                        {
                        }
                    }
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }

                if (entries.Count >= maximumEntries)
                {
                    break;
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return entries
            .OrderBy(entry => entry.TimestampUtc)
            .TakeLast(maximumEntries)
            .ToArray();
    }

    public static async Task ClearAsync()
    {
        await FileGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!Directory.Exists(LogDirectory))
            {
                return;
            }
            foreach (string path in Directory.EnumerateFiles(
                         LogDirectory,
                         "*.jsonl"))
            {
                try
                {
                    File.Delete(path);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            _fileSequence++;
            _currentPath = CreateLogPath();
        }
        finally
        {
            FileGate.Release();
        }
        Info("LogsCleared", "Diagnostic logs were cleared.");
    }

    public static async Task ShutdownAsync()
    {
        Channel<DiagnosticLogEntry>? channel;
        Task? writerTask;
        lock (StateGate)
        {
            channel = _channel;
            writerTask = _writerTask;
            _channel = null;
            _writerTask = null;
        }
        if (channel == null || writerTask == null)
        {
            return;
        }
        channel.Writer.TryComplete();
        await writerTask.ConfigureAwait(false);
    }

    private static async Task WriteLoopAsync(
        ChannelReader<DiagnosticLogEntry> reader)
    {
        var batch = new List<DiagnosticLogEntry>(128);
        await foreach (DiagnosticLogEntry entry in reader.ReadAllAsync())
        {
            batch.Add(entry);
            while (batch.Count < 128 && reader.TryRead(out var next))
            {
                batch.Add(next);
            }
            if (batch.Count < 128)
            {
                await Task.Delay(40).ConfigureAwait(false);
                while (batch.Count < 128 && reader.TryRead(out var next))
                {
                    batch.Add(next);
                }
            }

            await WriteBatchAsync(batch).ConfigureAwait(false);
            batch.Clear();
        }
    }

    private static async Task WriteBatchAsync(
        IReadOnlyList<DiagnosticLogEntry> entries)
    {
        await FileGate.WaitAsync().ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(LogDirectory);
            string path = _currentPath ??= CreateLogPath();
            if (File.Exists(path)
                && new FileInfo(path).Length >= MaximumFileBytes)
            {
                _fileSequence++;
                path = _currentPath = CreateLogPath();
            }

            await using var stream = new FileStream(
                path,
                FileMode.Append,
                FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete,
                16 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var writer = new StreamWriter(
                stream,
                new UTF8Encoding(false));
            foreach (DiagnosticLogEntry entry in entries)
            {
                await writer.WriteLineAsync(
                    JsonSerializer.Serialize(entry, JsonOptions))
                    .ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        finally
        {
            FileGate.Release();
        }
    }

    private static string CreateLogPath()
    {
        string fileName = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{_component}-{DateTime.UtcNow:yyyyMMdd}-{Environment.ProcessId}-{_fileSequence:D2}.jsonl");
        return Path.Combine(LogDirectory, fileName);
    }

    private static void RemoveExpiredFiles()
    {
        DateTime threshold = DateTime.UtcNow - Retention;
        var files = Directory
            .EnumerateFiles(LogDirectory, "*.jsonl")
            .Select(path => new FileInfo(path))
            .OrderBy(file => file.LastWriteTimeUtc)
            .ToList();
        foreach (FileInfo file in files
                     .Where(file => file.LastWriteTimeUtc < threshold)
                     .ToArray())
        {
            TryDelete(file);
            files.Remove(file);
        }

        long total = files.Sum(file => file.Exists ? file.Length : 0);
        foreach (FileInfo file in files)
        {
            if (total <= MaximumDirectoryBytes)
            {
                break;
            }
            long length = file.Exists ? file.Length : 0;
            if (TryDelete(file))
            {
                total -= length;
            }
        }
    }

    private static bool TryDelete(FileInfo file)
    {
        try
        {
            file.Delete();
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? EmptyToNull(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string SanitizeFileName(string value)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        return new string(value
            .Select(character => invalid.Contains(character) ? '_' : character)
            .ToArray());
    }
}
