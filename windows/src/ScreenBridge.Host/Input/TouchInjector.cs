using System.ComponentModel;
using System.Runtime.InteropServices;
using ScreenBridge.Protocol;
using ScreenBridge.Windows.Display;

namespace ScreenBridge.Host.Input;

internal sealed class TouchInjector : IDisposable
{
    private const uint PointerFlagInRange = 0x00000002;
    private const uint PointerFlagInContact = 0x00000004;
    private const uint PointerFlagDown = 0x00010000;
    private const uint PointerFlagUpdate = 0x00020000;
    private const uint PointerFlagUp = 0x00040000;
    private const uint TouchMaskContactArea = 0x00000001;
    private const uint TouchMaskOrientation = 0x00000002;
    private const uint TouchMaskPressure = 0x00000004;
    private const uint InputMouse = 0;
    private const uint MouseEventMove = 0x00000001;
    private const uint MouseEventVirtualDesk = 0x00004000;
    private const uint MouseEventAbsolute = 0x00008000;
    private const int PointerInputTypeTouch = 2;
    private const int TouchFeedbackDefault = 1;
    private const int ContactRadius = 2;
    private const int VirtualScreenX = 76;
    private const int VirtualScreenY = 77;
    private const int VirtualScreenWidth = 78;
    private const int VirtualScreenHeight = 79;
    private readonly DisplayInfo _display;
    private readonly Dictionary<byte, TouchContact> _activeContacts = [];
    private readonly IntPtr _device;
    private bool _disposed;

    internal TouchInjector(DisplayInfo display)
    {
        if (display.Width <= 0 || display.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(display));
        }
        _display = display;
        _device = CreateSyntheticPointerDevice(
            PointerInputTypeTouch,
            TouchFrame.MaximumContacts,
            TouchFeedbackDefault);
        if (_device == IntPtr.Zero)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Windows synthetic touch device could not be created.");
        }
    }

    internal void Inject(TouchFrame frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (frame.Action == TouchAction.Cancel)
        {
            ReleaseAll();
            return;
        }

        var incomingIds = frame.Contacts
            .Select(contact => contact.Id)
            .ToHashSet();
        bool validTransition = frame.Action switch
        {
            TouchAction.Down =>
                !_activeContacts.ContainsKey(frame.ChangedContactId)
                && incomingIds.SetEquals(
                    _activeContacts.Keys.Append(
                        frame.ChangedContactId)),
            TouchAction.Move =>
                incomingIds.SetEquals(_activeContacts.Keys),
            TouchAction.Up =>
                _activeContacts.ContainsKey(frame.ChangedContactId)
                && incomingIds.SetEquals(_activeContacts.Keys),
            _ => false,
        };
        if (!validTransition)
        {
            ReleaseAll();
            Resynchronize(frame);
            return;
        }

        var contacts =
            new PointerTypeInfo[frame.Contacts.Count];
        for (int index = 0; index < frame.Contacts.Count; index++)
        {
            TouchContact contact = frame.Contacts[index];
            TouchContact injectedContact = contact;
            uint flags;
            if (frame.Action == TouchAction.Down
                && contact.Id == frame.ChangedContactId)
            {
                flags = PointerFlagDown
                    | PointerFlagInRange
                    | PointerFlagInContact;
            }
            else if (frame.Action == TouchAction.Up
                && contact.Id == frame.ChangedContactId)
            {
                flags = PointerFlagUp;
                injectedContact = _activeContacts[contact.Id];
            }
            else
            {
                flags = PointerFlagUpdate
                    | PointerFlagInRange
                    | PointerFlagInContact;
            }
            contacts[index] = CreatePointer(
                injectedContact,
                flags);
        }

        Inject(contacts);
        _activeContacts.Clear();
        foreach (TouchContact contact in frame.Contacts)
        {
            if (frame.Action != TouchAction.Up
                || contact.Id != frame.ChangedContactId)
            {
                _activeContacts[contact.Id] = contact;
            }
        }
        if (frame.Contacts.Count == 1)
        {
            SendMouseCursorInput(
                GetPixelLocation(frame.Contacts[0]),
                forceMovement: true);
        }
    }

    private void Resynchronize(TouchFrame frame)
    {
        TouchContact[] remaining = frame.Contacts
            .Where(contact =>
                frame.Action != TouchAction.Up
                || contact.Id != frame.ChangedContactId)
            .ToArray();
        if (remaining.Length == 0)
        {
            return;
        }

        PointerTypeInfo[] contacts = remaining
            .Select(contact => CreatePointer(
                contact,
                PointerFlagDown
                    | PointerFlagInRange
                    | PointerFlagInContact))
            .ToArray();
        Inject(contacts);
        foreach (TouchContact contact in remaining)
        {
            _activeContacts[contact.Id] = contact;
        }
    }

    private void ReleaseAll()
    {
        if (_activeContacts.Count == 0)
        {
            return;
        }
        PointerTypeInfo[] contacts = _activeContacts.Values
            .Select(contact => CreatePointer(
                contact,
                PointerFlagUp))
            .ToArray();
        _ = InjectSyntheticPointerInput(
            _device,
            contacts,
            checked((uint)contacts.Length));
        _activeContacts.Clear();
    }

    private void Inject(PointerTypeInfo[] contacts)
    {
        if (contacts.Length == 0)
        {
            return;
        }
        if (!InjectSyntheticPointerInput(
                _device,
                contacts,
                checked((uint)contacts.Length)))
        {
            int errorCode = Marshal.GetLastWin32Error();
            throw new Win32Exception(
                errorCode,
                "Windows rejected a synthetic touch frame "
                    + $"(Win32 error {errorCode}).");
        }
    }

    private PointerTypeInfo CreatePointer(
        TouchContact contact,
        uint pointerFlags)
    {
        NativePoint point = GetPixelLocation(contact);
        return new PointerTypeInfo
        {
            Type = PointerInputTypeTouch,
            TouchInfo = new PointerTouchInfo
            {
                PointerInfo = new PointerInfo
                {
                    PointerType = PointerInputTypeTouch,
                    PointerId = (uint)contact.Id + 1,
                    PointerFlags = pointerFlags,
                    PixelLocation = point,
                    PixelLocationRaw = point,
                },
                TouchFlags = 0,
                TouchMask = TouchMaskContactArea
                    | TouchMaskOrientation
                    | TouchMaskPressure,
                ContactArea = new NativeRect(
                    point.X - ContactRadius,
                    point.Y - ContactRadius,
                    point.X + ContactRadius,
                    point.Y + ContactRadius),
                ContactAreaRaw = new NativeRect(
                    point.X - ContactRadius,
                    point.Y - ContactRadius,
                    point.X + ContactRadius,
                    point.Y + ContactRadius),
                Orientation = 90,
                Pressure = Math.Clamp(
                    (uint)contact.Pressure,
                    1U,
                    1024U),
            },
        };
    }

    private NativePoint GetPixelLocation(TouchContact contact)
    {
        NativePoint displayPoint =
            GetDisplayPixelLocation(contact);
        int x = _display.X - GetSystemMetrics(VirtualScreenX)
            + displayPoint.X;
        int y = _display.Y - GetSystemMetrics(VirtualScreenY)
            + displayPoint.Y;
        return new NativePoint(x, y);
    }

    private NativePoint GetDisplayPixelLocation(
        TouchContact contact)
    {
        int x = (int)Math.Round(
            contact.X / 65535.0
            * Math.Max(0, _display.Width - 1));
        int y = (int)Math.Round(
            contact.Y / 65535.0
            * Math.Max(0, _display.Height - 1));
        return new NativePoint(x, y);
    }

    private static void SendMouseCursorInput(
        NativePoint point,
        bool forceMovement = false)
    {
        int virtualWidth = GetSystemMetrics(VirtualScreenWidth);
        int virtualHeight = GetSystemMetrics(VirtualScreenHeight);
        if (virtualWidth <= 0 || virtualHeight <= 0)
        {
            return;
        }

        NativeInput targetInput = CreateMouseMoveInput(
            point,
            virtualWidth,
            virtualHeight);
        NativeInput[] inputs;
        if (forceMovement && virtualWidth > 1)
        {
            int pulseX =
                point.X < virtualWidth - 1
                    ? point.X + 1
                    : point.X - 1;
            inputs =
            [
                CreateMouseMoveInput(
                    new NativePoint(pulseX, point.Y),
                    virtualWidth,
                    virtualHeight),
                targetInput,
            ];
        }
        else
        {
            inputs = [targetInput];
        }
        _ = SendInput(
            checked((uint)inputs.Length),
            inputs,
            Marshal.SizeOf<NativeInput>());
    }

    private static NativeInput CreateMouseMoveInput(
        NativePoint point,
        int virtualWidth,
        int virtualHeight)
    {
        return new NativeInput
        {
            Type = InputMouse,
            Data = new NativeInputUnion
            {
                Mouse = new MouseInput
                {
                    X = NormalizeAbsoluteCoordinate(
                        point.X,
                        virtualWidth),
                    Y = NormalizeAbsoluteCoordinate(
                        point.Y,
                        virtualHeight),
                    Flags = MouseEventMove
                        | MouseEventVirtualDesk
                        | MouseEventAbsolute,
                },
            },
        };
    }

    private static int NormalizeAbsoluteCoordinate(
        int coordinate,
        int span)
    {
        if (span <= 1)
        {
            return 0;
        }
        long relative = Math.Clamp(
            (long)coordinate,
            0,
            span - 1L);
        return checked((int)Math.Round(
            relative * 65535.0 / (span - 1)));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        ReleaseAll();
        _disposed = true;
        DestroySyntheticPointerDevice(_device);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativePoint
    {
        internal NativePoint(int x, int y)
        {
            X = x;
            Y = y;
        }

        internal readonly int X;
        internal readonly int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativeRect
    {
        internal NativeRect(
            int left,
            int top,
            int right,
            int bottom)
        {
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
        }

        internal readonly int Left;
        internal readonly int Top;
        internal readonly int Right;
        internal readonly int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerInfo
    {
        internal int PointerType;
        internal uint PointerId;
        internal uint FrameId;
        internal uint PointerFlags;
        internal IntPtr SourceDevice;
        internal IntPtr TargetWindow;
        internal NativePoint PixelLocation;
        internal NativePoint HimetricLocation;
        internal NativePoint PixelLocationRaw;
        internal NativePoint HimetricLocationRaw;
        internal uint Time;
        internal uint HistoryCount;
        internal int InputData;
        internal uint KeyStates;
        internal ulong PerformanceCount;
        internal int ButtonChangeType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerTouchInfo
    {
        internal PointerInfo PointerInfo;
        internal uint TouchFlags;
        internal uint TouchMask;
        internal NativeRect ContactArea;
        internal NativeRect ContactAreaRaw;
        internal uint Orientation;
        internal uint Pressure;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerTypeInfo
    {
        internal int Type;
        internal PointerTouchInfo TouchInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeInput
    {
        internal uint Type;
        internal NativeInputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct NativeInputUnion
    {
        [FieldOffset(0)]
        internal MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        internal int X;
        internal int Y;
        internal uint MouseData;
        internal uint Flags;
        internal uint Time;
        internal UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateSyntheticPointerDevice(
        int pointerType,
        uint maximumContacts,
        int feedbackMode);

    [DllImport("user32.dll")]
    private static extern void DestroySyntheticPointerDevice(
        IntPtr device);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InjectSyntheticPointerInput(
        IntPtr device,
        [In] PointerTypeInfo[] contacts,
        uint contactCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(
        uint inputCount,
        [In] NativeInput[] inputs,
        int inputSize);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
