using System.Diagnostics;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using ScreenBridge.Audio;

internal static class LiveMicrophoneDemo
{
    internal static int? TrustedTrialProcessId { get; set; }
    internal static async Task<bool> RunAsync(string[] args)
    {
        if (args.Length is 3 or 4 && args[0] == "--injection-check")
        {
            int? master = args.Length == 4 ? int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture) : null;
            await CheckInjectionAsync(args[1], args[2], master);
            return true;
        }
        if (args.Length == 3 && args[0] == "--microphone-level")
        {
            float level = float.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture);
            if (!float.IsFinite(level) || level is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(args));
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDevice(args[1]);
            float before = device.AudioEndpointVolume.MasterVolumeLevelScalar;
            device.AudioEndpointVolume.MasterVolumeLevelScalar = level;
            Console.WriteLine(JsonSerializer.Serialize(new { Id = device.ID, Before = before, After = device.AudioEndpointVolume.MasterVolumeLevelScalar }));
            return true;
        }
        if (args.Length == 1 && args[0] == "--devices")
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Playback = AudioEndpointCatalog.PlaybackDevices(),
                Recording = AudioEndpointCatalog.RecordingDevices(),
                RecordingState = DescribeRecording(),
                DefaultPlayback = DescribeDefaultPlayback(),
            }));
            return true;
        }
        if (args.Length == 2 && args[0] == "--speaker-check")
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            using var player = new WasapiPlayerBuilder().WithDevice(device)
                .WithSharedMode().WithEventSync().WithLatency(35).WithLowLatency(false)
                .WithRawMode().Build();
            var signal = new SignalGenerator(48000, 2) { Frequency = 660, Gain = 0.15, Type = SignalGeneratorType.Sin };
            player.Init(signal.ToWaveProvider());
            Exception? error = null;
            player.PlaybackStopped += (_, stopped) => error = stopped.Exception;
            player.Play();
            await Task.Delay(2500);
            player.Stop();
            string json = JsonSerializer.Serialize(new { Device = DescribeDefaultPlayback(), RawRender = true, MicrophoneUsed = false, Error = error?.Message });
            await File.WriteAllTextAsync(args[1], json);
            Console.WriteLine(json);
            if (error is not null) throw error;
            return true;
        }
        if (args.Length is not (3 or 4) || args[0] is not ("--listen-demo" or "--voice-listen")) return false;
        bool inject = args[0] == "--listen-demo";
        float? restoreVolume = args.Length == 4 ? float.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture) : null;
        if (restoreVolume is { } restore && (!float.IsFinite(restore) || restore is < 0 or > 1))
            throw new ArgumentOutOfRangeException(nameof(args), "Invalid restoration volume.");

        string evidence = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(evidence);
        var injection = new ApoSoundboardInjection(TrustedTrialProcessId);
        ApoAudioStatus attached = inject ? await injection.ConfigureAsync(args[2])
            : new(true, true, args[2], AudioEndpointCatalog.RecordingDevices().Single(device => device.Id == args[2]).Name, null, 0, 0, 0);
        if (!attached.Available || !attached.Attached)
            throw new InvalidOperationException(attached.Error ?? "Microphone APO is unavailable.");

        using var endpoints = new MMDeviceEnumerator();
        using var outputDevice = endpoints.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        using var inputDevice = endpoints.GetDevice(args[2]);
        using var inputLevel = new TemporaryMicrophoneLevel(inputDevice, evidence, restoreVolume);

        // The only player input is the real microphone capture AFTER Windows
        // processing. Sound effects are sent exclusively into the APO service.
        using var microphone = new MicrophoneSource(args[2], 0.4f, communicationsMode: true);
        using var output = new WasapiPlayerBuilder().WithDevice(outputDevice)
            .WithSharedMode().WithEventSync().WithLatency(35).WithLowLatency(false)
            .WithRawMode().Build();
        var measured = new MeasuredProvider(microphone.Provider);
        output.Init(new PeakLimiterSampleProvider(measured).ToWaveProvider());
        Exception? playbackError = null;
        output.PlaybackStopped += (_, eventArgs) => playbackError = eventArgs.Exception;

        float[] notes = new float[48000 * 2];
        int[] frequencies = [523, 659, 784, 1047];
        for (int frame = 0; frame < 48000; ++frame)
        {
            int note = frame / 12000;
            double t = frame % 12000 / 48000d;
            double envelope = Math.Min(1, t / 0.012) * Math.Max(0, 1 - t / 0.25);
            float sample = (float)(0.3 * envelope * Math.Sin(2 * Math.PI * frequencies[note] * t));
            notes[frame * 2] = notes[frame * 2 + 1] = sample;
        }
        string clipPath = Path.Combine(evidence, "demo-chime.wav");
        using (var writer = new WaveFileWriter(clipPath, WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)))
            writer.WriteSamples(notes, 0, notes.Length);
        CachedAudioClip clip = CachedAudioClip.Load(clipPath);

        int plays = 0;
        var elapsed = Stopwatch.StartNew();
        try
        {
            output.Play();
            await SaveAsync("listening.json", new
            {
                StartedUtc = DateTime.UtcNow,
                DurationSeconds = 45,
                Microphone = attached.EndpointName,
                MicrophoneId = args[2],
                CaptureMode = "Communications",
                CaptureFormat = microphone.CaptureFormat.ToString(),
                Injection = inject,
                OriginalMicrophoneVolume = inputLevel.OriginalVolume,
                CurrentMicrophoneVolume = inputDevice.AudioEndpointVolume.MasterVolumeLevelScalar,
                Playback = outputDevice.FriendlyName,
                PlaybackState = DescribeDefaultPlayback(),
                RawRender = true,
                Route = "Original microphone post-APO capture -> Windows default playback only",
                SeparateEffectPlayback = false,
                MicrophoneAudioSaved = false,
            });
            Console.WriteLine($"Listening: {attached.EndpointName} -> {outputDevice.FriendlyName}, 45 seconds");
            for (int second = 0; second < 45; ++second)
            {
                if (File.Exists(Path.Combine(evidence, "stop.request"))) break;
                if (playbackError is not null) throw new InvalidOperationException("Live playback stopped.", playbackError);
                if (inject && second >= 3 && (second - 3) % 7 == 0)
                {
                    await injection.PlayAsync(clip, 1, CancellationToken.None);
                    ++plays;
                }
                await Task.Delay(1000);
            }
        }
        finally
        {
            output.Stop();
            if (inject) await injection.StopAsync();
            await SaveAsync("listening-result.json", new
            {
                CompletedUtc = DateTime.UtcNow,
                DurationSeconds = elapsed.Elapsed.TotalSeconds,
                ChimePlays = plays,
                CaptureSamples = measured.Samples,
                CapturePeak = measured.Peak,
                Status = inject ? await injection.StatusAsync() : null,
                MicrophoneAudioSaved = false,
                Error = playbackError?.Message,
            });
        }
        return true;

        Task SaveAsync(string name, object value) => File.WriteAllTextAsync(Path.Combine(evidence, name),
            JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
    }

    private sealed class TemporaryMicrophoneLevel : IDisposable
    {
        private readonly MMDevice _device;
        private readonly string _evidence;
        private readonly bool _changed;
        private readonly float _restoreVolume;
        private readonly float _appliedVolume;
        internal float OriginalVolume { get; }

        internal TemporaryMicrophoneLevel(MMDevice device, string evidence, float? restoreVolume)
        {
            _device = device;
            _evidence = Path.Combine(evidence, "temporary-microphone-level.json");
            OriginalVolume = device.AudioEndpointVolume.MasterVolumeLevelScalar;
            _changed = OriginalVolume < 0.01f;
            _restoreVolume = restoreVolume ?? OriginalVolume;
            _appliedVolume = _changed ? 0.5f : OriginalVolume;
            Save(false, null);
            if (_changed) device.AudioEndpointVolume.MasterVolumeLevelScalar = 0.5f;
        }

        public void Dispose()
        {
            try
            {
                // Preserve a manual adjustment made by the user during playback.
                if (Math.Abs(_device.AudioEndpointVolume.MasterVolumeLevelScalar - _appliedVolume) < 0.005f)
                    _device.AudioEndpointVolume.MasterVolumeLevelScalar = _restoreVolume;
                Save(true, null);
            }
            catch (Exception error)
            {
                Save(false, error.Message);
            }
        }

        private void Save(bool released, string? error) => File.WriteAllText(_evidence,
            JsonSerializer.Serialize(new { EndpointId = _device.ID, OriginalVolume, AppliedVolume = _appliedVolume, RestoreVolume = _restoreVolume,
                Changed = _changed, Released = released, Error = error }));
    }

    private static async Task CheckInjectionAsync(string endpointId, string mode, int? master = null)
    {
        if (mode is not ("default" or "communications" or "raw"))
            throw new ArgumentException("Capture mode must be default, communications or raw.");
        if (master is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(master));
        var client = new ApoAudioClient(TrustedTrialProcessId);
        ApoAudioStatus before = await client.SendAsync(0);
        if (!before.Available || !before.Attached || !before.EndpointId.Equals(endpointId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The audio service is not attached to the requested original microphone.");

        const int rate = 48000;
        const double frequency = 997;
        const float amplitude = 0.15f;
        using var microphone = new MicrophoneSource(endpointId, 1, mode == "communications", mode == "raw");
        var buffer = new float[rate / 10 * 2];
        var baseline = await MeasureAsync(600);
        var tone = new float[rate * 2];
        for (int frame = 0; frame < rate; frame++)
            tone[frame * 2] = tone[frame * 2 + 1] = amplitude * (float)Math.Sin(frame * 2 * Math.PI * frequency / rate);
        (float Peak, double Tone, double Rms) measured;
        try
        {
            if (master.HasValue)
            {
                ApoAudioStatus changed = await client.SendAsync(4, masterVolume: master.Value);
                if (!changed.Available) throw new InvalidOperationException(changed.Error);
            }
            ApoAudioStatus sent = await client.SendAsync(1, tone);
            if (!sent.Available) throw new InvalidOperationException(sent.Error);
            measured = await MeasureAsync(2200);
        }
        finally
        {
            try { _ = await client.SendAsync(2); }
            finally
            {
                if (master.HasValue) _ = await client.SendAsync(4, masterVolume: SoundboardDeviceStore.Load().MasterVolume);
            }
        }
        ApoAudioStatus after = await client.SendAsync(0);
        double ratio = measured.Tone / amplitude;
        bool detected = measured.Tone > Math.Max(0.025, baseline.Tone * 4);
        bool levelMatches = master.HasValue ? Math.Abs(ratio - master.Value / 100d) < 0.08 : detected;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            EndpointId = endpointId, CaptureMode = mode, CaptureFormat = microphone.CaptureFormat.ToString(),
            Frequency = frequency, InjectedAmplitude = amplitude,
            BaselinePeak = baseline.Peak, BaselineToneAmplitude = baseline.Tone,
            CapturedPeak = measured.Peak, CapturedToneAmplitude = measured.Tone, CapturedRms = measured.Rms,
            CapturedToInjectedRatio = ratio, InjectedToneDetected = detected,
            MasterVolume = master, MasterLevelMatches = levelMatches,
            NoSpeakerPlayback = true, MicrophoneVolumeChanged = false, AudioSaved = false,
            Before = before, After = after,
        }));
        if (!levelMatches) Environment.ExitCode = 2;

        async Task<(float Peak, double Tone, double Rms)> MeasureAsync(int milliseconds)
        {
            var watch = Stopwatch.StartNew();
            float peak = 0;
            double strongest = 0, maximumRms = 0;
            while (watch.ElapsedMilliseconds < milliseconds)
            {
                await Task.Delay(100);
                int read = microphone.Provider.Read(buffer);
                double sine = 0, cosine = 0, squares = 0;
                int frames = read / 2;
                for (int frame = 0; frame < frames; frame++)
                {
                    float value = (buffer[frame * 2] + buffer[frame * 2 + 1]) * 0.5f;
                    peak = Math.Max(peak, Math.Abs(value));
                    double phase = frame * 2 * Math.PI * frequency / rate;
                    sine += value * Math.Sin(phase);
                    cosine += value * Math.Cos(phase);
                    squares += value * value;
                }
                if (frames == 0) continue;
                strongest = Math.Max(strongest, 2 * Math.Sqrt(sine * sine + cosine * cosine) / frames);
                maximumRms = Math.Max(maximumRms, Math.Sqrt(squares / frames));
            }
            return (peak, strongest, maximumRms);
        }
    }

    private static object DescribeDefaultPlayback()
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        using var client = device.CreateAudioClient();
        return new
        {
            Id = device.ID,
            Name = device.FriendlyName,
            Muted = device.AudioEndpointVolume.Mute,
            Volume = device.AudioEndpointVolume.MasterVolumeLevelScalar,
            MixFormat = client.MixFormat.ToString(),
        };
    }

    private static object[] DescribeRecording()
    {
        using var enumerator = new MMDeviceEnumerator();
        var devices = new List<object>();
        foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            using (device)
                devices.Add(new { Id = device.ID, Name = device.FriendlyName,
                    Muted = device.AudioEndpointVolume.Mute, Volume = device.AudioEndpointVolume.MasterVolumeLevelScalar });
        }
        return devices.ToArray();
    }

    private sealed class MeasuredProvider(ISampleProvider source) : ISampleProvider
    {
        internal long Samples { get; private set; }
        internal float Peak { get; private set; }
        public WaveFormat WaveFormat => source.WaveFormat;
        public int Read(Span<float> buffer)
        {
            int read = source.Read(buffer);
            Samples += read;
            foreach (float sample in buffer[..read]) Peak = Math.Max(Peak, Math.Abs(sample));
            return read;
        }
    }
}
