using System.Text.Json.Serialization;

namespace PhoneNotify.Domain;

internal static class GameKeys
{
    // Synthetic unassigned virtual key slots within 1..254 representing mouse wheel detents
    public const Keys WheelUp = (Keys)251;
    public const Keys WheelDown = (Keys)252;

    public static bool IsMouseButton(Keys key) =>
        key is Keys.LButton or Keys.RButton or Keys.MButton or Keys.XButton1 or Keys.XButton2;

    public static bool IsWheelBinding(Keys key) =>
        key is WheelUp or WheelDown;

    public static Keys NormalizeKey(Keys key) => key switch
    {
        Keys.LMenu or Keys.RMenu => Keys.Menu,
        Keys.Shift => Keys.ShiftKey,
        Keys.Control => Keys.ControlKey,
        _ => key
    };
}

internal sealed class TouchBinding
{
    public string Name { get; set; } = "新触点";
    public Keys Key { get; set; } = Keys.R;
    public float X { get; set; } = 0.85f;
    public float Y { get; set; } = 0.5f;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public TouchBindingKind Kind { get; set; } = TouchBindingKind.Tap;

    // Swipe destination & duration (used when Kind == TouchBindingKind.Swipe)
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float EndX { get; set; } = 0.85f;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float EndY { get; set; } = 0.30f;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int SwipeDurationMs { get; set; } = 110;

    // Turbo tap frequency in clicks per second (used when Kind == TouchBindingKind.TurboTap)
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int TurboCps { get; set; } = 12;

    // Free-look eye sensitivity multiplier (used when Kind == TouchBindingKind.FreeLook)
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float FreeLookSensitivity { get; set; } = 1.0f;

    public TouchBinding Clone() => new()
    {
        Name = Name,
        Key = Key,
        X = X,
        Y = Y,
        Kind = Kind,
        EndX = EndX,
        EndY = EndY,
        SwipeDurationMs = SwipeDurationMs,
        TurboCps = TurboCps,
        FreeLookSensitivity = FreeLookSensitivity
    };
}

internal sealed class GameProfile
{
    public const int MaxBindings = 64;

    private static readonly Keys[] SystemReservedKeys =
    [
        Keys.F8, Keys.F1, Keys.F11, Keys.F12
    ];

    public static readonly Keys[] SuggestedNewBindingKeys =
    [
        Keys.E, Keys.F, Keys.Q, Keys.G, Keys.X, Keys.Z, Keys.V, Keys.B,
        Keys.D1, Keys.D2, Keys.D3, Keys.D4, Keys.D5, Keys.Tab,
        Keys.MButton, Keys.XButton1, Keys.XButton2,
        GameKeys.WheelUp, GameKeys.WheelDown,
        Keys.T, Keys.Y, Keys.U, Keys.H, Keys.J, Keys.K, Keys.L, Keys.N, Keys.M
    ];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DisplayName { get; set; }

    // Legacy boolean retained for 100% backward compatibility with existing mapping-*.json files
    public bool Fps { get; set; } = true;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CameraControlMode? CameraMode { get; set; }

    [JsonIgnore]
    public CameraControlMode EffectiveCameraMode
    {
        get => CameraMode ?? (Fps ? CameraControlMode.FpsLocked : CameraControlMode.Disabled);
        set
        {
            CameraMode = value;
            Fps = value == CameraControlMode.FpsLocked;
        }
    }

    public Keys CameraHoldKey { get; set; } = Keys.RButton;
    public FreeCursorTriggerMode AltCursorMode { get; set; } = FreeCursorTriggerMode.Toggle;
    public Keys FreeCursorKey { get; set; } = Keys.Menu;
    public float FireRecoilVerticalSpeed { get; set; }

    // Movement joystick settings
    public bool WheelEnabled { get; set; } = true;
    public float WheelX { get; set; } = 0.19796954f;
    public float WheelY { get; set; } = 0.7457627f;
    public float Radius { get; set; } = 0.08f;
    public Keys WheelUpKey { get; set; } = Keys.W;
    public Keys WheelDownKey { get; set; } = Keys.S;
    public Keys WheelLeftKey { get; set; } = Keys.A;
    public Keys WheelRightKey { get; set; } = Keys.D;
    public Keys WheelSprintKey { get; set; } = Keys.LShiftKey;
    public float WheelSprintMultiplier { get; set; } = 1.65f;
    public Keys WheelWalkKey { get; set; } = Keys.None;
    public float WheelWalkMultiplier { get; set; } = 0.50f;

    // Camera look settings
    public float AimX { get; set; } = 0.7116048f;
    public float AimY { get; set; } = 0.3637138f;
    public float Sensitivity { get; set; } = 1f;
    public float VerticalSensitivity { get; set; } = 1f;
    public float LookRange { get; set; } = 0.2f;
    public bool InvertY { get; set; }

    public List<TouchBinding> Bindings { get; set; } = CreateDefaultBindings();

    public static List<TouchBinding> CreateDefaultBindings() =>
    [
        new() { Name = "射击", Key = Keys.LButton, X = 0.71573603f, Y = 0.098870054f },
        new() { Name = "瞄准", Key = Keys.RButton, X = 0.25126904f, Y = 0.084745765f },
        new() { Name = "换弹", Key = Keys.R, X = 0.75507617f, Y = 0.7824859f },
        new() { Name = "跳跃", Key = Keys.Space, X = 0.9111675f, Y = 0.7033898f },
        new() { Name = "蹲伏", Key = Keys.C, X = 0.84010154f, Y = 0.9180791f },
        new() { Name = "按键 6", Key = Keys.D1, X = 0.4775948f, Y = 0.9241908f, EndX = 0.62f, EndY = 0.38f },
        new() { Name = "按键 7", Key = Keys.D2, X = 0.5833014f, Y = 0.9190801f, EndX = 0.62f, EndY = 0.38f },
        new() { Name = "按键 8", Key = Keys.Q, X = 0.17004979f, Y = 0.42163545f, EndX = 0.62f, EndY = 0.38f },
        new() { Name = "按键 9", Key = Keys.E, X = 0.22673306f, Y = 0.4173765f, EndX = 0.62f, EndY = 0.38f },
        new() { Name = "按键 10", Key = Keys.ShiftKey, X = 0.8265033f, Y = 0.47359455f, EndX = 0.62f, EndY = 0.38f },
        new() { Name = "按键 11", Key = Keys.X, X = 0.9073152f, Y = 0.8662692f, EndX = 0.62f, EndY = 0.38f },
        new() { Name = "按键 12", Key = Keys.ControlKey, X = 0.86518574f, Y = 0.3850085f, EndX = 0.62f, EndY = 0.38f },
        new() { Name = "按键 13", Key = Keys.T, X = 0.07315205f, Y = 0.7563884f, EndX = 0.62f, EndY = 0.38f },
        new() { Name = "按键 14", Key = Keys.B, X = 0.21371122f, Y = 0.9173765f, EndX = 0.62f, EndY = 0.38f },
        new() { Name = "按键 15", Key = Keys.F, X = 0.59708923f, Y = 0.60391825f, EndX = 0.62f, EndY = 0.38f },
        new() { Name = "按键 16", Key = Keys.D4, X = 0.33971658f, Y = 0.9224872f, EndX = 0.62f, EndY = 0.38f },
        new() { Name = "按键 17", Key = Keys.G, X = 0.65721947f, Y = 0.92163545f, EndX = 0.62f, EndY = 0.38f },
        new() { Name = "按键 18", Key = Keys.D3, X = 0.39601687f, Y = 0.92163545f, EndX = 0.62f, EndY = 0.38f },
        new() { Name = "按键 19", Key = Keys.Z, X = 0.91152817f, Y = 0.046848383f, EndX = 0.62f, EndY = 0.38f }
    ];

    public static GameProfile CreateDefault(bool fps, string? displayName = null) => new()
    {
        DisplayName = displayName,
        Fps = fps,
        CameraMode = fps ? CameraControlMode.FpsLocked : CameraControlMode.Disabled,
        Bindings = CreateDefaultBindings()
    };

    public GameProfile Clone() => new()
    {
        DisplayName = DisplayName,
        Fps = Fps,
        CameraMode = CameraMode,
        CameraHoldKey = CameraHoldKey,
        AltCursorMode = AltCursorMode,
        FreeCursorKey = FreeCursorKey,
        FireRecoilVerticalSpeed = FireRecoilVerticalSpeed,
        WheelEnabled = WheelEnabled,
        WheelX = WheelX,
        WheelY = WheelY,
        Radius = Radius,
        WheelUpKey = WheelUpKey,
        WheelDownKey = WheelDownKey,
        WheelLeftKey = WheelLeftKey,
        WheelRightKey = WheelRightKey,
        WheelSprintKey = WheelSprintKey,
        WheelSprintMultiplier = WheelSprintMultiplier,
        WheelWalkKey = WheelWalkKey,
        WheelWalkMultiplier = WheelWalkMultiplier,
        AimX = AimX,
        AimY = AimY,
        Sensitivity = Sensitivity,
        VerticalSensitivity = VerticalSensitivity,
        LookRange = LookRange,
        InvertY = InvertY,
        Bindings = Bindings.Select(b => b.Clone()).ToList()
    };

    public static bool IsValidBindableKey(Keys key)
    {
        if (key == Keys.None || GameKeys.IsWheelBinding(key))
        {
            return true;
        }

        int code = (int)key;
        return code > 0 &&
               code <= 254 &&
               key != Keys.ProcessKey &&
               key != Keys.Packet &&
               key != Keys.Attn;
    }

    public void Validate()
    {
        static bool IsUnit(float v) => float.IsFinite(v) && v >= 0f && v <= 1f;

        if (!IsUnit(WheelX) || !IsUnit(WheelY) ||
            !IsUnit(AimX) || !IsUnit(AimY) ||
            !float.IsFinite(Radius) || Radius < 0.01f || Radius > 0.25f ||
            !float.IsFinite(Sensitivity) || Sensitivity < 0.05f || Sensitivity > 10f)
        {
            throw new IOException("坐标应在 0～1，轮盘半径 0.01～0.25，灵敏度 0.05～10。");
        }

        if (!float.IsFinite(VerticalSensitivity) || VerticalSensitivity < 0.05f || VerticalSensitivity > 10f ||
            !float.IsFinite(LookRange) || LookRange < 0.05f || LookRange > 0.45f)
        {
            throw new IOException("视角灵敏度或范围无效。");
        }

        if (!float.IsFinite(WheelSprintMultiplier) || WheelSprintMultiplier < 1.0f || WheelSprintMultiplier > 3.0f ||
            !float.IsFinite(WheelWalkMultiplier) || WheelWalkMultiplier < 0.2f || WheelWalkMultiplier > 1.0f ||
            !float.IsFinite(FireRecoilVerticalSpeed) || FireRecoilVerticalSpeed < 0f || FireRecoilVerticalSpeed > 30f)
        {
            throw new IOException("疾跑倍率、静步倍率或压枪参数超出有效范围。");
        }

        if (Bindings == null || Bindings.Count > MaxBindings)
        {
            throw new IOException($"最多支持 {MaxBindings} 个键位绑定。");
        }

        var used = new HashSet<Keys>(SystemReservedKeys.Select(GameKeys.NormalizeKey));
        var normalizedFreeKey = GameKeys.NormalizeKey(FreeCursorKey);
        if (normalizedFreeKey != Keys.None)
        {
            used.Add(normalizedFreeKey);
        }

        if (WheelEnabled)
        {
            var wheelKeys = new[] { WheelUpKey, WheelDownKey, WheelLeftKey, WheelRightKey };
            foreach (var wk in wheelKeys)
            {
                if (!IsValidBindableKey(wk) || GameKeys.IsWheelBinding(wk) || !used.Add(GameKeys.NormalizeKey(wk)))
                {
                    throw new IOException("摇杆方向键无效或与系统热键冲突。");
                }
            }
        }

        if (EffectiveCameraMode == CameraControlMode.HoldKey)
        {
            if (!IsValidBindableKey(CameraHoldKey) || GameKeys.IsWheelBinding(CameraHoldKey) || !used.Add(GameKeys.NormalizeKey(CameraHoldKey)))
            {
                throw new IOException("按住转视角按键无效或与已有按键冲突。");
            }
        }

        foreach (var binding in Bindings)
        {
            if (binding == null ||
                !IsUnit(binding.X) || !IsUnit(binding.Y) ||
                !IsValidBindableKey(binding.Key))
            {
                throw new IOException("触点坐标或按键无效。");
            }

            var normKey = GameKeys.NormalizeKey(binding.Key);
            if (normKey != Keys.None && !used.Add(normKey))
            {
                throw new IOException($"按键「{FormatKeyLabel(binding.Key)}」已被其他功能占用。");
            }

            if (binding.Kind == TouchBindingKind.Swipe)
            {
                if (binding.SwipeDurationMs <= 0)
                {
                    binding.SwipeDurationMs = 110;
                }

                if (!IsUnit(binding.EndX) || !IsUnit(binding.EndY) ||
                    binding.SwipeDurationMs < 25 || binding.SwipeDurationMs > 1000)
                {
                    throw new IOException("划屏手势终点坐标应在 0～1，耗时 25～1000ms。");
                }
            }
            else if (binding.Kind == TouchBindingKind.TurboTap)
            {
                if (binding.TurboCps <= 0)
                {
                    binding.TurboCps = 12;
                }

                if (binding.TurboCps < 2 || binding.TurboCps > 40)
                {
                    throw new IOException("连点频率应在 2～40 次/秒。");
                }
            }
            else if (binding.Kind == TouchBindingKind.FreeLook)
            {
                if (binding.FreeLookSensitivity <= 0f)
                {
                    binding.FreeLookSensitivity = 1.0f;
                }

                if (!float.IsFinite(binding.FreeLookSensitivity) || binding.FreeLookSensitivity < 0.1f || binding.FreeLookSensitivity > 10f)
                {
                    throw new IOException("小眼睛灵敏度倍率应在 0.1～10。");
                }

                if (GameKeys.IsWheelBinding(binding.Key))
                {
                    throw new IOException("小眼睛观察需要按住型按键，不能绑定滚轮上下。");
                }
            }
        }
    }

    public bool UsesKey(Keys key)
    {
        var target = GameKeys.NormalizeKey(key);
        if (target == Keys.None)
        {
            return false;
        }

        if (GameKeys.NormalizeKey(FreeCursorKey) == target)
        {
            return true;
        }

        if (WheelEnabled &&
            (GameKeys.NormalizeKey(WheelUpKey) == target ||
             GameKeys.NormalizeKey(WheelDownKey) == target ||
             GameKeys.NormalizeKey(WheelLeftKey) == target ||
             GameKeys.NormalizeKey(WheelRightKey) == target ||
             GameKeys.NormalizeKey(WheelSprintKey) == target ||
             GameKeys.NormalizeKey(WheelWalkKey) == target))
        {
            return true;
        }

        if (EffectiveCameraMode == CameraControlMode.HoldKey &&
            GameKeys.NormalizeKey(CameraHoldKey) == target)
        {
            return true;
        }

        if (Bindings != null)
        {
            foreach (var b in Bindings)
            {
                if (b != null && GameKeys.NormalizeKey(b.Key) == target)
                {
                    return true;
                }
            }
        }

        return false;
    }

    public Keys PickAvailableKey()
    {
        var occupied = new HashSet<Keys>(SystemReservedKeys.Select(GameKeys.NormalizeKey))
        {
            GameKeys.NormalizeKey(FreeCursorKey)
        };
        if (WheelEnabled)
        {
            occupied.Add(GameKeys.NormalizeKey(WheelUpKey));
            occupied.Add(GameKeys.NormalizeKey(WheelDownKey));
            occupied.Add(GameKeys.NormalizeKey(WheelLeftKey));
            occupied.Add(GameKeys.NormalizeKey(WheelRightKey));
        }

        if (EffectiveCameraMode == CameraControlMode.HoldKey)
        {
            occupied.Add(GameKeys.NormalizeKey(CameraHoldKey));
        }

        foreach (var b in Bindings)
        {
            occupied.Add(GameKeys.NormalizeKey(b.Key));
        }

        return SuggestedNewBindingKeys.FirstOrDefault(k => !occupied.Contains(GameKeys.NormalizeKey(k)));
    }

    public static string FormatKeyLabel(Keys key) => key switch
    {
        Keys.LButton => "左键",
        Keys.RButton => "右键",
        Keys.MButton => "中键",
        Keys.XButton1 => "侧键1",
        Keys.XButton2 => "侧键2",
        GameKeys.WheelUp => "滚轮↑",
        GameKeys.WheelDown => "滚轮↓",
        Keys.Escape => "Esc",
        Keys.Space => "空格",
        Keys.Tab => "Tab",
        Keys.Capital => "CapsLock",
        Keys.Return => "Enter",
        Keys.Back => "退格",
        Keys.Menu or Keys.LMenu or Keys.RMenu => "Alt",
        Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey => "Shift",
        Keys.ControlKey or Keys.LControlKey or Keys.RControlKey => "Ctrl",
        Keys.Up => "↑",
        Keys.Down => "↓",
        Keys.Left => "←",
        Keys.Right => "→",
        Keys.Insert => "Ins",
        Keys.Delete => "Del",
        Keys.Home => "Home",
        Keys.End => "End",
        Keys.PageUp => "PgUp",
        Keys.Next => "PgDn",
        Keys.Oemtilde => "~",
        Keys.OemMinus => "-",
        Keys.Oemplus => "=",
        Keys.OemOpenBrackets => "[",
        Keys.OemCloseBrackets => "]",
        Keys.OemPipe => "\\",
        Keys.OemSemicolon => ";",
        Keys.OemQuotes => "'",
        Keys.Oemcomma => ",",
        Keys.OemPeriod => ".",
        Keys.OemQuestion => "/",
        Keys.D0 => "0",
        Keys.D1 => "1",
        Keys.D2 => "2",
        Keys.D3 => "3",
        Keys.D4 => "4",
        Keys.D5 => "5",
        Keys.D6 => "6",
        Keys.D7 => "7",
        Keys.D8 => "8",
        Keys.D9 => "9",
        Keys.NumPad0 => "小0",
        Keys.NumPad1 => "小1",
        Keys.NumPad2 => "小2",
        Keys.NumPad3 => "小3",
        Keys.NumPad4 => "小4",
        Keys.NumPad5 => "小5",
        Keys.NumPad6 => "小6",
        Keys.NumPad7 => "小7",
        Keys.NumPad8 => "小8",
        Keys.NumPad9 => "小9",
        Keys.Multiply => "小*",
        Keys.Add => "小+",
        Keys.Subtract => "小-",
        Keys.Decimal => "小.",
        Keys.Divide => "小/",
        Keys.None => "未绑定",
        _ => key.ToString()
    };

    public static string FormatKindBadge(TouchBindingKind kind) => kind switch
    {
        TouchBindingKind.TurboTap => "连点",
        TouchBindingKind.Swipe => "划屏",
        TouchBindingKind.FreeLook => "小眼睛",
        TouchBindingKind.FollowAimTap => "压枪开火",
        _ => "点击"
    };
}

internal sealed record GameProfileDescriptor(string Id, string DisplayName, string FilePath, bool DefaultFps)
{
    public override string ToString() => DisplayName;
}
