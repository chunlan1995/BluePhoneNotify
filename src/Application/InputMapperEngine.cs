using PhoneNotify.Domain;

namespace PhoneNotify.Application;

internal readonly record struct TouchCommand(long PointerId, TouchAction Action, Point Point);

internal sealed record InputStepOutput(
    IReadOnlyList<TouchCommand> Commands,
    bool LockCursor,
    bool RecenterCursor,
    WorkbenchMode? RequestedMode,
    bool? RequestedLockMouse,
    bool? RequestedToggleKeyHints = null);

/// <summary>
/// Dynamically maps up to 64 configured bindings onto 8 concurrent touch slots (PointerId 10..17),
/// staying strictly within Android/scrcpy's 10-finger limit alongside Wheel (1) and Aim/FreeLook (2/3).
/// </summary>
internal sealed class TouchSlotAllocator
{
    public const long FirstSlotId = 10;
    public const int MaxConcurrentSlots = 8;

    private readonly int[] _slotOwner = new int[MaxConcurrentSlots]; // binding index, or -1 if free
    private readonly Dictionary<int, long> _bindingToPointer = new();

    public TouchSlotAllocator()
    {
        Array.Fill(_slotOwner, -1);
    }

    public int ActiveBindingCount => _bindingToPointer.Count;

    public bool TryGetSlot(int bindingIndex, out long pointerId) =>
        _bindingToPointer.TryGetValue(bindingIndex, out pointerId);

    public bool TryAcquire(int bindingIndex, out long pointerId)
    {
        if (_bindingToPointer.TryGetValue(bindingIndex, out pointerId))
        {
            return true;
        }

        for (int i = 0; i < MaxConcurrentSlots; i++)
        {
            if (_slotOwner[i] < 0)
            {
                _slotOwner[i] = bindingIndex;
                pointerId = FirstSlotId + i;
                _bindingToPointer[bindingIndex] = pointerId;
                return true;
            }
        }

        pointerId = -1;
        return false;
    }

    public bool Release(int bindingIndex, out long pointerId)
    {
        if (!_bindingToPointer.Remove(bindingIndex, out pointerId))
        {
            return false;
        }

        int idx = (int)(pointerId - FirstSlotId);
        if (idx >= 0 && idx < MaxConcurrentSlots)
        {
            _slotOwner[idx] = -1;
        }

        return true;
    }

    public void Clear()
    {
        Array.Fill(_slotOwner, -1);
        _bindingToPointer.Clear();
    }
}

internal sealed class InputMapperEngine
{
    public const long WheelPointerId = 1;
    public const long AimPointerId = 2;
    public const long FreeLookPointerId = 3;
    public const long BindingPointerBaseId = TouchSlotAllocator.FirstSlotId;
    public const long TwoFingerFirstId = 90;
    public const long TwoFingerSecondId = 91;
    public const long NormalPointerId = 99;

    private const int WheelTapPulseMs = 48;
    private const int TurboDownDutyMs = 24;

    private sealed class TurboState
    {
        public bool IsFingerDown;
        public long NextTransitionMs;
    }

    private sealed class ActiveSwipeState
    {
        public int BindingIndex;
        public long StartMs;
        public int DurationMs;
        public Point StartPoint;
        public Point EndPoint;
    }

    private sealed class ActivePulseState
    {
        public int BindingIndex;
        public long ReleaseAtMs;
        public Point TargetPoint;
    }

    private readonly Dictionary<long, Point> _activePointers = new();
    private readonly TouchSlotAllocator _slotAllocator = new();
    private readonly HashSet<int> _heldStandardBindings = [];
    private readonly Dictionary<int, TurboState> _activeTurbos = new();
    private readonly Dictionary<int, ActiveSwipeState> _activeSwipes = new();
    private readonly Dictionary<int, ActivePulseState> _activePulses = new();
    private readonly HashSet<int> _prevTriggerHeld = [];
    private readonly HashSet<Keys> _blockedKeys = [];

    private bool _oldF8;
    private bool _oldF1;
    private bool _oldF12;
    private bool _oldFreeCursorKey;
    private bool _freeCursorToggled;
    private bool _wasInFreeCursor;
    private bool _needRecenter = true;

    private Point _aimPoint;
    private float _aimAccumX;
    private float _aimAccumY;

    private int _activeFreeLookIndex = -1;
    private Point _freeLookPoint;
    private float _freeLookAccumX;
    private float _freeLookAccumY;

    private int _activeFollowAimBindingIndex = -1;
    private Point _followAimPoint;
    private float _followAimAccumX;
    private float _followAimAccumY;

    public int ActivePointerCount => _activePointers.Count;
    public int HeldKeyCount => _heldStandardBindings.Count + _activeTurbos.Count + (_activeFreeLookIndex >= 0 ? 1 : 0);
    public bool IsFreeCursorActive => _wasInFreeCursor;
    public bool IsFreeLookActive => _activeFreeLookIndex >= 0;

    public static bool IsInputFocused(IntPtr foreground, IntPtr overlayWindow, IntPtr hostWindow, bool isPointerDragging) =>
        foreground == overlayWindow || foreground == hostWindow || (isPointerDragging && foreground == hostWindow);

    public static bool ShouldRecenter(Point p, Size screen, GameProfile profile) =>
        Math.Abs(p.X - profile.AimX * screen.Width) > profile.LookRange * screen.Width ||
        Math.Abs(p.Y - profile.AimY * screen.Height) > profile.LookRange * screen.Height ||
        p.X < 2 || p.X >= screen.Width - 2 ||
        p.Y < 2 || p.Y >= screen.Height - 2;

    public static bool ShouldRecenterAround(Point p, float anchorNormX, float anchorNormY, float rangeNorm, Size screen) =>
        Math.Abs(p.X - anchorNormX * screen.Width) > rangeNorm * screen.Width ||
        Math.Abs(p.Y - anchorNormY * screen.Height) > rangeNorm * screen.Height ||
        p.X < 2 || p.X >= screen.Width - 2 ||
        p.Y < 2 || p.Y >= screen.Height - 2;

    public IReadOnlyList<TouchCommand> BeginPlayMode(GameProfile profile, Func<Keys, bool> isKeyDown)
    {
        var releaseCommands = ReleaseAll();
        _oldF8 = isKeyDown(Keys.F8);
        _oldF1 = isKeyDown(Keys.F1);
        _oldF12 = isKeyDown(Keys.F12);
        _oldFreeCursorKey = isKeyDown(profile.FreeCursorKey);
        _freeCursorToggled = false;
        _wasInFreeCursor = false;
        _needRecenter = true;
        _aimAccumX = 0f;
        _aimAccumY = 0f;

        CaptureInitiallyHeldKeys(profile, isKeyDown);
        return releaseCommands;
    }

    public void SyncEdgeStates(Func<Keys, bool> isKeyDown, Keys freeCursorKey = Keys.Menu)
    {
        _oldF8 = isKeyDown(Keys.F8);
        _oldF1 = isKeyDown(Keys.F1);
        _oldF12 = isKeyDown(Keys.F12);
        _oldFreeCursorKey = isKeyDown(freeCursorKey);
    }

    public void ResetAimAnchorOnOrientationChange()
    {
        _needRecenter = true;
        _aimAccumX = 0f;
        _aimAccumY = 0f;
    }

    public TouchCommand? TrackTouch(long pointerId, Point point, bool down)
    {
        if (down)
        {
            var action = _activePointers.ContainsKey(pointerId) ? TouchAction.Move : TouchAction.Down;
            _activePointers[pointerId] = point;
            return new TouchCommand(pointerId, action, point);
        }

        if (_activePointers.Remove(pointerId, out var lastPoint))
        {
            return new TouchCommand(pointerId, TouchAction.Up, lastPoint);
        }

        return null;
    }

    public IReadOnlyList<TouchCommand> ReleaseAll()
    {
        var commands = new List<TouchCommand>(_activePointers.Count);
        foreach (var (id, lastPoint) in _activePointers)
        {
            commands.Add(new TouchCommand(id, TouchAction.Up, lastPoint));
        }

        _activePointers.Clear();
        _slotAllocator.Clear();
        _heldStandardBindings.Clear();
        _activeTurbos.Clear();
        _activeSwipes.Clear();
        _activePulses.Clear();
        _prevTriggerHeld.Clear();
        _blockedKeys.Clear();

        _needRecenter = true;
        _freeCursorToggled = false;
        _wasInFreeCursor = false;
        _aimAccumX = 0f;
        _aimAccumY = 0f;
        _activeFreeLookIndex = -1;
        _freeLookAccumX = 0f;
        _freeLookAccumY = 0f;
        _activeFollowAimBindingIndex = -1;
        _followAimAccumX = 0f;
        _followAimAccumY = 0f;
        return commands;
    }

    public InputStepOutput Step(
        bool isPlayMode,
        bool isFocused,
        bool isNormalPointerDragging,
        bool lockMouse,
        Point mouseDelta,
        Size screen,
        GameProfile profile,
        Func<Keys, bool> isKeyDown,
        int wheelSteps = 0,
        long? nowMsOverride = null)
    {
        long nowMs = nowMsOverride ?? Environment.TickCount64;
        var commands = new List<TouchCommand>();
        bool f8 = isKeyDown(Keys.F8);

        if (!isFocused)
        {
            _oldF8 = f8;
            if (isPlayMode)
            {
                commands.AddRange(ReleaseAll());
                return new InputStepOutput(commands, LockCursor: false, RecenterCursor: false, WorkbenchMode.Browse, null);
            }

            if (isNormalPointerDragging)
            {
                commands.AddRange(ReleaseAll());
            }

            return new InputStepOutput(commands, LockCursor: false, RecenterCursor: false, null, null);
        }

        if (f8 && !_oldF8)
        {
            _oldF8 = true;
            var nextMode = isPlayMode ? WorkbenchMode.Browse : WorkbenchMode.Play;
            commands.AddRange(ReleaseAll());
            return new InputStepOutput(commands, LockCursor: false, RecenterCursor: false, nextMode, null);
        }
        _oldF8 = f8;

        bool f12 = isKeyDown(Keys.F12);
        bool? toggleKeyHints = null;
        if (f12 && !_oldF12)
        {
            toggleKeyHints = true;
        }
        _oldF12 = f12;

        if (isKeyDown(Keys.Escape))
        {
            if (isPlayMode)
            {
                commands.AddRange(ReleaseAll());
                return new InputStepOutput(commands, LockCursor: false, RecenterCursor: false, WorkbenchMode.Browse, null, toggleKeyHints);
            }

            return new InputStepOutput(commands, LockCursor: false, RecenterCursor: false, null, null, toggleKeyHints);
        }

        if (!isPlayMode || screen.Width <= 0 || screen.Height <= 0)
        {
            return new InputStepOutput(commands, LockCursor: false, RecenterCursor: false, null, null, toggleKeyHints);
        }

        // Unblock initially-held keys once physically released.
        foreach (var blocked in _blockedKeys.ToArray())
        {
            if (!IsLogicalKeyDown(blocked, isKeyDown))
            {
                _blockedKeys.Remove(blocked);
            }
        }

        bool IsEffectiveKeyDown(Keys key) =>
            key != Keys.None &&
            !GameKeys.IsWheelBinding(key) &&
            !_blockedKeys.Contains(GameKeys.NormalizeKey(key)) &&
            IsLogicalKeyDown(key, isKeyDown);

        // F1 toggles persistent lockMouse check; FreeCursorKey (Alt by default) supports Toggle or Hold!
        bool f1 = isKeyDown(Keys.F1);
        bool? requestedLockMouse = null;
        if (f1 && !_oldF1)
        {
            lockMouse = !lockMouse;
            requestedLockMouse = lockMouse;
            _freeCursorToggled = !lockMouse;
        }
        _oldF1 = f1;

        bool freeKeyNow = profile.FreeCursorKey != Keys.None && IsLogicalKeyDown(profile.FreeCursorKey, isKeyDown);
        if (profile.AltCursorMode == FreeCursorTriggerMode.Toggle)
        {
            if (freeKeyNow && !_oldFreeCursorKey)
            {
                _freeCursorToggled = !_freeCursorToggled;
            }
        }
        _oldFreeCursorKey = freeKeyNow;

        bool freeCursor = !lockMouse ||
                          (profile.AltCursorMode == FreeCursorTriggerMode.Toggle
                              ? _freeCursorToggled
                              : freeKeyNow);

        if (freeCursor != _wasInFreeCursor)
        {
            if (freeCursor)
            {
                // CRITICAL FPS UX: Only release camera aim & mouse-button bindings (e.g. LButton fire / RButton ADS)
                // so the player can loot/click the map while WASD movement continues uninterrupted!
                ReleaseMouseDrivenPointers(profile, commands);
            }
            else
            {
                // Returning to locked crosshair: release any direct Browse click pointer and block LButton if still held from a UI click
                Emit(commands, TrackTouch(NormalPointerId, Point.Empty, down: false));
                if (IsLogicalKeyDown(Keys.LButton, isKeyDown))
                {
                    _blockedKeys.Add(Keys.LButton);
                }

                if (IsLogicalKeyDown(Keys.RButton, isKeyDown))
                {
                    _blockedKeys.Add(Keys.RButton);
                }

                _needRecenter = true;
                _aimAccumX = 0f;
                _aimAccumY = 0f;
            }

            _wasInFreeCursor = freeCursor;
        }

        // 1. Movement Joystick (always active even while FreeCursor is open so WASD running never drops!)
        StepMovementWheel(profile, screen, IsEffectiveKeyDown, commands);

        // 2. Touch Bindings (Tap, TurboTap, Swipe, FreeLook, FollowAimTap, WheelUp/WheelDown)
        // When FreeCursor is active, mouse-button bindings and mouse wheel weapon bindings are suppressed
        // so left/right clicks and scroll wheel interact naturally with the game's inventory/map UI!
        StepBindings(
            profile,
            screen,
            freeCursor,
            wheelSteps,
            nowMs,
            IsEffectiveKeyDown,
            commands);

        // 3. Camera Look / Free-Look Eye / Follow-Aim Fire
        bool shouldLockCursor = false;
        bool shouldRecenterCursor = false;

        if (!freeCursor)
        {
            StepCameraAndFreeLook(
                profile,
                screen,
                mouseDelta,
                IsEffectiveKeyDown,
                commands,
                out shouldLockCursor,
                out shouldRecenterCursor);
        }

        return new InputStepOutput(commands, shouldLockCursor, shouldRecenterCursor, null, requestedLockMouse, toggleKeyHints);
    }

    private void StepMovementWheel(
        GameProfile profile,
        Size screen,
        Func<Keys, bool> isEffectiveKeyDown,
        List<TouchCommand> commands)
    {
        if (!profile.WheelEnabled)
        {
            Emit(commands, TrackTouch(WheelPointerId, Point.Empty, down: false));
            return;
        }

        int dx = (isEffectiveKeyDown(profile.WheelRightKey) ? 1 : 0) - (isEffectiveKeyDown(profile.WheelLeftKey) ? 1 : 0);
        int dy = (isEffectiveKeyDown(profile.WheelDownKey) ? 1 : 0) - (isEffectiveKeyDown(profile.WheelUpKey) ? 1 : 0);

        if (dx != 0 || dy != 0)
        {
            float norm = MathF.Sqrt(dx * dx + dy * dy);
            var center = ScalePoint(profile.WheelX, profile.WheelY, screen);
            if (!_activePointers.ContainsKey(WheelPointerId))
            {
                Emit(commands, TrackTouch(WheelPointerId, center, down: true));
            }

            float radiusMultiplier = 1.0f;
            if (profile.WheelSprintKey != Keys.None && isEffectiveKeyDown(profile.WheelSprintKey))
            {
                radiusMultiplier = profile.WheelSprintMultiplier;
            }
            else if (profile.WheelWalkKey != Keys.None && isEffectiveKeyDown(profile.WheelWalkKey))
            {
                radiusMultiplier = profile.WheelWalkMultiplier;
            }

            float effectiveRadius = Math.Clamp(profile.Radius * radiusMultiplier, 0.01f, 0.45f);
            center.Offset(
                (int)MathF.Round(dx / norm * effectiveRadius * screen.Height),
                (int)MathF.Round(dy / norm * effectiveRadius * screen.Height));
            center = ClampToScreen(center, screen);
            Emit(commands, TrackTouch(WheelPointerId, center, down: true));
        }
        else
        {
            Emit(commands, TrackTouch(WheelPointerId, Point.Empty, down: false));
        }
    }

    private void StepBindings(
        GameProfile profile,
        Size screen,
        bool freeCursor,
        int wheelSteps,
        long nowMs,
        Func<Keys, bool> isEffectiveKeyDown,
        List<TouchCommand> commands)
    {
        // Advance in-flight timed pulses (WheelUp / WheelDown weapon taps)
        foreach (var (bIdx, pulse) in _activePulses.ToArray())
        {
            if (nowMs >= pulse.ReleaseAtMs)
            {
                _activePulses.Remove(bIdx);
                if (_slotAllocator.Release(bIdx, out long slotId))
                {
                    Emit(commands, TrackTouch(slotId, Point.Empty, down: false));
                }
            }
        }

        // Advance in-flight directional swipes
        foreach (var (bIdx, swipe) in _activeSwipes.ToArray())
        {
            float t = Math.Clamp((float)(nowMs - swipe.StartMs) / Math.Max(1, swipe.DurationMs), 0f, 1f);
            if (t >= 1f)
            {
                _activeSwipes.Remove(bIdx);
                if (_slotAllocator.Release(bIdx, out long slotId))
                {
                    Emit(commands, TrackTouch(slotId, swipe.EndPoint, down: true));
                    Emit(commands, TrackTouch(slotId, Point.Empty, down: false));
                }
            }
            else if (_slotAllocator.TryGetSlot(bIdx, out long slotId))
            {
                var pos = new Point(
                    (int)MathF.Round(swipe.StartPoint.X + (swipe.EndPoint.X - swipe.StartPoint.X) * t),
                    (int)MathF.Round(swipe.StartPoint.Y + (swipe.EndPoint.Y - swipe.StartPoint.Y) * t));
                Emit(commands, TrackTouch(slotId, pos, down: true));
            }
        }

        int newFreeLookCandidate = -1;

        for (int i = 0; i < profile.Bindings.Count; i++)
        {
            var binding = profile.Bindings[i];
            bool suppressedByFreeCursor = freeCursor &&
                                          (GameKeys.IsMouseButton(binding.Key) || GameKeys.IsWheelBinding(binding.Key));

            // WheelUp / WheelDown transient tap triggers
            if (GameKeys.IsWheelBinding(binding.Key))
            {
                bool wheelTriggered = !suppressedByFreeCursor &&
                                      ((binding.Key == GameKeys.WheelUp && wheelSteps > 0) ||
                                       (binding.Key == GameKeys.WheelDown && wheelSteps < 0));
                if (wheelTriggered)
                {
                    TriggerBindingActionOnWheel(i, binding, screen, nowMs, commands);
                }

                continue;
            }

            bool down = !suppressedByFreeCursor && isEffectiveKeyDown(binding.Key);
            bool wasTriggerHeld = _prevTriggerHeld.Contains(i);
            if (down)
            {
                _prevTriggerHeld.Add(i);
            }
            else
            {
                _prevTriggerHeld.Remove(i);
            }

            switch (binding.Kind)
            {
                case TouchBindingKind.FreeLook:
                    if (down && !freeCursor && newFreeLookCandidate < 0)
                    {
                        newFreeLookCandidate = i;
                    }
                    break;

                case TouchBindingKind.Swipe:
                    if (down && !wasTriggerHeld && !_activeSwipes.ContainsKey(i))
                    {
                        StartSwipe(i, binding, screen, nowMs, commands);
                    }
                    break;

                case TouchBindingKind.TurboTap:
                    StepTurboBinding(i, binding, down, screen, nowMs, commands);
                    break;

                case TouchBindingKind.FollowAimTap:
                    StepFollowAimBinding(i, binding, down, screen, commands);
                    break;

                default: // TouchBindingKind.Tap
                    StepStandardTapBinding(i, binding, down, screen, commands);
                    break;
            }
        }

        // Transition FreeLook eye state
        if (newFreeLookCandidate != _activeFreeLookIndex)
        {
            if (_activeFreeLookIndex >= 0)
            {
                Emit(commands, TrackTouch(FreeLookPointerId, Point.Empty, down: false));
                _activeFreeLookIndex = -1;
                _freeLookAccumX = 0f;
                _freeLookAccumY = 0f;
            }

            if (newFreeLookCandidate >= 0)
            {
                // Suspend main aim pointer cleanly while FreeLook eye takes over mouse movement
                Emit(commands, TrackTouch(AimPointerId, Point.Empty, down: false));
                _activeFreeLookIndex = newFreeLookCandidate;
                var eyeBinding = profile.Bindings[newFreeLookCandidate];
                _freeLookPoint = ScalePoint(eyeBinding.X, eyeBinding.Y, screen);
                _freeLookAccumX = 0f;
                _freeLookAccumY = 0f;
                Emit(commands, TrackTouch(FreeLookPointerId, _freeLookPoint, down: true));
            }
        }
    }

    private void TriggerBindingActionOnWheel(
        int index,
        TouchBinding binding,
        Size screen,
        long nowMs,
        List<TouchCommand> commands)
    {
        if (binding.Kind == TouchBindingKind.Swipe)
        {
            if (!_activeSwipes.ContainsKey(index))
            {
                StartSwipe(index, binding, screen, nowMs, commands);
            }

            return;
        }

        var target = ScalePoint(binding.X, binding.Y, screen);
        if (_activePulses.TryGetValue(index, out var existing))
        {
            existing.ReleaseAtMs = nowMs + WheelTapPulseMs;
            return;
        }

        if (_slotAllocator.TryAcquire(index, out long slotId))
        {
            _activePulses[index] = new ActivePulseState
            {
                BindingIndex = index,
                ReleaseAtMs = nowMs + WheelTapPulseMs,
                TargetPoint = target
            };
            Emit(commands, TrackTouch(slotId, target, down: true));
        }
    }

    private void StartSwipe(int index, TouchBinding binding, Size screen, long nowMs, List<TouchCommand> commands)
    {
        if (!_slotAllocator.TryAcquire(index, out long slotId))
        {
            return;
        }

        var start = ScalePoint(binding.X, binding.Y, screen);
        var end = ScalePoint(binding.EndX, binding.EndY, screen);
        _activeSwipes[index] = new ActiveSwipeState
        {
            BindingIndex = index,
            StartMs = nowMs,
            DurationMs = Math.Clamp(binding.SwipeDurationMs, 25, 1000),
            StartPoint = start,
            EndPoint = end
        };
        Emit(commands, TrackTouch(slotId, start, down: true));
    }

    private void StepTurboBinding(
        int index,
        TouchBinding binding,
        bool down,
        Size screen,
        long nowMs,
        List<TouchCommand> commands)
    {
        if (!down)
        {
            if (_activeTurbos.Remove(index, out var ended) && ended.IsFingerDown)
            {
                if (_slotAllocator.Release(index, out long slotId))
                {
                    Emit(commands, TrackTouch(slotId, Point.Empty, down: false));
                }
            }
            else
            {
                _slotAllocator.Release(index, out _);
            }

            return;
        }

        int cps = Math.Clamp(binding.TurboCps <= 0 ? 12 : binding.TurboCps, 2, 40);
        int periodMs = Math.Max(25, 1000 / cps);
        int downMs = Math.Min(TurboDownDutyMs, periodMs / 2);
        int upMs = Math.Max(12, periodMs - downMs);
        var target = ScalePoint(binding.X, binding.Y, screen);

        if (!_activeTurbos.TryGetValue(index, out var turbo))
        {
            if (_slotAllocator.TryAcquire(index, out long slotId))
            {
                _activeTurbos[index] = new TurboState
                {
                    IsFingerDown = true,
                    NextTransitionMs = nowMs + downMs
                };
                Emit(commands, TrackTouch(slotId, target, down: true));
            }

            return;
        }

        if (nowMs < turbo.NextTransitionMs)
        {
            return;
        }

        if (turbo.IsFingerDown)
        {
            turbo.IsFingerDown = false;
            turbo.NextTransitionMs = nowMs + upMs;
            if (_slotAllocator.Release(index, out long slotId))
            {
                Emit(commands, TrackTouch(slotId, Point.Empty, down: false));
            }
        }
        else if (_slotAllocator.TryAcquire(index, out long slotId))
        {
            turbo.IsFingerDown = true;
            turbo.NextTransitionMs = nowMs + downMs;
            Emit(commands, TrackTouch(slotId, target, down: true));
        }
    }

    private void StepStandardTapBinding(
        int index,
        TouchBinding binding,
        bool down,
        Size screen,
        List<TouchCommand> commands)
    {
        bool wasDown = _heldStandardBindings.Contains(index);
        if (down == wasDown)
        {
            return;
        }

        if (down)
        {
            if (_slotAllocator.TryAcquire(index, out long slotId))
            {
                _heldStandardBindings.Add(index);
                Emit(commands, TrackTouch(slotId, ScalePoint(binding.X, binding.Y, screen), down: true));
            }
        }
        else
        {
            _heldStandardBindings.Remove(index);
            if (_slotAllocator.Release(index, out long slotId))
            {
                Emit(commands, TrackTouch(slotId, Point.Empty, down: false));
            }
        }
    }

    private void StepFollowAimBinding(
        int index,
        TouchBinding binding,
        bool down,
        Size screen,
        List<TouchCommand> commands)
    {
        bool wasDown = _heldStandardBindings.Contains(index);
        if (down == wasDown)
        {
            return;
        }

        if (down)
        {
            if (_slotAllocator.TryAcquire(index, out long slotId))
            {
                // Suspend regular AimPointer while FollowAim fire finger carries aim drag
                Emit(commands, TrackTouch(AimPointerId, Point.Empty, down: false));
                _heldStandardBindings.Add(index);
                _activeFollowAimBindingIndex = index;
                _followAimPoint = ScalePoint(binding.X, binding.Y, screen);
                _followAimAccumX = 0f;
                _followAimAccumY = 0f;
                Emit(commands, TrackTouch(slotId, _followAimPoint, down: true));
            }
        }
        else
        {
            _heldStandardBindings.Remove(index);
            if (_activeFollowAimBindingIndex == index)
            {
                _activeFollowAimBindingIndex = -1;
                _followAimAccumX = 0f;
                _followAimAccumY = 0f;
            }

            if (_slotAllocator.Release(index, out long slotId))
            {
                Emit(commands, TrackTouch(slotId, Point.Empty, down: false));
            }
        }
    }

    private void StepCameraAndFreeLook(
        GameProfile profile,
        Size screen,
        Point mouseDelta,
        Func<Keys, bool> isEffectiveKeyDown,
        List<TouchCommand> commands,
        out bool shouldLockCursor,
        out bool shouldRecenterCursor)
    {
        shouldLockCursor = false;
        shouldRecenterCursor = false;

        var mode = profile.EffectiveCameraMode;
        bool cameraEngaged = mode switch
        {
            CameraControlMode.FpsLocked => true,
            CameraControlMode.HoldKey => isEffectiveKeyDown(profile.CameraHoldKey),
            _ => false
        };

        // Even if camera is disabled, holding a FreeLook eye key locks cursor temporarily to pan the eye
        if (!cameraEngaged && _activeFreeLookIndex < 0)
        {
            if (_activePointers.ContainsKey(AimPointerId))
            {
                Emit(commands, TrackTouch(AimPointerId, Point.Empty, down: false));
            }

            _needRecenter = true;
            return;
        }

        shouldLockCursor = true;
        if (_needRecenter)
        {
            _needRecenter = false;
            shouldRecenterCursor = true;
            return;
        }

        // Case A: FreeLook Eye is currently held — route mouse deltas exclusively to FreeLookPointerId
        if (_activeFreeLookIndex >= 0 && _activeFreeLookIndex < profile.Bindings.Count)
        {
            if (mouseDelta.X != 0 || mouseDelta.Y != 0)
            {
                shouldRecenterCursor = true;
                var eye = profile.Bindings[_activeFreeLookIndex];
                float mult = eye.FreeLookSensitivity <= 0f ? 1f : eye.FreeLookSensitivity;
                _freeLookAccumX += mouseDelta.X * profile.Sensitivity * mult;
                _freeLookAccumY += mouseDelta.Y * profile.VerticalSensitivity * mult * (profile.InvertY ? -1f : 1f);

                int stepX = (int)MathF.Truncate(_freeLookAccumX);
                int stepY = (int)MathF.Truncate(_freeLookAccumY);
                if (stepX != 0 || stepY != 0)
                {
                    _freeLookAccumX -= stepX;
                    _freeLookAccumY -= stepY;
                    _freeLookPoint.Offset(stepX, stepY);

                    if (ShouldRecenterAround(_freeLookPoint, eye.X, eye.Y, Math.Max(0.18f, profile.LookRange), screen))
                    {
                        Emit(commands, TrackTouch(FreeLookPointerId, Point.Empty, down: false));
                        _freeLookPoint = ScalePoint(eye.X, eye.Y, screen);
                        _freeLookAccumX = 0f;
                        _freeLookAccumY = 0f;
                    }

                    Emit(commands, TrackTouch(FreeLookPointerId, _freeLookPoint, down: true));
                }
            }

            return;
        }

        // Optional gentle vertical recoil compensation while LButton fire binding is held in FPS mode
        float recoilY = 0f;
        if (mode == CameraControlMode.FpsLocked &&
            profile.FireRecoilVerticalSpeed > 0f &&
            IsFiringWithLeftButton(profile))
        {
            recoilY = profile.FireRecoilVerticalSpeed;
        }

        // Case B: Follow-Aim right-hand fire finger is held — route aim movement + recoil onto that fire slot
        if (_activeFollowAimBindingIndex >= 0 &&
            _activeFollowAimBindingIndex < profile.Bindings.Count &&
            _slotAllocator.TryGetSlot(_activeFollowAimBindingIndex, out long followSlotId))
        {
            if (mouseDelta.X != 0 || mouseDelta.Y != 0 || recoilY > 0f)
            {
                shouldRecenterCursor = mouseDelta.X != 0 || mouseDelta.Y != 0;
                _followAimAccumX += mouseDelta.X * profile.Sensitivity;
                _followAimAccumY += mouseDelta.Y * profile.VerticalSensitivity * (profile.InvertY ? -1f : 1f) + recoilY;

                int stepX = (int)MathF.Truncate(_followAimAccumX);
                int stepY = (int)MathF.Truncate(_followAimAccumY);
                if (stepX != 0 || stepY != 0)
                {
                    _followAimAccumX -= stepX;
                    _followAimAccumY -= stepY;
                    _followAimPoint = ClampToScreen(new Point(_followAimPoint.X + stepX, _followAimPoint.Y + stepY), screen);
                    Emit(commands, TrackTouch(followSlotId, _followAimPoint, down: true));
                }
            }

            return;
        }

        // Case C: Standard FPS / RPG AimPointerId camera look
        if (mouseDelta.X != 0 || mouseDelta.Y != 0 || recoilY > 0f)
        {
            shouldRecenterCursor = mouseDelta.X != 0 || mouseDelta.Y != 0;
            if (!_activePointers.ContainsKey(AimPointerId))
            {
                _aimPoint = ScalePoint(profile.AimX, profile.AimY, screen);
                _aimAccumX = 0f;
                _aimAccumY = 0f;
                Emit(commands, TrackTouch(AimPointerId, _aimPoint, down: true));
            }
            else
            {
                _aimAccumX += mouseDelta.X * profile.Sensitivity;
                _aimAccumY += mouseDelta.Y * profile.VerticalSensitivity * (profile.InvertY ? -1f : 1f) + recoilY;

                int stepX = (int)MathF.Truncate(_aimAccumX);
                int stepY = (int)MathF.Truncate(_aimAccumY);
                if (stepX != 0 || stepY != 0)
                {
                    _aimAccumX -= stepX;
                    _aimAccumY -= stepY;
                    _aimPoint.Offset(stepX, stepY);

                    if (ShouldRecenter(_aimPoint, screen, profile))
                    {
                        Emit(commands, TrackTouch(AimPointerId, Point.Empty, down: false));
                        _aimPoint = ScalePoint(profile.AimX, profile.AimY, screen);
                        _aimAccumX = 0f;
                        _aimAccumY = 0f;
                    }

                    Emit(commands, TrackTouch(AimPointerId, _aimPoint, down: true));
                }
            }
        }
    }

    private bool IsFiringWithLeftButton(GameProfile profile)
    {
        foreach (int idx in _heldStandardBindings)
        {
            if (idx >= 0 && idx < profile.Bindings.Count && profile.Bindings[idx].Key == Keys.LButton)
            {
                return true;
            }
        }

        return false;
    }

    private void ReleaseMouseDrivenPointers(GameProfile profile, List<TouchCommand> commands)
    {
        Emit(commands, TrackTouch(AimPointerId, Point.Empty, down: false));
        Emit(commands, TrackTouch(FreeLookPointerId, Point.Empty, down: false));
        _activeFreeLookIndex = -1;
        _freeLookAccumX = 0f;
        _freeLookAccumY = 0f;

        for (int i = 0; i < profile.Bindings.Count; i++)
        {
            if (!GameKeys.IsMouseButton(profile.Bindings[i].Key))
            {
                continue;
            }

            _prevTriggerHeld.Remove(i);
            _heldStandardBindings.Remove(i);
            _activeTurbos.Remove(i);
            _activeSwipes.Remove(i);
            _activePulses.Remove(i);
            if (_activeFollowAimBindingIndex == i)
            {
                _activeFollowAimBindingIndex = -1;
            }

            if (_slotAllocator.Release(i, out long slotId))
            {
                Emit(commands, TrackTouch(slotId, Point.Empty, down: false));
            }
        }
    }

    private void CaptureInitiallyHeldKeys(GameProfile profile, Func<Keys, bool> isKeyDown)
    {
        void BlockIfHeld(Keys key)
        {
            if (key != Keys.None && !GameKeys.IsWheelBinding(key) && IsLogicalKeyDown(key, isKeyDown))
            {
                _blockedKeys.Add(GameKeys.NormalizeKey(key));
            }
        }

        if (profile.WheelEnabled)
        {
            BlockIfHeld(profile.WheelUpKey);
            BlockIfHeld(profile.WheelDownKey);
            BlockIfHeld(profile.WheelLeftKey);
            BlockIfHeld(profile.WheelRightKey);
        }

        if (profile.EffectiveCameraMode == CameraControlMode.HoldKey)
        {
            BlockIfHeld(profile.CameraHoldKey);
        }

        foreach (var binding in profile.Bindings)
        {
            BlockIfHeld(binding.Key);
        }
    }

    private static bool IsLogicalKeyDown(Keys key, Func<Keys, bool> isKeyDown) => key switch
    {
        Keys.Menu or Keys.LMenu or Keys.RMenu =>
            isKeyDown(Keys.Menu) || isKeyDown(Keys.LMenu) || isKeyDown(Keys.RMenu),
        Keys.ShiftKey =>
            isKeyDown(Keys.ShiftKey) || isKeyDown(Keys.LShiftKey) || isKeyDown(Keys.RShiftKey),
        Keys.ControlKey =>
            isKeyDown(Keys.ControlKey) || isKeyDown(Keys.LControlKey) || isKeyDown(Keys.RControlKey),
        _ => isKeyDown(key)
    };

    private static Point ScalePoint(float normX, float normY, Size screen) =>
        ClampToScreen(new Point((int)(normX * screen.Width), (int)(normY * screen.Height)), screen);

    private static Point ClampToScreen(Point p, Size screen) =>
        new(Math.Clamp(p.X, 0, Math.Max(0, screen.Width - 1)),
            Math.Clamp(p.Y, 0, Math.Max(0, screen.Height - 1)));

    private static void Emit(List<TouchCommand> commands, TouchCommand? command)
    {
        if (command.HasValue)
        {
            commands.Add(command.Value);
        }
    }
}
