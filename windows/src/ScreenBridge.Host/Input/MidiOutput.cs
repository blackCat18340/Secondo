using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ScreenBridge.Host.Input;

/// <summary>
/// Sends MIDI to a port on this machine, for the lighting desks, mixers and
/// music software that listen for it. Windows has had this in winmm since
/// forever; no package needed.
/// </summary>
internal static class MidiOutput
{
    private static readonly Lock Gate = new();
    private static nint _handle;
    private static int _openPort = -1;

    /// <summary>The ports this machine can send to, in the order winmm lists them.</summary>
    internal static IReadOnlyList<string> Ports()
    {
        var names = new List<string>();
        uint count = midiOutGetNumDevs();
        for (uint index = 0; index < count; index++)
        {
            var caps = new MidiOutCaps();
            if (midiOutGetDevCaps(
                    (nint)index,
                    ref caps,
                    (uint)Marshal.SizeOf<MidiOutCaps>()) == 0)
            {
                names.Add(caps.Name);
            }
        }
        return names;
    }

    /// <summary>
    /// Sends one message. <paramref name="kind"/> is note, cc or program;
    /// the numbers are the channel and the two data bytes, written as a
    /// deck key would carry them.
    /// </summary>
    internal static string Send(
        string port,
        string kind,
        int channel,
        int first,
        int second)
    {
        int index = Resolve(port);
        byte status = kind.Trim().ToLowerInvariant() switch
        {
            "noteon" or "note" => 0x90,
            "noteoff" => 0x80,
            "cc" or "control" => 0xB0,
            "program" => 0xC0,
            _ => throw new InvalidOperationException(
                $"'{kind}' is not a MIDI message; use note, noteoff, cc or "
                + "program."),
        };
        byte wire = (byte)(status | (byte)Math.Clamp(channel - 1, 0, 15));
        byte data1 = (byte)Math.Clamp(first, 0, 127);
        byte data2 = (byte)Math.Clamp(second, 0, 127);
        uint message = status == 0xC0
            ? (uint)(wire | (data1 << 8))
            : (uint)(wire | (data1 << 8) | (data2 << 16));

        lock (Gate)
        {
            Open(index);
            uint result = midiOutShortMsg(_handle, message);
            if (result != 0)
            {
                throw new InvalidOperationException(
                    $"The MIDI port would not take the message (error {result}).");
            }
        }
        // A note that is never released hangs; the deck's key is a tap.
        if (status == 0x90)
        {
            byte release = (byte)(0x80 | (byte)Math.Clamp(channel - 1, 0, 15));
            _ = System.Threading.Tasks.Task.Delay(120).ContinueWith(
                waited =>
                {
                    _ = waited;
                    try
                    {
                        lock (Gate)
                        {
                            if (_openPort == index)
                            {
                                _ = midiOutShortMsg(
                                    _handle,
                                    (uint)(release | (data1 << 8)));
                            }
                        }
                    }
                    catch (Exception)
                    {
                        // The port went away; nothing to release.
                    }
                },
                System.Threading.Tasks.TaskScheduler.Default);
        }
        return Ports().Count > index ? Ports()[index] : "MIDI";
    }

    private static int Resolve(string port)
    {
        IReadOnlyList<string> ports = Ports();
        if (ports.Count == 0)
        {
            throw new InvalidOperationException(
                "This machine has no MIDI output ports. A virtual port such "
                + "as loopMIDI gives you one.");
        }
        string wanted = port.Trim();
        if (wanted.Length == 0)
        {
            return 0;
        }
        if (int.TryParse(
                wanted,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int number)
            && number >= 0
            && number < ports.Count)
        {
            return number;
        }
        for (int index = 0; index < ports.Count; index++)
        {
            if (ports[index].Contains(
                    wanted,
                    StringComparison.CurrentCultureIgnoreCase))
            {
                return index;
            }
        }
        throw new InvalidOperationException(
            $"No MIDI port is called '{port}'. This machine has: "
            + string.Join(", ", ports));
    }

    private static void Open(int index)
    {
        if (_openPort == index && _handle != 0)
        {
            return;
        }
        Close();
        uint result = midiOutOpen(out _handle, (nint)index, 0, 0, 0);
        if (result != 0)
        {
            _handle = 0;
            throw new InvalidOperationException(
                $"The MIDI port would not open (error {result}).");
        }
        _openPort = index;
    }

    private static void Close()
    {
        if (_handle != 0)
        {
            _ = midiOutClose(_handle);
            _handle = 0;
        }
        _openPort = -1;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MidiOutCaps
    {
        public ushort ManufacturerId;
        public ushort ProductId;
        public uint DriverVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Name;

        public ushort Technology;
        public ushort Voices;
        public ushort Notes;
        public ushort ChannelMask;
        public uint Support;
    }

    [DllImport("winmm.dll")]
    private static extern uint midiOutGetNumDevs();

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern uint midiOutGetDevCaps(
        nint device,
        ref MidiOutCaps caps,
        uint size);

    [DllImport("winmm.dll")]
    private static extern uint midiOutOpen(
        out nint handle,
        nint device,
        nint callback,
        nint instance,
        uint flags);

    [DllImport("winmm.dll")]
    private static extern uint midiOutShortMsg(nint handle, uint message);

    [DllImport("winmm.dll")]
    private static extern uint midiOutClose(nint handle);
}
