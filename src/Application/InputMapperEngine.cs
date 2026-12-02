using PhoneNotify.Domain;

namespace PhoneNotify.Application;

internal readonly record struct TouchCommand(long PointerId, TouchAction Action, Point Point);

internal sealed record InputStepOutput(
    IReadOnlyList<TouchCommand> Commands,
    bool LockCursor,
    bool RecenterCursor,
    WorkbenchMode? RequestedMode,
    bool? RequestedLockMouse);

internal sealed class InputMapperEngine
{
    public const long WheelPointerId = 1;
    public const long AimPointerId = 2;
    public const long BindingPointerBaseId = 10;
    public const long TwoFingerFirstId = 90;
    public const long TwoFingerSecondId = 91;
    public const long NormalPointerId = 99;

    private static readonly Keys[] MovementKeys = [Keys.W, Keys.A, Keys.S, Keys.D];

    private readonly Dictionary<long, Point> _activePointers = new();
    private readonly HashSet<Keys> _heldBindings = [];
    private readonly HashSet<Keys> _blockedKeys = [];

    private bool _oldF8;
    private bool _oldF1;
    private bool _altReleased;
    private bool _needRecenter = true;
    private Point _aimPoint;
    private float _aimAccumX;
    private float _aimAccumY;

    public int ActivePointerCount => _activePointers.Count;
    public int HeldKeyCount => _heldBindings.Count;
    public bool IsFreeCursorActive => _altReleased;

    public static bool IsInputFocused(IntPtr foreground, IntPtr overlayWindow, IntPtr hostWindow, bool isPointerDragging) =>
        foreground == overlayWindow || (isPointerDragging && foreground == hostWindow);

    public static bool ShouldRecenter(Point p, Size screen, GameProfile profile) =>
        Math.Abs(p.X - profile.AimX * screen.Width) > profile.LookRange * screen.Width ||
        Math.Abs(p.Y - profile.AimY * screen.Height) > profile.LookRange * screen.Height ||
        p.X < 1 || p.X >= screen.Width - 1 ||
        p.Y < 1 || p.Y >= screen.Height - 1;

    public IReadOnlyList<TouchCommand> BeginPlayMode(GameProfile profile, Func<Keys, bool> isKeyDown)
    {
        var releaseCommands = ReleaseAll();
        _oldF8 = isKeyDown(Keys.F8);
        _oldF1 = isKeyDown(Keys.F1);
        _altReleased = false;
        _needRecenter = true;
        _aimAccumX = 0f;
        _aimAccumY = 0f;

        CaptureInitiallyHeldKeys(profile, isKeyDown);
        return releaseCommands;
    }

    public void SyncEdgeStates(Func<Keys, bool> isKeyDown)
    {
        _oldF8 = isKeyDown(Keys.F8);
        _oldF1 = isKeyDown(Keys.F1);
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
        _heldBindings.Clear();
        _blockedKeys.Clear();
        _needRecenter = true;
        _altReleased = false;
        _aimAccumX = 0f;
        _aimAccumY = 0f;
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
        Func<Keys, bool> isKeyDown)
    {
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

        if (isKeyDown(Keys.Escape))
        {
            if (isPlayMode)
            {
                commands.AddRange(ReleaseAll());
                return new InputStepOutput(commands, LockCursor: false, RecenterCursor: false, WorkbenchMode.Browse, null);
            }

            return new InputStepOutput(commands, LockCursor: false, RecenterCursor: false, null, null);
        }

        if (!isPlayMode || screen.Width <= 0 || screen.Height <= 0)
        {
            return new InputStepOutput(commands, LockCursor: false, RecenterCursor: false, null, null);
        }

        bool f1 = isKeyDown(Keys.F1);
        bool? requestedLockMouse = null;
        if (f1 && !_oldF1)
        {
            lockMouse = !lockMouse;
            requestedLockMouse = lockMouse;
            commands.AddRange(ReleaseAll());
        }
        _oldF1 = f1;

        bool freeCursor = !lockMouse || isKeyDown(Keys.Menu);
        if (freeCursor)
        {
            if (!_altReleased)
            {
                commands.AddRange(ReleaseAll());
                _altReleased = true;
            }

            return new InputStepOutput(commands, LockCursor: false, RecenterCursor: false, null, requestedLockMouse);
        }

        if (_altReleased)
        {
            commands.AddRange(ReleaseAll());
            _altReleased = false;
        }

        // Unblock keys once released after entering play mode.
        foreach (var blocked in _blockedKeys.ToArray())
        {
            if (!isKeyDown(blocked))
            {
                _blockedKeys.Remove(blocked);
            }
        }

        bool IsEffectiveKeyDown(Keys key) => !_blockedKeys.Contains(key) && isKeyDown(key);

        // 1. WASD 8-way wheel.
        int dx = (IsEffectiveKeyDown(Keys.D) ? 1 : 0) - (IsEffectiveKeyDown(Keys.A) ? 1 : 0);
        int dy = (IsEffectiveKeyDown(Keys.S) ? 1 : 0) - (IsEffectiveKeyDown(Keys.W) ? 1 : 0);
        if (dx != 0 || dy != 0)
        {
            float norm = MathF.Sqrt(dx * dx + dy * dy);
            var center = ScalePoint(profile.WheelX, profile.WheelY, screen);
            if (!_activePointers.ContainsKey(WheelPointerId))
            {
                Emit(commands, TrackTouch(WheelPointerId, center, down: true));
            }

            center.Offset(
                (int)MathF.Round(dx / norm * profile.Radius * screen.Height),
                (int)MathF.Round(dy / norm * profile.Radius * screen.Height));
            Emit(commands, TrackTouch(WheelPointerId, center, down: true));
        }
        else
        {
            Emit(commands, TrackTouch(WheelPointerId, Point.Empty, down: false));
        }

        // 2. Discrete touch bindings (up to 8).
        for (int i = 0; i < profile.Bindings.Count; i++)
        {
            var binding = profile.Bindings[i];
            bool down = IsEffectiveKeyDown(binding.Key);
            if (down != _heldBindings.Contains(binding.Key))
            {
                Emit(commands, TrackTouch(BindingPointerBaseId + i, ScalePoint(binding.X, binding.Y, screen), down));
                if (down)
                {
                    _heldBindings.Add(binding.Key);
                }
                else
                {
                    _heldBindings.Remove(binding.Key);
                }
            }
        }

        // 3. FPS mouse look with sub-pixel remainder accumulation.
        bool shouldLockCursor = false;
        bool shouldRecenterCursor = false;
        if (profile.Fps)
        {
            shouldLockCursor = true;
            if (_needRecenter)
            {
                _needRecenter = false;
                shouldRecenterCursor = true;
            }
            else if (mouseDelta.X != 0 || mouseDelta.Y != 0)
            {
                shouldRecenterCursor = true;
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
                    _aimAccumY += mouseDelta.Y * profile.VerticalSensitivity * (profile.InvertY ? -1f : 1f);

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

        return new InputStepOutput(commands, shouldLockCursor, shouldRecenterCursor, null, requestedLockMouse);
    }

    private void CaptureInitiallyHeldKeys(GameProfile profile, Func<Keys, bool> isKeyDown)
    {
        foreach (var key in MovementKeys)
        {
            if (isKeyDown(key))
            {
                _blockedKeys.Add(key);
            }
        }

        foreach (var binding in profile.Bindings)
        {
            if (isKeyDown(binding.Key))
            {
                _blockedKeys.Add(binding.Key);
            }
        }
    }

    private static Point ScalePoint(float normX, float normY, Size screen) =>
        new((int)(normX * screen.Width), (int)(normY * screen.Height));

    private static void Emit(List<TouchCommand> commands, TouchCommand? command)
    {
        if (command.HasValue)
        {
            commands.Add(command.Value);
        }
    }
}
