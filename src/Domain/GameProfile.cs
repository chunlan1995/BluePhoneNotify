using System.Text.Json.Serialization;

namespace PhoneNotify.Domain;

internal sealed class TouchBinding
{
    public string Name { get; set; } = "新触点";
    public Keys Key { get; set; } = Keys.R;
    public float X { get; set; } = 0.85f;
    public float Y { get; set; } = 0.5f;

    public TouchBinding Clone() => new()
    {
        Name = Name,
        Key = Key,
        X = X,
        Y = Y
    };
}

internal sealed class GameProfile
{
    public const int MaxBindings = 8;

    private static readonly Keys[] ReservedKeys =
    [
        Keys.W, Keys.A, Keys.S, Keys.D,
        Keys.F8, Keys.F1,
        Keys.Menu, Keys.LMenu, Keys.RMenu,
        Keys.Escape
    ];

    public static readonly Keys[] SuggestedNewBindingKeys =
    [
        Keys.E, Keys.F, Keys.Q, Keys.G, Keys.X, Keys.Z, Keys.V, Keys.B
    ];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DisplayName { get; set; }

    public bool Fps { get; set; } = true;
    public float WheelX { get; set; } = 0.16f;
    public float WheelY { get; set; } = 0.76f;
    public float Radius { get; set; } = 0.08f;
    public float AimX { get; set; } = 0.65f;
    public float AimY { get; set; } = 0.45f;
    public float Sensitivity { get; set; } = 1f;
    public float VerticalSensitivity { get; set; } = 1f;
    public float LookRange { get; set; } = 0.2f;
    public bool InvertY { get; set; }

    public List<TouchBinding> Bindings { get; set; } = CreateDefaultBindings();

    public static List<TouchBinding> CreateDefaultBindings() =>
    [
        new() { Name = "射击", Key = Keys.LButton, X = 0.90f, Y = 0.55f },
        new() { Name = "瞄准", Key = Keys.RButton, X = 0.85f, Y = 0.35f },
        new() { Name = "换弹", Key = Keys.R, X = 0.80f, Y = 0.75f },
        new() { Name = "跳跃", Key = Keys.Space, X = 0.93f, Y = 0.80f },
        new() { Name = "蹲伏", Key = Keys.C, X = 0.85f, Y = 0.85f }
    ];

    public static GameProfile CreateDefault(bool fps, string? displayName = null) => new()
    {
        DisplayName = displayName,
        Fps = fps,
        Bindings = CreateDefaultBindings()
    };

    public GameProfile Clone() => new()
    {
        DisplayName = DisplayName,
        Fps = Fps,
        WheelX = WheelX,
        WheelY = WheelY,
        Radius = Radius,
        AimX = AimX,
        AimY = AimY,
        Sensitivity = Sensitivity,
        VerticalSensitivity = VerticalSensitivity,
        LookRange = LookRange,
        InvertY = InvertY,
        Bindings = Bindings.Select(b => b.Clone()).ToList()
    };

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
            !float.IsFinite(LookRange) || LookRange < 0.05f || LookRange > 0.4f)
        {
            throw new IOException("视角灵敏度或范围无效。");
        }

        if (Bindings == null || Bindings.Count > MaxBindings)
        {
            throw new IOException("最多支持 8 个同时触点（另有轮盘和视角）。");
        }

        var used = new HashSet<Keys>(ReservedKeys);
        foreach (var binding in Bindings)
        {
            if (binding == null ||
                !IsUnit(binding.X) || !IsUnit(binding.Y) ||
                !Enum.IsDefined(binding.Key) ||
                (int)binding.Key <= 0 || (int)binding.Key > 254 ||
                !used.Add(binding.Key))
            {
                throw new IOException("触点坐标无效、按键重复或使用了保留键 W/A/S/D/F1/F8/Alt/Esc。");
            }
        }
    }

    public Keys PickAvailableKey() =>
        SuggestedNewBindingKeys.FirstOrDefault(k => Bindings.All(b => b.Key != k));

    public static string FormatKeyLabel(Keys key) => key switch
    {
        Keys.LButton => "左键",
        Keys.RButton => "右键",
        Keys.Space => "空格",
        Keys.None => "未绑定",
        _ => key.ToString()
    };
}

internal sealed record GameProfileDescriptor(string Id, string DisplayName, string FilePath, bool DefaultFps)
{
    public override string ToString() => DisplayName;
}
