using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ScreenBridge.Protocol;
using ScreenBridge.Windows.Input;

namespace ScreenBridge.Host.Input;

internal sealed class TouchpadInjector : IDisposable
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;

    private const uint MouseMove = 0x0001;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint MouseRightDown = 0x0008;
    private const uint MouseRightUp = 0x0010;
    private const uint MouseMiddleDown = 0x0020;
    private const uint MouseMiddleUp = 0x0040;
    private const uint MouseWheel = 0x0800;
    private const uint MouseHorizontalWheel = 0x1000;
    private const uint MouseMoveNoCoalesce = 0x2000;

    private const uint KeyUp = 0x0002;
    private const ushort VirtualKeyControl = 0x11;
    private const ushort VirtualKeyMenu = 0x12;
    private const ushort VirtualKeyTab = 0x09;
    private const ushort VirtualKeyShift = 0x10;
    private const ushort VirtualKeyLeft = 0x25;
    private const ushort VirtualKeyRight = 0x27;
    private const ushort VirtualKeyD = 0x44;
    private const ushort VirtualKeyWindows = 0x5B;
    private const ushort VirtualKeyBrowserBack = 0xA6;
    private const ushort VirtualKeyBrowserForward = 0xA7;

    private const double TapTravelThreshold = 8.0;
    private const double ThreeFingerDragThreshold = 5.0;
    private const double TwoFingerDirectionThreshold = 7.0;
    private const double TwoFingerScrollThreshold = 9.0;
    private const double TwoFingerMagnifyThreshold = 7.0;
    private const double TwoFingerNavigationThreshold = 40.0;
    private const double SwipeThreshold = 46.0;
    private const double DoubleTapDistance = 36.0;
    private static readonly long TapTimeoutTicks =
        MillisecondsToStopwatchTicks(260);
    private static readonly TimeSpan TapDragHoldTimeout =
        TimeSpan.FromMilliseconds(340);

    private readonly object _gate = new();
    private readonly bool[] _activeContacts =
        new bool[TouchpadContactFrame.MaximumContacts];
    private readonly bool[] _contactConfidence =
        new bool[TouchpadContactFrame.MaximumContacts];
    private readonly double _pointerSpeed;
    private readonly bool _naturalScrolling;
    private readonly bool _tapToClick;
    private readonly bool _tapDrag;
    private readonly bool _threeFingerDrag;
    private readonly bool _multiFingerGestures;
    private readonly VirtualHidMouse _virtualMouse;

    private GestureMode _gestureMode;
    private int _maximumContactCount;
    private long _gestureStartTicks;
    private Point _gestureStartPoint;
    private Point _tapHoldPoint;
    private Point _lastPoint;
    private Point _lastCentroid;
    private Point _filteredPointerDelta;
    private double _lastSpan;
    private double _maximumTravel;
    private double _pendingCentroidTravel;
    private double _pendingSpanTravel;
    private double _horizontalScrollVelocity;
    private double _verticalScrollVelocity;
    private double _pointerRemainderX;
    private double _pointerRemainderY;
    private double _verticalScrollRemainder;
    private double _horizontalScrollRemainder;
    private double _magnifyRemainder;
    private ushort _lastScanTime;
    private byte _dragAnchorContactId =
        TouchpadContactFrame.NoContact;
    private byte _auxiliaryDragContactId =
        TouchpadContactFrame.NoContact;
    private bool _hasScanTime;
    private bool _dragCandidate;
    private bool _swipeTriggered;
    private bool _leftDown;
    private bool _rightDown;
    private bool _middleDown;
    private bool _tapHoldPending;
    private bool _tapDragContinuation;
    private bool _disposed;
    private TouchpadFeedback _pendingFeedback;
    private Timer? _tapReleaseTimer;
    private Timer? _inertiaTimer;
    private long _inertiaTimestamp;

    internal TouchpadInjector(HostOptions options)
    {
        _pointerSpeed = options.PointerSpeed;
        _naturalScrolling = options.NaturalScrolling;
        _tapToClick = options.TapToClick;
        _tapDrag = options.TapDrag;
        _threeFingerDrag = options.ThreeFingerDrag;
        _multiFingerGestures = options.MultiFingerGestures;
        _virtualMouse = new VirtualHidMouse();
    }

    internal TouchpadFeedback Inject(TouchpadContactFrame frame)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _pendingFeedback = TouchpadFeedback.None;
            if (frame.Action == TouchAction.Cancel)
            {
                ResetGesture();
                Array.Clear(_activeContacts);
                Array.Clear(_contactConfidence);
                return TouchpadFeedback.None;
            }

            ValidateContacts(frame);
            List<TouchpadContact> contacts = frame.Contacts
                .Where(contact => contact.Confidence)
                .OrderBy(contact => contact.Id)
                .ToList();
            double elapsedMs = GetElapsedMilliseconds(frame.ScanTime);

            switch (frame.Action)
            {
                case TouchAction.Down:
                    HandleContactDown(
                        frame.ChangedContactId,
                        contacts);
                    break;

                case TouchAction.Move:
                    HandleContactMove(contacts, elapsedMs);
                    break;

                case TouchAction.Up:
                    HandleContactMove(contacts, elapsedMs);
                    HandleContactUp(frame.ChangedContactId, contacts);
                    break;
            }

            UpdateContactState(frame);
            return _pendingFeedback;
        }
    }

    private void HandleContactDown(
        byte changedContactId,
        IReadOnlyList<TouchpadContact> contacts)
    {
        int previousCount = ActiveConfidentContactCount();
        int currentCount = contacts.Count;
        _maximumContactCount = Math.Max(
            _maximumContactCount,
            currentCount);
        _hasScanTime = false;

        if (previousCount == 0 && currentCount == 1)
        {
            StopInertia();
            Point point = ContactPoint(contacts[0]);
            bool continueTapDrag =
                _tapDrag
                && _tapHoldPending
                && Distance(point, _tapHoldPoint)
                    <= DoubleTapDistance;
            if (_tapHoldPending)
            {
                if (continueTapDrag)
                {
                    CancelTapRelease(keepButtonDown: true);
                }
                else
                {
                    CompleteTapHold();
                }
            }
            _gestureMode = GestureMode.Pointer;
            _maximumContactCount = 1;
            _gestureStartTicks = Stopwatch.GetTimestamp();
            _gestureStartPoint = point;
            _lastPoint = point;
            _dragAnchorContactId = contacts[0].Id;
            _auxiliaryDragContactId =
                TouchpadContactFrame.NoContact;
            _maximumTravel = 0;
            _filteredPointerDelta = default;
            _dragCandidate = continueTapDrag;
            _tapDragContinuation = continueTapDrag;
            return;
        }

        if (currentCount == 2
            && _leftDown
            && _gestureMode == GestureMode.Drag
            && TryGetContact(
                contacts,
                changedContactId,
                out TouchpadContact auxiliaryContact))
        {
            _gestureMode = GestureMode.AuxiliaryDrag;
            _auxiliaryDragContactId = changedContactId;
            _lastPoint = ContactPoint(auxiliaryContact);
            _filteredPointerDelta = default;
            _hasScanTime = false;
            return;
        }

        if (currentCount == 2)
        {
            if (_leftDown)
            {
                SetButton(TouchpadButton.Left, false);
            }
            _dragCandidate = false;
            _tapDragContinuation = false;
            _gestureMode = GestureMode.TwoFingerPending;
            _lastCentroid = Centroid(contacts);
            _gestureStartPoint = _lastCentroid;
            _lastSpan = Span(contacts, _lastCentroid);
            _maximumTravel = 0;
            _pendingCentroidTravel = 0;
            _pendingSpanTravel = 0;
            _horizontalScrollVelocity = 0;
            _verticalScrollVelocity = 0;
            return;
        }

        if (currentCount == 3 && _threeFingerDrag)
        {
            if (_leftDown)
            {
                SetButton(TouchpadButton.Left, false);
            }
            _dragCandidate = false;
            _tapDragContinuation = false;
            _gestureMode = GestureMode.ThreeFingerDragPending;
            _gestureStartPoint = Centroid(contacts);
            _lastCentroid = _gestureStartPoint;
            _lastPoint = _gestureStartPoint;
            _maximumTravel = 0;
            _filteredPointerDelta = default;
            return;
        }

        if (currentCount >= 3)
        {
            if (_leftDown)
            {
                SetButton(TouchpadButton.Left, false);
            }
            _dragCandidate = false;
            _tapDragContinuation = false;
            _gestureMode = GestureMode.MultiFingerSwipe;
            _gestureStartPoint = Centroid(contacts);
            _lastCentroid = _gestureStartPoint;
            _maximumTravel = 0;
            _swipeTriggered = false;
        }
    }

    private void HandleContactMove(
        IReadOnlyList<TouchpadContact> contacts,
        double elapsedMs)
    {
        if (contacts.Count == 0)
        {
            return;
        }
        _maximumContactCount = Math.Max(
            _maximumContactCount,
            contacts.Count);

        switch (_gestureMode)
        {
            case GestureMode.Pointer:
                if (contacts.Count == 1 && _maximumContactCount == 1)
                {
                    MoveSinglePointer(
                        ContactPoint(contacts[0]),
                        elapsedMs);
                }
                break;

            case GestureMode.Drag:
                if (contacts.Count == 1
                    && TryGetContact(
                        contacts,
                        _dragAnchorContactId,
                        out TouchpadContact dragContact))
                {
                    MoveSinglePointer(
                        ContactPoint(dragContact),
                        elapsedMs);
                }
                break;

            case GestureMode.AuxiliaryDrag:
                if (TryGetContact(
                        contacts,
                        _dragAnchorContactId,
                        out _)
                    && TryGetContact(
                        contacts,
                        _auxiliaryDragContactId,
                        out TouchpadContact auxiliaryContact))
                {
                    MoveSinglePointer(
                        ContactPoint(auxiliaryContact),
                        elapsedMs);
                }
                break;

            case GestureMode.TwoFingerPending:
            case GestureMode.TwoFingerNavigation:
            case GestureMode.Scroll:
            case GestureMode.Magnify:
                if (contacts.Count == 2)
                {
                    MoveTwoFingers(contacts, elapsedMs);
                }
                break;

            case GestureMode.MultiFingerSwipe:
                if (contacts.Count >= 3)
                {
                    MoveMultiFingerSwipe(contacts);
                }
                break;

            case GestureMode.ThreeFingerDragPending:
            case GestureMode.ThreeFingerDrag:
                if (contacts.Count == 3)
                {
                    MoveThreeFingerDrag(contacts, elapsedMs);
                }
                break;
        }
    }

    private void MoveSinglePointer(Point point, double elapsedMs)
    {
        Point rawDelta = point - _lastPoint;
        _lastPoint = point;
        _maximumTravel = Math.Max(
            _maximumTravel,
            Distance(point, _gestureStartPoint));

        if (_dragCandidate)
        {
            if (_maximumTravel <= TapTravelThreshold)
            {
                _filteredPointerDelta = default;
                return;
            }
            if (!_leftDown)
            {
                SetButton(TouchpadButton.Left, true);
            }
            _gestureMode = GestureMode.Drag;
            _dragCandidate = false;
            _pendingFeedback = TouchpadFeedback.Drag;
            rawDelta = point - _gestureStartPoint;
        }
        if (rawDelta.Length < 0.08)
        {
            _filteredPointerDelta = default;
            return;
        }

        double speed = rawDelta.Length / Math.Max(0.5, elapsedMs);
        double alpha = Math.Clamp(0.56 + speed * 0.18, 0.56, 0.92);
        _filteredPointerDelta = new Point(
            rawDelta.X * alpha
                + _filteredPointerDelta.X * (1.0 - alpha),
            rawDelta.Y * alpha
                + _filteredPointerDelta.Y * (1.0 - alpha));
        double acceleration =
            1.35 + Math.Min(2.15, speed * 0.72);
        bool dragging =
            _gestureMode is GestureMode.Drag
                or GestureMode.AuxiliaryDrag
                or GestureMode.ThreeFingerDrag;
        double dragGain = dragging
            ? 1.0 + Math.Min(0.45, speed * 0.10)
            : 1.0;
        MovePointer(
            _filteredPointerDelta.X
                * acceleration
                * dragGain
                * _pointerSpeed,
            _filteredPointerDelta.Y
                * acceleration
                * dragGain
                * _pointerSpeed);
    }

    private void MoveTwoFingers(
        IReadOnlyList<TouchpadContact> contacts,
        double elapsedMs)
    {
        Point centroid = Centroid(contacts);
        double span = Span(contacts, centroid);
        Point centroidDelta = centroid - _lastCentroid;
        double spanDelta = span - _lastSpan;
        _lastCentroid = centroid;
        _lastSpan = span;
        _pendingCentroidTravel += centroidDelta.Length;
        _pendingSpanTravel += Math.Abs(spanDelta);
        _maximumTravel = Math.Max(
            _maximumTravel,
            Math.Max(
                _pendingCentroidTravel,
                _pendingSpanTravel));

        Point displacement = centroid - _gestureStartPoint;
        double horizontalTravel = Math.Abs(displacement.X);
        double verticalTravel = Math.Abs(displacement.Y);
        if (_gestureMode == GestureMode.TwoFingerPending)
        {
            bool horizontalCandidate =
                _multiFingerGestures
                && horizontalTravel >= TwoFingerDirectionThreshold
                && horizontalTravel > verticalTravel * 1.08
                && _pendingSpanTravel
                    < horizontalTravel * 0.72;
            if (horizontalCandidate)
            {
                _gestureMode = GestureMode.TwoFingerNavigation;
            }
            else if (_pendingSpanTravel >= TwoFingerMagnifyThreshold
                && _pendingSpanTravel
                    > displacement.Length * 0.78)
            {
                _gestureMode = GestureMode.Magnify;
            }
            else if (verticalTravel >= TwoFingerScrollThreshold
                && verticalTravel > horizontalTravel * 1.08)
            {
                _gestureMode = GestureMode.Scroll;
            }
        }

        if (_gestureMode == GestureMode.TwoFingerNavigation)
        {
            if (horizontalTravel >= TwoFingerNavigationThreshold)
            {
                Swipe(
                    displacement.X > 0
                        ? TouchpadSwipe.TwoBack
                        : TouchpadSwipe.TwoForward);
                _gestureMode = GestureMode.Consumed;
                _swipeTriggered = true;
                _pendingFeedback = TouchpadFeedback.Gesture;
            }
            return;
        }
        if (_gestureMode == GestureMode.Magnify)
        {
            if (span > 0.1
                && span - spanDelta > 0.1)
            {
                Magnify(Math.Log(span / (span - spanDelta)));
            }
            return;
        }
        if (_gestureMode != GestureMode.Scroll)
        {
            return;
        }

        double direction = _naturalScrolling ? 1.0 : -1.0;
        double horizontal = centroidDelta.X * direction * 7.8;
        double vertical = centroidDelta.Y * direction * 7.8;
        Scroll(horizontal, vertical);

        double horizontalVelocity =
            horizontal / Math.Max(0.5, elapsedMs);
        double verticalVelocity =
            vertical / Math.Max(0.5, elapsedMs);
        _horizontalScrollVelocity =
            _horizontalScrollVelocity * 0.58
                + horizontalVelocity * 0.42;
        _verticalScrollVelocity =
            _verticalScrollVelocity * 0.58
                + verticalVelocity * 0.42;
    }

    private void MoveMultiFingerSwipe(
        IReadOnlyList<TouchpadContact> contacts)
    {
        Point centroid = Centroid(contacts);
        _lastCentroid = centroid;
        if (_swipeTriggered || !_multiFingerGestures)
        {
            return;
        }

        Point displacement = centroid - _gestureStartPoint;
        _maximumTravel = Math.Max(
            _maximumTravel,
            displacement.Length);
        if (displacement.Length < SwipeThreshold)
        {
            return;
        }

        bool horizontal =
            Math.Abs(displacement.X) > Math.Abs(displacement.Y);
        TouchpadSwipe swipe;
        if (_maximumContactCount >= 4)
        {
            if (horizontal)
            {
                swipe = displacement.X < 0
                    ? TouchpadSwipe.FourLeft
                    : TouchpadSwipe.FourRight;
            }
            else
            {
                swipe = displacement.Y < 0
                    ? TouchpadSwipe.FourUp
                    : TouchpadSwipe.FourDown;
            }
        }
        else if (horizontal)
        {
            swipe = displacement.X < 0
                ? TouchpadSwipe.ThreeLeft
                : TouchpadSwipe.ThreeRight;
        }
        else
        {
            swipe = displacement.Y < 0
                ? TouchpadSwipe.ThreeUp
                : TouchpadSwipe.ThreeDown;
        }
        Swipe(swipe);
        _swipeTriggered = true;
        _pendingFeedback = TouchpadFeedback.Gesture;
    }

    private void MoveThreeFingerDrag(
        IReadOnlyList<TouchpadContact> contacts,
        double elapsedMs)
    {
        Point centroid = Centroid(contacts);
        _lastCentroid = centroid;
        _maximumTravel = Math.Max(
            _maximumTravel,
            Distance(centroid, _gestureStartPoint));
        if (_gestureMode == GestureMode.ThreeFingerDragPending)
        {
            _lastPoint = centroid;
            if (_maximumTravel <= ThreeFingerDragThreshold)
            {
                return;
            }
            SetButton(TouchpadButton.Left, true);
            _gestureMode = GestureMode.ThreeFingerDrag;
            _pendingFeedback = TouchpadFeedback.Drag;
            return;
        }
        MoveSinglePointer(centroid, elapsedMs);
    }

    private void HandleContactUp(
        byte changedContactId,
        IReadOnlyList<TouchpadContact> contacts)
    {
        int remainingCount = contacts.Count(
            contact => contact.Id != changedContactId);
        if (remainingCount != 0)
        {
            if (_gestureMode == GestureMode.AuxiliaryDrag)
            {
                if (changedContactId == _dragAnchorContactId)
                {
                    if (_leftDown)
                    {
                        SetButton(TouchpadButton.Left, false);
                    }
                    _gestureMode = GestureMode.Consumed;
                    _dragAnchorContactId =
                        TouchpadContactFrame.NoContact;
                    _auxiliaryDragContactId =
                        TouchpadContactFrame.NoContact;
                    return;
                }
                if (changedContactId == _auxiliaryDragContactId
                    && TryGetContact(
                        contacts,
                        _dragAnchorContactId,
                        out TouchpadContact anchorContact))
                {
                    _gestureMode = GestureMode.Drag;
                    _maximumContactCount = 1;
                    _lastPoint = ContactPoint(anchorContact);
                    _filteredPointerDelta = default;
                    _auxiliaryDragContactId =
                        TouchpadContactFrame.NoContact;
                    _hasScanTime = false;
                    return;
                }
            }
            if (_gestureMode is GestureMode.ThreeFingerDrag
                    or GestureMode.ThreeFingerDragPending
                && remainingCount < 3)
            {
                if (_leftDown)
                {
                    SetButton(TouchpadButton.Left, false);
                }
                _gestureMode = GestureMode.Consumed;
            }
            return;
        }

        long now = Stopwatch.GetTimestamp();
        bool gestureCanTap = _maximumContactCount switch
        {
            1 => _gestureMode == GestureMode.Pointer,
            2 => _gestureMode == GestureMode.TwoFingerPending,
            3 => _gestureMode == GestureMode.MultiFingerSwipe
                && !_swipeTriggered,
            _ => false,
        };
        bool tap =
            gestureCanTap
            &&
            now - _gestureStartTicks <= TapTimeoutTicks
            && _maximumTravel <= TapTravelThreshold;
        if (_tapDragContinuation
            && tap
            && _dragCandidate
            && _leftDown)
        {
            SetButton(TouchpadButton.Left, false);
            Click(TouchpadButton.Left);
            _tapDragContinuation = false;
            _dragCandidate = false;
        }
        else if (_gestureMode == GestureMode.Drag || _leftDown)
        {
            SetButton(TouchpadButton.Left, false);
        }
        else if (tap && _tapToClick)
        {
            if (_maximumContactCount == 1)
            {
                if (_tapDrag)
                {
                    BeginTapHold(_lastPoint);
                }
                else
                {
                    Click(TouchpadButton.Left);
                }
            }
            else if (_maximumContactCount == 2)
            {
                Click(TouchpadButton.Right);
            }
            else if (_maximumContactCount == 3
                && _multiFingerGestures)
            {
                Click(TouchpadButton.Middle);
            }
        }
        else if (_gestureMode == GestureMode.Scroll)
        {
            StartInertia(
                _horizontalScrollVelocity,
                _verticalScrollVelocity);
        }

        ResetGestureState();
    }

    private void ValidateContacts(TouchpadContactFrame frame)
    {
        if (frame.Action == TouchAction.Down
            && _activeContacts[frame.ChangedContactId])
        {
            throw new InvalidDataException(
                "Touchpad contact is already active.");
        }
        if (frame.Action == TouchAction.Up
            && !_activeContacts[frame.ChangedContactId])
        {
            throw new InvalidDataException(
                "Touchpad contact is not active.");
        }

        foreach (TouchpadContact contact in frame.Contacts)
        {
            bool expected =
                _activeContacts[contact.Id]
                || frame.Action == TouchAction.Down
                    && contact.Id == frame.ChangedContactId;
            if (!expected)
            {
                throw new InvalidDataException(
                    "Touchpad frame contains an inactive contact.");
            }
        }

        for (byte contactId = 0;
             contactId < _activeContacts.Length;
             contactId++)
        {
            if (!_activeContacts[contactId])
            {
                continue;
            }
            if (!frame.Contacts.Any(
                    contact => contact.Id == contactId))
            {
                throw new InvalidDataException(
                    "Touchpad frame omitted an active contact.");
            }
        }
    }

    private void UpdateContactState(TouchpadContactFrame frame)
    {
        foreach (TouchpadContact contact in frame.Contacts)
        {
            _contactConfidence[contact.Id] = contact.Confidence;
        }
        if (frame.Action == TouchAction.Down)
        {
            _activeContacts[frame.ChangedContactId] = true;
        }
        else if (frame.Action == TouchAction.Up)
        {
            _activeContacts[frame.ChangedContactId] = false;
            _contactConfidence[frame.ChangedContactId] = false;
        }
    }

    private int ActiveConfidentContactCount()
    {
        int count = 0;
        for (int index = 0; index < _activeContacts.Length; index++)
        {
            if (_activeContacts[index] && _contactConfidence[index])
            {
                count++;
            }
        }
        return count;
    }

    private double GetElapsedMilliseconds(ushort scanTime)
    {
        if (!_hasScanTime)
        {
            _hasScanTime = true;
            _lastScanTime = scanTime;
            return 8.0;
        }
        int elapsedUnits = unchecked((ushort)(scanTime - _lastScanTime));
        _lastScanTime = scanTime;
        return Math.Clamp(elapsedUnits / 10.0, 0.5, 40.0);
    }

    private void MovePointer(double deltaX, double deltaY)
    {
        _pointerRemainderX += deltaX;
        _pointerRemainderY += deltaY;
        int x = ExtractWhole(ref _pointerRemainderX);
        int y = ExtractWhole(ref _pointerRemainderY);
        if (x != 0 || y != 0)
        {
            SendMouse(
                x,
                y,
                0,
                MouseMove | MouseMoveNoCoalesce);
        }
    }

    private void Scroll(double horizontal, double vertical)
    {
        _horizontalScrollRemainder += horizontal;
        _verticalScrollRemainder += vertical;
        int horizontalUnits =
            ExtractWhole(ref _horizontalScrollRemainder);
        int verticalUnits =
            ExtractWhole(ref _verticalScrollRemainder);
        if (verticalUnits != 0)
        {
            SendMouse(0, 0, verticalUnits, MouseWheel);
        }
        if (horizontalUnits != 0)
        {
            SendMouse(
                0,
                0,
                horizontalUnits,
                MouseHorizontalWheel);
        }
    }

    private void Magnify(double logarithmicScale)
    {
        _magnifyRemainder += logarithmicScale * 720.0;
        int wheel = ExtractWhole(ref _magnifyRemainder);
        if (wheel == 0)
        {
            return;
        }

        SendKey(VirtualKeyControl, false);
        try
        {
            SendMouse(
                0,
                0,
                wheel,
                MouseWheel);
        }
        finally
        {
            SendKey(VirtualKeyControl, true);
        }
    }

    private void Swipe(TouchpadSwipe swipe)
    {
        switch (swipe)
        {
            case TouchpadSwipe.TwoBack:
                SendKeyStroke(VirtualKeyBrowserBack);
                break;

            case TouchpadSwipe.TwoForward:
                SendKeyStroke(VirtualKeyBrowserForward);
                break;

            case TouchpadSwipe.ThreeUp:
            case TouchpadSwipe.FourUp:
                SendChord([VirtualKeyWindows], VirtualKeyTab);
                break;

            case TouchpadSwipe.ThreeDown:
            case TouchpadSwipe.FourDown:
                SendChord([VirtualKeyWindows], VirtualKeyD);
                break;

            case TouchpadSwipe.ThreeLeft:
                SendChord(
                    [VirtualKeyMenu, VirtualKeyShift],
                    VirtualKeyTab);
                break;

            case TouchpadSwipe.ThreeRight:
                SendChord([VirtualKeyMenu], VirtualKeyTab);
                break;

            case TouchpadSwipe.FourLeft:
                SendChord(
                    [VirtualKeyWindows, VirtualKeyControl],
                    VirtualKeyLeft);
                break;

            case TouchpadSwipe.FourRight:
                SendChord(
                    [VirtualKeyWindows, VirtualKeyControl],
                    VirtualKeyRight);
                break;
        }
    }

    private void StartInertia(
        double horizontalVelocity,
        double verticalVelocity)
    {
        if (Magnitude(horizontalVelocity, verticalVelocity) < 0.16)
        {
            return;
        }
        StopInertia();
        _horizontalScrollVelocity = horizontalVelocity;
        _verticalScrollVelocity = verticalVelocity;
        _inertiaTimestamp = Stopwatch.GetTimestamp();
        _inertiaTimer = new Timer(
            InertiaTick,
            null,
            TimeSpan.FromMilliseconds(8),
            TimeSpan.FromMilliseconds(8));
    }

    private void InertiaTick(object? state)
    {
        lock (_gate)
        {
            if (_disposed || _inertiaTimer == null)
            {
                return;
            }
            long now = Stopwatch.GetTimestamp();
            double elapsedMs =
                (now - _inertiaTimestamp) * 1000.0
                    / Stopwatch.Frequency;
            _inertiaTimestamp = now;
            elapsedMs = Math.Clamp(elapsedMs, 1.0, 32.0);

            try
            {
                Scroll(
                    _horizontalScrollVelocity * elapsedMs,
                    _verticalScrollVelocity * elapsedMs);
            }
            catch (Win32Exception)
            {
                StopInertia();
                return;
            }

            double decay = Math.Exp(-elapsedMs / 180.0);
            _horizontalScrollVelocity *= decay;
            _verticalScrollVelocity *= decay;
            if (Magnitude(
                    _horizontalScrollVelocity,
                    _verticalScrollVelocity) < 0.025)
            {
                StopInertia();
            }
        }
    }

    private void StopInertia()
    {
        Timer? timer = _inertiaTimer;
        _inertiaTimer = null;
        timer?.Dispose();
        _horizontalScrollVelocity = 0;
        _verticalScrollVelocity = 0;
    }

    private void BeginTapHold(Point point)
    {
        CompleteTapHold();
        SetButton(TouchpadButton.Left, true);
        _tapHoldPoint = point;
        _tapHoldPending = true;
        _tapReleaseTimer = new Timer(
            ReleaseTapHold,
            null,
            TapDragHoldTimeout,
            Timeout.InfiniteTimeSpan);
        _pendingFeedback = TouchpadFeedback.Click;
    }

    private void ReleaseTapHold(object? state)
    {
        lock (_gate)
        {
            if (_disposed || !_tapHoldPending)
            {
                return;
            }
            try
            {
                CompleteTapHold();
            }
            catch (Win32Exception)
            {
                _leftDown = false;
            }
        }
    }

    private void CompleteTapHold()
    {
        CancelTapRelease(keepButtonDown: false);
    }

    private void CancelTapRelease(bool keepButtonDown)
    {
        Timer? timer = _tapReleaseTimer;
        _tapReleaseTimer = null;
        _tapHoldPending = false;
        timer?.Dispose();
        if (!keepButtonDown && _leftDown)
        {
            SetButton(TouchpadButton.Left, false);
        }
    }

    private void Click(TouchpadButton button)
    {
        SetButton(button, true);
        SetButton(button, false);
        _pendingFeedback = TouchpadFeedback.Click;
    }

    private void SetButton(TouchpadButton button, bool down)
    {
        bool state = button switch
        {
            TouchpadButton.Left => _leftDown,
            TouchpadButton.Right => _rightDown,
            TouchpadButton.Middle => _middleDown,
            _ => throw new InvalidDataException(
                "Unsupported touchpad button."),
        };
        if (state == down)
        {
            return;
        }

        uint flags = (button, down) switch
        {
            (TouchpadButton.Left, true) => MouseLeftDown,
            (TouchpadButton.Left, false) => MouseLeftUp,
            (TouchpadButton.Right, true) => MouseRightDown,
            (TouchpadButton.Right, false) => MouseRightUp,
            (TouchpadButton.Middle, true) => MouseMiddleDown,
            (TouchpadButton.Middle, false) => MouseMiddleUp,
            _ => throw new InvalidDataException(
                "Unsupported touchpad button."),
        };
        SendMouse(0, 0, 0, flags);
        switch (button)
        {
            case TouchpadButton.Left:
                _leftDown = down;
                break;
            case TouchpadButton.Right:
                _rightDown = down;
                break;
            case TouchpadButton.Middle:
                _middleDown = down;
                break;
        }
    }

    private void ResetGesture()
    {
        StopInertia();
        CancelTapRelease(keepButtonDown: true);
        if (_leftDown)
        {
            SetButton(TouchpadButton.Left, false);
        }
        if (_rightDown)
        {
            SetButton(TouchpadButton.Right, false);
        }
        if (_middleDown)
        {
            SetButton(TouchpadButton.Middle, false);
        }
        ResetGestureState();
        _pointerRemainderX = 0;
        _pointerRemainderY = 0;
        _verticalScrollRemainder = 0;
        _horizontalScrollRemainder = 0;
        _magnifyRemainder = 0;
    }

    private void ResetGestureState()
    {
        _gestureMode = GestureMode.None;
        _dragAnchorContactId = TouchpadContactFrame.NoContact;
        _auxiliaryDragContactId =
            TouchpadContactFrame.NoContact;
        _maximumContactCount = 0;
        _maximumTravel = 0;
        _pendingCentroidTravel = 0;
        _pendingSpanTravel = 0;
        _filteredPointerDelta = default;
        _dragCandidate = false;
        _tapDragContinuation = false;
        _swipeTriggered = false;
        _hasScanTime = false;
    }

    private static Point ContactPoint(
        TouchpadContact contact)
    {
        return new Point(contact.X, contact.Y);
    }

    private static bool TryGetContact(
        IReadOnlyList<TouchpadContact> contacts,
        byte contactId,
        out TouchpadContact contact)
    {
        foreach (TouchpadContact candidate in contacts)
        {
            if (candidate.Id == contactId)
            {
                contact = candidate;
                return true;
            }
        }
        contact = default;
        return false;
    }

    private static Point Centroid(
        IReadOnlyList<TouchpadContact> contacts)
    {
        double x = 0;
        double y = 0;
        foreach (TouchpadContact contact in contacts)
        {
            Point point = ContactPoint(contact);
            x += point.X;
            y += point.Y;
        }
        return new Point(x / contacts.Count, y / contacts.Count);
    }

    private static double Span(
        IReadOnlyList<TouchpadContact> contacts,
        Point centroid)
    {
        double span = 0;
        foreach (TouchpadContact contact in contacts)
        {
            span += Distance(ContactPoint(contact), centroid);
        }
        return span / contacts.Count;
    }

    private static double Distance(Point first, Point second)
    {
        return Magnitude(
            first.X - second.X,
            first.Y - second.Y);
    }

    private static double Magnitude(double x, double y)
    {
        return Math.Sqrt(x * x + y * y);
    }

    private static int ExtractWhole(ref double value)
    {
        int whole = value >= 0
            ? (int)Math.Floor(value)
            : (int)Math.Ceiling(value);
        value -= whole;
        return whole;
    }

    private static long MillisecondsToStopwatchTicks(double value)
    {
        return checked((long)Math.Round(
            value * Stopwatch.Frequency / 1000.0));
    }

    private void SendChord(
        IReadOnlyList<ushort> modifiers,
        ushort key)
    {
        foreach (ushort modifier in modifiers)
        {
            SendKey(modifier, false);
        }
        try
        {
            SendKey(key, false);
            SendKey(key, true);
        }
        finally
        {
            for (int index = modifiers.Count - 1; index >= 0; index--)
            {
                SendKey(modifiers[index], true);
            }
        }
    }

    private void SendKeyStroke(ushort key)
    {
        NativeInput[] inputs =
        [
            CreateKeyInput(key, false),
            CreateKeyInput(key, true),
        ];
        if (SendInput(
                (uint)inputs.Length,
                inputs,
                Marshal.SizeOf<NativeInput>())
            != inputs.Length)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Windows rejected a ScreenBridge touchpad key stroke.");
        }
    }

    private void SendMouse(
        int x,
        int y,
        int data,
        uint flags)
    {
        if ((flags & (MouseWheel | MouseHorizontalWheel)) == 0)
        {
            _virtualMouse.Send(x, y, flags);
            return;
        }

        var input = new NativeInput
        {
            Type = InputMouse,
            Value = new NativeInputUnion
            {
                Mouse = new NativeMouseInput
                {
                    X = x,
                    Y = y,
                    MouseData = unchecked((uint)data),
                    Flags = flags,
                },
            },
        };
        Send(ref input);
    }

    private void SendKey(ushort virtualKey, bool up)
    {
        NativeInput input = CreateKeyInput(virtualKey, up);
        Send(ref input);
    }

    private static NativeInput CreateKeyInput(
        ushort virtualKey,
        bool up)
    {
        return new NativeInput
        {
            Type = InputKeyboard,
            Value = new NativeInputUnion
            {
                Keyboard = new NativeKeyboardInput
                {
                    VirtualKey = virtualKey,
                    Flags = up ? KeyUp : 0,
                },
            },
        };
    }

    private static void Send(ref NativeInput input)
    {
        if (SendInput(
                1,
                ref input,
                Marshal.SizeOf<NativeInput>()) != 1)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Windows rejected a ScreenBridge touchpad input event.");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            ResetGesture();
            Array.Clear(_activeContacts);
            Array.Clear(_contactConfidence);
            _virtualMouse.Dispose();
            _disposed = true;
        }
    }

    private enum GestureMode
    {
        None,
        Pointer,
        TwoFingerPending,
        TwoFingerNavigation,
        Scroll,
        Magnify,
        MultiFingerSwipe,
        Drag,
        AuxiliaryDrag,
        ThreeFingerDragPending,
        ThreeFingerDrag,
        Consumed,
    }

    private enum TouchpadButton
    {
        Left,
        Right,
        Middle,
    }

    private enum TouchpadSwipe
    {
        TwoBack,
        TwoForward,
        ThreeUp,
        ThreeDown,
        ThreeLeft,
        ThreeRight,
        FourUp,
        FourDown,
        FourLeft,
        FourRight,
    }

    private readonly record struct Point(double X, double Y)
    {
        internal double Length => Magnitude(X, Y);

        public static Point operator -(Point left, Point right)
        {
            return new Point(left.X - right.X, left.Y - right.Y);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeInput
    {
        internal uint Type;
        internal NativeInputUnion Value;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct NativeInputUnion
    {
        [FieldOffset(0)]
        internal NativeMouseInput Mouse;

        [FieldOffset(0)]
        internal NativeKeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMouseInput
    {
        internal int X;
        internal int Y;
        internal uint MouseData;
        internal uint Flags;
        internal uint Time;
        internal UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeKeyboardInput
    {
        internal ushort VirtualKey;
        internal ushort ScanCode;
        internal uint Flags;
        internal uint Time;
        internal UIntPtr ExtraInfo;
    }

    [DllImport(
        "user32.dll",
        SetLastError = true)]
    private static extern uint SendInput(
        uint inputCount,
        [In] ref NativeInput inputs,
        int inputSize);

    [DllImport(
        "user32.dll",
        SetLastError = true)]
    private static extern uint SendInput(
        uint inputCount,
        [In] NativeInput[] inputs,
        int inputSize);
}
