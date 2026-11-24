using System.Runtime.InteropServices;

namespace ScreenBridge.Host.Input;

/// <summary>One SendInput event, shared by every injector.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NativeInput
{
    internal uint Type;
    internal NativeInputUnion Data;

    /// <summary>Returns how many of the events Windows accepted.</summary>
    internal static uint Send(NativeInput[] inputs) =>
        SendInput(checked((uint)inputs.Length), inputs, Marshal.SizeOf<NativeInput>());

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(
        uint inputCount,
        [In] NativeInput[] inputs,
        int inputSize);
}

[StructLayout(LayoutKind.Explicit)]
internal struct NativeInputUnion
{
    [FieldOffset(0)]
    internal NativeMouseInput Mouse;

    [FieldOffset(0)]
    internal NativeKeyboardInput Keyboard;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeMouseInput
{
    internal int X;
    internal int Y;
    internal uint MouseData;
    internal uint Flags;
    internal uint Time;
    internal nuint ExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeKeyboardInput
{
    internal ushort VirtualKey;
    internal ushort ScanCode;
    internal uint Flags;
    internal uint Time;
    internal nuint ExtraInfo;
}
