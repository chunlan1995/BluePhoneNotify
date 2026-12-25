using System.Security.Cryptography;
using System.Text;

namespace PhoneNotify.Domain;

internal sealed record PhoneMessage(
    string Id,
    string Device,
    string Kind,
    string Title,
    string Body,
    DateTimeOffset Time)
{
    public bool IsSms => Kind.StartsWith("短信", StringComparison.Ordinal);
    public bool IsNotification => Kind.StartsWith("通知", StringComparison.Ordinal);
    public bool IsSentSms => Kind == "短信 / 已发送";

    public string FormatForExport() =>
        $"[{Time:yyyy-MM-dd HH:mm:ss}] {Device} · {Kind}\r\n{Title}\r\n{Body}\r\n\r\n";

    public static string ComputeHash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

internal enum MessageCategory
{
    All = 0,
    Sms = 1,
    Notification = 2
}

internal enum WorkbenchMode
{
    Browse = 0,
    Edit = 1,
    Play = 2
}

internal enum MappingTargetKind
{
    Wheel = 0,
    Aim = 1,
    Touch = 2
}

internal enum TouchBindingKind
{
    Tap = 0,
    TurboTap = 1,
    Swipe = 2,
    FreeLook = 3,
    FollowAimTap = 4
}

internal enum CameraControlMode
{
    Disabled = 0,
    FpsLocked = 1,
    HoldKey = 2
}

internal enum FreeCursorTriggerMode
{
    Toggle = 0,
    Hold = 1
}

internal enum TouchAction : byte
{
    Down = 0,
    Up = 1,
    Move = 2
}

internal enum PanelPowerState
{
    Unknown,
    On,
    Off,
    Doze
}

internal static class PanelPowerStateExtensions
{
    public static string ToDisplayText(this PanelPowerState state) => state switch
    {
        PanelPowerState.On => "亮屏",
        PanelPowerState.Off => "已关闭",
        PanelPowerState.Doze => "低功耗显示",
        _ => "未知"
    };
}

internal sealed record PhoneFile(string Path, bool IsDirectory)
{
    public string Name => System.IO.Path.GetFileName(Path);

    public override string ToString() => (IsDirectory ? "▸  " : "    ") + Name;
}

internal sealed record ConnectedDevice(string Serial, int? SdkVersion)
{
    public bool SupportsPhysicalPanelControl => SdkVersion >= 35;
}

internal sealed record DeviceStatusMetrics(IReadOnlyDictionary<string, string> Values)
{
    public static readonly string[] OrderedKeys =
    [
        "电量",
        "充电状态",
        "电池温度",
        "温控状态",
        "CPU 最高传感器",
        "GPU 最高传感器",
        "内存",
        "共享存储"
    ];

    public bool IsAllMissing => Values.Values.All(v => v == "未提供");
}
