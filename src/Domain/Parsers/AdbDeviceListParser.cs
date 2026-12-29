using System.Text.RegularExpressions;

namespace PhoneNotify.Domain.Parsers;

internal enum AdbDeviceState
{
    Authorized,
    Unauthorized,
    Offline,
    Connecting,
    NoPermissions,
    Unknown
}

internal enum AdbTransportKind
{
    Usb,
    Wireless,
    Emulator
}

internal sealed record AdbDeviceEntry(
    string Serial,
    AdbDeviceState State,
    AdbTransportKind Transport,
    string ModelHint,
    string? FriendlyName = null)
{
    public bool IsReady => State == AdbDeviceState.Authorized;

    public string EffectiveName
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(FriendlyName))
            {
                return FriendlyName.Trim();
            }

            if (!string.IsNullOrWhiteSpace(ModelHint))
            {
                return ModelHint.Trim();
            }

            return ShortSerialLabel(Serial);
        }
    }

    public int SelectionPriority => (State, Transport) switch
    {
        (AdbDeviceState.Authorized, AdbTransportKind.Usb) => 100,
        (AdbDeviceState.Authorized, AdbTransportKind.Wireless) => 80,
        (AdbDeviceState.Authorized, AdbTransportKind.Emulator) => 40,
        (AdbDeviceState.Unauthorized, AdbTransportKind.Usb) => 30,
        (AdbDeviceState.Connecting, AdbTransportKind.Usb) => 25,
        (AdbDeviceState.Offline, AdbTransportKind.Usb) => 20,
        _ => 10
    };

    public string FormatSelectorText(bool includeShortSerial = false)
    {
        string name = EffectiveName;
        if (includeShortSerial && !string.IsNullOrWhiteSpace(FriendlyName) ||
            (includeShortSerial && !string.IsNullOrWhiteSpace(ModelHint)))
        {
            string tail = ShortSerialTail(Serial);
            if (tail.Length > 0 && !name.Contains(tail, StringComparison.OrdinalIgnoreCase))
            {
                name = $"{name} [{tail}]";
            }
        }

        string transportTag = Transport switch
        {
            AdbTransportKind.Usb => "USB",
            AdbTransportKind.Wireless => "无线",
            _ => "模拟器"
        };

        return State switch
        {
            AdbDeviceState.Authorized => $"{name} ({transportTag})",
            AdbDeviceState.Unauthorized => $"⚠ {name} (待点允许调试)",
            AdbDeviceState.Offline => $"🔌 {name} (离线·点扫描重连)",
            AdbDeviceState.Connecting => $"⏳ {name} (正在握手…)",
            AdbDeviceState.NoPermissions => $"⚠ {name} (驱动/权限受限)",
            _ => $"{name} ({transportTag})"
        };
    }

    public override string ToString() => FormatSelectorText(includeShortSerial: false);

    private static string ShortSerialTail(string serial)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return "";
        }

        string core = serial;
        int dotIdx = core.IndexOf("._adb", StringComparison.OrdinalIgnoreCase);
        if (dotIdx > 0)
        {
            core = core[..dotIdx];
        }

        return core.Length <= 4 ? core : ".." + core[^4..];
    }

    private static string ShortSerialLabel(string serial)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return "未知设备";
        }

        if (serial.Contains("._adb", StringComparison.OrdinalIgnoreCase))
        {
            return "无线调试手机 " + ShortSerialTail(serial);
        }

        return serial.Length <= 10 ? serial : $"手机 ({ShortSerialTail(serial)})";
    }
}

internal sealed class AdbDevicesSnapshot
{
    public IReadOnlyList<AdbDeviceEntry> Entries { get; }
    public IReadOnlyList<string> AuthorizedUsbSerials { get; }
    public IReadOnlyList<string> AuthorizedPhoneSerials { get; }
    public bool HasUnauthorized { get; }
    public bool HasOffline { get; }

    public AdbDevicesSnapshot(IReadOnlyList<AdbDeviceEntry> entries)
    {
        // Stable sort by SelectionPriority preserves natural USB enumeration / attachment order from 'adb devices -l'
        Entries = entries
            .OrderByDescending(e => e.SelectionPriority)
            .ToArray();

        AuthorizedUsbSerials = Entries
            .Where(e => e.State == AdbDeviceState.Authorized && e.Transport == AdbTransportKind.Usb)
            .Select(e => e.Serial)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        // When USB serials exist, monitor only USB serials (avoiding duplicate polling of a phone's secondary mDNS entry);
        // when connected via a Universal ADB Proxy / Wireless TCP serial with 0 direct USB entries, monitor ready Wireless/proxied phones!
        AuthorizedPhoneSerials = AuthorizedUsbSerials.Count > 0
            ? AuthorizedUsbSerials
            : Entries
                .Where(e => e.State == AdbDeviceState.Authorized && e.Transport == AdbTransportKind.Wireless)
                .Select(e => e.Serial)
                .Distinct(StringComparer.Ordinal)
                .ToArray();

        HasUnauthorized = Entries.Any(e => e.State == AdbDeviceState.Unauthorized);
        HasOffline = Entries.Any(e => e.State == AdbDeviceState.Offline);
    }

    public AdbDeviceEntry? PickBestTarget(string? preferredSerial, bool allowEmulatorWithoutExplicitSelection = false)
    {
        if (!string.IsNullOrWhiteSpace(preferredSerial))
        {
            var exact = Entries.FirstOrDefault(e =>
                e.IsReady && string.Equals(e.Serial, preferredSerial, StringComparison.Ordinal));
            if (exact != null)
            {
                return exact;
            }
        }

        var usbReady = Entries.FirstOrDefault(e => e.IsReady && e.Transport == AdbTransportKind.Usb);
        if (usbReady != null)
        {
            return usbReady;
        }

        var wirelessReady = Entries.FirstOrDefault(e => e.IsReady && e.Transport == AdbTransportKind.Wireless);
        if (wirelessReady != null)
        {
            return wirelessReady;
        }

        if (allowEmulatorWithoutExplicitSelection)
        {
            return Entries.FirstOrDefault(e => e.IsReady);
        }

        return null;
    }

    public string DescribeWhyNoReadyDevice(string? preferredSerial = null)
    {
        if (!string.IsNullOrWhiteSpace(preferredSerial))
        {
            var chosen = Entries.FirstOrDefault(e => string.Equals(e.Serial, preferredSerial, StringComparison.Ordinal));
            if (chosen is { State: AdbDeviceState.Unauthorized })
            {
                return $"手机「{chosen.EffectiveName}」尚未授权：请解锁手机屏幕，勾选并点击「允许 USB 调试」（授权后将自动连接）。";
            }

            if (chosen is { State: AdbDeviceState.Offline })
            {
                return $"手机「{chosen.EffectiveName}」处于离线 (Offline)：请重插数据线、将 USB 用途设为「传输文件」，或在开发者选项开启「仅充电模式下允许 ADB 调试」。";
            }
        }

        var unauth = Entries.FirstOrDefault(e => e.State == AdbDeviceState.Unauthorized);
        if (unauth != null)
        {
            return $"已识别到手机「{unauth.EffectiveName}」待授权：请解锁手机屏幕，在弹窗中点击「允许 USB 调试」（授权后自动连接画面）。";
        }

        var connecting = Entries.FirstOrDefault(e => e.State == AdbDeviceState.Connecting);
        if (connecting != null)
        {
            return $"正在与手机「{connecting.EffectiveName}」建立 USB 调试握手，请稍候…";
        }

        var offline = Entries.FirstOrDefault(e => e.State == AdbDeviceState.Offline);
        if (offline != null)
        {
            return $"手机「{offline.EffectiveName}」处于离线 (Offline)：请重插数据线，在通知栏将 USB 设为「传输文件」，并开启「仅充电模式下允许 ADB 调试」。";
        }

        var onlyEmulator = Entries.FirstOrDefault(e => e.IsReady && e.Transport == AdbTransportKind.Emulator);
        if (onlyEmulator != null)
        {
            return "未检测到真机（仅发现本地模拟器，可在设备下拉框手动选择）；请插入手机并开启 USB 调试。";
        }

        return "未扫描到手机：请使用数据线连接（勿用纯充电线），并在「开发者选项」开启「USB 调试」（小米/澎湃OS 建议同时开启「仅充电模式下允许 ADB 调试」与「USB 调试（安全设置）」）。";
    }
}

internal static partial class AdbDeviceListParser
{
    [GeneratedRegex(@"^\s*(\S+)\s+(device|unauthorized|offline|authorizing|connecting|recovery|sideload|bootloader|no permissions)(?:\s+(.*))?$", RegexOptions.IgnoreCase)]
    private static partial Regex EntryRegex();

    [GeneratedRegex(@"(?:^|\s)model:([^\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ModelTokenRegex();

    [GeneratedRegex(@"(?:^|\s)device:([^\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceTokenRegex();

    public static AdbDevicesSnapshot Parse(string? rawOutput, IReadOnlyDictionary<string, string>? friendlyNameCache = null)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
        {
            return new AdbDevicesSnapshot([]);
        }

        var list = new List<AdbDeviceEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (string rawLine in rawOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 ||
                line.StartsWith("* ", StringComparison.Ordinal) ||
                line.StartsWith("adb server", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var match = EntryRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            string serial = match.Groups[1].Value.Trim();
            if (!seen.Add(serial))
            {
                continue;
            }

            string rawState = match.Groups[2].Value.Trim().ToLowerInvariant();
            string meta = match.Groups[3].Success ? match.Groups[3].Value : "";

            var state = rawState switch
            {
                "device" => AdbDeviceState.Authorized,
                "unauthorized" => AdbDeviceState.Unauthorized,
                "offline" => AdbDeviceState.Offline,
                "authorizing" or "connecting" or "recovery" or "sideload" or "bootloader" => AdbDeviceState.Connecting,
                "no permissions" => AdbDeviceState.NoPermissions,
                _ => AdbDeviceState.Unknown
            };

            var transport = ClassifyTransport(serial, meta);
            string modelHint = ExtractModelHint(meta);
            string? friendly = null;
            friendlyNameCache?.TryGetValue(serial, out friendly);

            list.Add(new AdbDeviceEntry(serial, state, transport, modelHint, friendly));
        }

        return new AdbDevicesSnapshot(list);
    }

    public static AdbTransportKind ClassifyTransport(string serial, string metadata = "")
    {
        if (serial.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase))
        {
            return AdbTransportKind.Emulator;
        }

        if (!string.IsNullOrWhiteSpace(metadata) &&
            (metadata.Contains("mumu", StringComparison.OrdinalIgnoreCase) ||
             metadata.Contains("sdk_gphone", StringComparison.OrdinalIgnoreCase) ||
             metadata.Contains("vbox", StringComparison.OrdinalIgnoreCase) ||
             metadata.Contains("nox", StringComparison.OrdinalIgnoreCase) ||
             metadata.Contains("ldplayer", StringComparison.OrdinalIgnoreCase) ||
             metadata.Contains("bluestacks", StringComparison.OrdinalIgnoreCase) ||
             metadata.Contains("genymotion", StringComparison.OrdinalIgnoreCase)))
        {
            return AdbTransportKind.Emulator;
        }

        if (serial.StartsWith("127.0.0.1:", StringComparison.OrdinalIgnoreCase) ||
            serial.StartsWith("localhost:", StringComparison.OrdinalIgnoreCase))
        {
            int colon = serial.LastIndexOf(':');
            if (colon > 0 && int.TryParse(serial[(colon + 1)..], out int port) && IsKnownPcEmulatorPort(port))
            {
                return AdbTransportKind.Emulator;
            }

            // Other localhost:<port> / 127.0.0.1:<port> (e.g. 127.0.0.1:5555 or Universal ADB tunnel ports) are real/proxied phones!
            return AdbTransportKind.Wireless;
        }

        // Android 11+ Wireless Debugging mDNS TLS entries look like: adb-<serial>-<rand>._adb-tls-connect._tcp
        if (serial.Contains(':') ||
            serial.Contains("._adb", StringComparison.OrdinalIgnoreCase) ||
            serial.Contains("._tcp", StringComparison.OrdinalIgnoreCase))
        {
            return AdbTransportKind.Wireless;
        }

        return AdbTransportKind.Usb;
    }

    private static bool IsKnownPcEmulatorPort(int port) =>
        port == 7555 ||                        // MuMu legacy
        port is >= 16384 and <= 16480 ||       // MuMu 12
        port is >= 21503 and <= 21550 ||       // MEmu
        port == 58526 ||                       // WSA
        port is >= 62001 and <= 62050;         // Nox

    private static string ExtractModelHint(string metadata)
    {
        if (string.IsNullOrWhiteSpace(metadata))
        {
            return "";
        }

        var modelMatch = ModelTokenRegex().Match(metadata);
        if (modelMatch.Success)
        {
            return modelMatch.Groups[1].Value.Replace('_', ' ').Trim();
        }

        var devMatch = DeviceTokenRegex().Match(metadata);
        if (devMatch.Success)
        {
            return devMatch.Groups[1].Value.Replace('_', ' ').Trim();
        }

        return "";
    }
}
