using System.Collections.Concurrent;
using System.Diagnostics;
using PhoneNotify.Domain;
using PhoneNotify.Domain.Parsers;
using PhoneNotify.Infrastructure.Adb;
using PhoneNotify.Infrastructure.Scrcpy;

namespace PhoneNotify.Tests.Fakes;

internal sealed class FakeScenarioState
{
    private readonly object _lock = new();
    private int _notificationPollCount;

    public List<string> ConnectedSerials { get; set; } = ["review-synthetic"];
    public string? RawDevicesOutputOverride { get; set; }
    public string MarketName { get; set; } = "Xiaomi 17 Pro Max";
    public bool HasUnauthorized { get; set; }
    public int SdkVersion { get; set; } = 36;
    public bool PanelOn { get; set; } = true;
    public bool UnknownPanel { get; set; }
    public string Wakefulness { get; set; } = "Awake";
    public bool LegacyLogicalDisplayOn { get; set; } = true;

    public bool OffNoop { get; set; }
    public bool RestoreNoop { get; set; }
    public bool RestoreFails { get; set; }
    public int SlowOffDelayMs { get; set; }

    public bool SmsDenied { get; set; }
    public bool NotificationDenied { get; set; }
    public bool NotificationBadFormat { get; set; }
    public long PhoneClockOffsetMs { get; set; }
    public string ScreencapPrefixText { get; set; } = "";
    public bool ScreencapEmpty { get; set; }
    public string WmSizeOutput { get; set; } = "Physical size: 1080x2400\n";

    public ConcurrentQueue<string> RecordedCalls { get; } = new();

    public void Record(string entry) => RecordedCalls.Enqueue(entry);
    public string[] SnapshotCalls() => RecordedCalls.ToArray();

    public int NextNotificationPoll()
    {
        lock (_lock) return ++_notificationPollCount;
    }

    public void SetPanel(bool on)
    {
        lock (_lock) PanelOn = on;
    }

    public bool IsPanelOn()
    {
        lock (_lock) return PanelOn;
    }
}

internal sealed class FakeAdbClient : IAdbClient
{
    public FakeScenarioState State { get; }
    public string ExecutablePath => "fake-adb.exe";
    public string ServerHost { get; set; } = "127.0.0.1";
    public int ServerPort { get; set; } = 5037;
    public bool UseLibUsb { get; set; }
    public bool PreferSharedAdb { get; set; } = true;
    public ActiveAdbEndpoint? CurrentEndpoint { get; set; }

    public FakeAdbClient(FakeScenarioState? state = null)
    {
        State = state ?? new FakeScenarioState();
    }

    public Task<ActiveAdbEndpoint> RefreshEndpointAsync(CancellationToken ct = default)
    {
        var ep = CurrentEndpoint ?? new ActiveAdbEndpoint(ServerPort, ExecutablePath, 1234, ExecutablePath, true, false, 41);
        CurrentEndpoint = ep;
        return Task.FromResult(ep);
    }

    public Task<AdbDevicesSnapshot> ScanDevicesAsync(bool recoverOffline = false, CancellationToken ct = default)
    {
        State.Record("devices -l");
        if (State.RawDevicesOutputOverride != null)
        {
            return Task.FromResult(AdbDeviceListParser.Parse(State.RawDevicesOutputOverride));
        }

        var entries = State.ConnectedSerials
            .Select(s => new AdbDeviceEntry(s, AdbDeviceState.Authorized, AdbDeviceListParser.ClassifyTransport(s), ""))
            .ToList();
        if (State.HasUnauthorized && entries.Count == 0)
        {
            entries.Add(new AdbDeviceEntry("unauth-usb", AdbDeviceState.Unauthorized, AdbTransportKind.Usb, ""));
        }

        return Task.FromResult(new AdbDevicesSnapshot(entries));
    }

    public async Task<string> ResolveTargetDeviceAsync(string? preferredSerial = null, CancellationToken ct = default)
    {
        var snap = await ScanDevicesAsync(recoverOffline: true, ct);
        var target = snap.PickBestTarget(preferredSerial);
        if (target != null)
        {
            return target.Serial;
        }

        throw new IOException(snap.DescribeWhyNoReadyDevice(preferredSerial));
    }

    public async Task<AdbDevicesResult> ListUsbDevicesAsync(CancellationToken ct = default)
    {
        var snap = await ScanDevicesAsync(recoverOffline: false, ct);
        return new AdbDevicesResult(snap.AuthorizedPhoneSerials, snap.HasUnauthorized || State.HasUnauthorized);
    }

    public Task<string> GetSingleUsbDeviceAsync(CancellationToken ct = default) =>
        ResolveTargetDeviceAsync(preferredSerial: null, ct);

    public Task<string> RunAsync(IReadOnlyList<string> args, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        string command = string.Join(" ", args);
        State.Record(command);
        return Task.FromResult("");
    }

    public Task<AdbRawResult> RunRawAsync(IReadOnlyList<string> args, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        string command = string.Join(" ", args);
        State.Record(command);
        return Task.FromResult(new AdbRawResult(0, "", ""));
    }

    public Task<string> RunForDeviceAsync(string serial, IReadOnlyList<string> args, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        if (args.Count >= 2 && args[0] == "shell")
        {
            return ShellAsync(serial, args[1], ct, timeout);
        }

        State.Record($"-s {serial} {string.Join(" ", args)}");
        return Task.FromResult("");
    }

    public async Task<AdbRawResult> RunRawForDeviceAsync(string serial, IReadOnlyList<string> args, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        try
        {
            string output = await RunForDeviceAsync(serial, args, ct, timeout);
            return new AdbRawResult(0, output, "");
        }
        catch (IOException ex)
        {
            return new AdbRawResult(1, "", ex.Message);
        }
    }

    public Task<string> ShellAsync(string serial, string command, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        State.Record($"-s {serial} shell {command}");

        if (command.Contains("getprop ro.build.version.sdk"))
        {
            return Task.FromResult(State.SdkVersion + "\n");
        }

        if (command.Contains("ro.product.marketname") || command.Contains("ro.product.model"))
        {
            return Task.FromResult(State.MarketName + "\n");
        }

        if (command.Contains("dumpsys SurfaceFlinger"))
        {
            if (State.UnknownPanel)
            {
                return Task.FromResult("unsupported\n");
            }

            string mode = State.IsPanelOn() ? "On" : "Off";
            return Task.FromResult($"Display 123\n    connectionType=Internal\n    powerMode={mode}\n\nVirtual Display 456\n    powerMode=On\n");
        }

        if (command.Contains("dumpsys display"))
        {
            return Task.FromResult("type INTERNAL, state " + (State.LegacyLogicalDisplayOn ? "ON" : "OFF") + "\n");
        }

        if (command.Contains("dumpsys power"))
        {
            return Task.FromResult($"mWakefulness={State.Wakefulness}\n");
        }

        if (command.Contains("cmd display power-off"))
        {
            throw new InvalidOperationException("Logical display power-off must not be used");
        }

        if (command.Contains("cmd display power-reset"))
        {
            if (State.RestoreFails)
            {
                throw new IOException("legacy power-reset failed");
            }

            if (!State.RestoreNoop)
            {
                State.SetPanel(true);
            }

            return Task.FromResult("");
        }

        if (command.Contains("date +%s"))
        {
            long phoneSeconds = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + State.PhoneClockOffsetMs) / 1000L;
            return Task.FromResult(phoneSeconds + "\n");
        }

        if (command.Contains("content query"))
        {
            if (State.SmsDenied)
            {
                throw new IOException("SMS permission denied");
            }

            if (command.Contains("/inbox"))
            {
                long phoneMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + State.PhoneClockOffsetMs;
                return Task.FromResult($"Row: 0 _id=42, address=synthetic, date={phoneMs}, body=P1 synthetic SMS\n");
            }

            return Task.FromResult("No result found.\n");
        }

        if (command.Contains("dumpsys notification"))
        {
            if (State.NotificationDenied)
            {
                throw new IOException("Notification permission denied");
            }

            if (State.NotificationBadFormat)
            {
                return Task.FromResult("unsupported output\n");
            }

            int poll = State.NextNotificationPoll();
            string body = poll > 1
                ? "  Notification List:\n    NotificationRecord(x: pkg=test id=1)\n      key=p1\n        android.title=String (synthetic)\n        android.text=String (P1 synthetic notification)\n  Snoozed notifications:\n"
                : "  Notification List:\n  Snoozed notifications:\n";
            return Task.FromResult(body);
        }

        if (command == "wm size")
        {
            return Task.FromResult(State.WmSizeOutput);
        }

        return Task.FromResult("");
    }

    public Task ExecOutToStreamAsync(string serial, IReadOnlyList<string> commandArgs, Stream destination, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        State.Record($"-s {serial} exec-out {string.Join(" ", commandArgs)}");
        if (State.ScreencapEmpty)
        {
            return Task.CompletedTask;
        }

        if (State.ScreencapPrefixText.Length > 0)
        {
            byte[] prefix = System.Text.Encoding.UTF8.GetBytes(State.ScreencapPrefixText);
            destination.Write(prefix, 0, prefix.Length);
        }

        using var bmp = new Bitmap(1080, 2400);
        bmp.Save(destination, System.Drawing.Imaging.ImageFormat.Png);
        return Task.CompletedTask;
    }

    public Process StartProcess(params string[] args) =>
        throw new NotSupportedException("FakeAdbClient should not spawn real OS processes.");
}

internal sealed class FakeControlChannel : IControlChannel
{
    private readonly FakeScenarioState _state;
    private bool _connected = true;

    public string Serial { get; }
    public bool StayAwake { get; }
    public bool ThrowOnTouch { get; set; }
    public bool Disposed { get; private set; }
    public List<(long Id, TouchAction Action, Point Point)> SentTouches { get; } = [];
    public List<(int Keycode, TouchAction Action, int MetaState)> SentKeycodes { get; } = [];
    public List<string> SentTexts { get; } = [];
    public List<(Point Point, float HScroll, float VScroll)> SentScrolls { get; } = [];
    public List<(string Text, bool Paste)> SentClipboards { get; } = [];
    public List<string> SentControlActions { get; } = [];

    public bool Connected => _connected && !Disposed;
    public event Action<string>? Disconnected;
    public event Action<string>? ClipboardReceived;

    public FakeControlChannel(string serial, bool stayAwake, FakeScenarioState state)
    {
        Serial = serial;
        StayAwake = stayAwake;
        _state = state;
    }

    public void SimulateDisconnect()
    {
        _connected = false;
        Disconnected?.Invoke("simulated disconnect");
    }

    public void SimulatePhoneClipboard(string text) => ClipboardReceived?.Invoke(text);

    public void SendTouch(long pointerId, TouchAction action, Point point, Size screenSize)
    {
        if (!Connected || ThrowOnTouch)
        {
            throw new IOException("触控连接已断开");
        }

        SentTouches.Add((pointerId, action, point));
    }

    public void SendKeycode(int keycode, TouchAction action, int metaState = 0, int repeat = 0)
    {
        EnsureConnected();
        SentKeycodes.Add((keycode, action, metaState));
    }

    public void SendKeyTap(int keycode, int metaState = 0)
    {
        SendKeycode(keycode, TouchAction.Down, metaState);
        SendKeycode(keycode, TouchAction.Up, metaState);
    }

    public void SendText(string text)
    {
        EnsureConnected();
        SentTexts.Add(text);
    }

    public void SendScroll(Point point, Size screenSize, float hScroll, float vScroll)
    {
        EnsureConnected();
        SentScrolls.Add((point, hScroll, vScroll));
    }

    public void SendBackOrScreenOn()
    {
        EnsureConnected();
        SentControlActions.Add("back-or-screen-on");
    }

    public void ExpandNotifications()
    {
        EnsureConnected();
        SentControlActions.Add("expand-notifications");
    }

    public void ExpandQuickSettings()
    {
        EnsureConnected();
        SentControlActions.Add("expand-settings");
    }

    public void CollapsePanels()
    {
        EnsureConnected();
        SentControlActions.Add("collapse-panels");
    }

    public void RequestClipboard(ScrcpyCopyKey copyKey = ScrcpyCopyKey.None)
    {
        EnsureConnected();
        SentControlActions.Add("get-clipboard:" + copyKey);
    }

    public void SetClipboard(string text, bool paste)
    {
        EnsureConnected();
        SentClipboards.Add((text, paste));
    }

    public void RotateDevice()
    {
        EnsureConnected();
        SentControlActions.Add("rotate-device");
    }

    public void ResetVideo()
    {
        EnsureConnected();
        SentControlActions.Add("reset-video");
    }

    private void EnsureConnected()
    {
        if (!Connected || ThrowOnTouch)
        {
            throw new IOException("触控连接已断开");
        }
    }

    public async Task SetDisplayPowerAsync(bool on, CancellationToken ct = default)
    {
        if (!Connected)
        {
            throw new IOException("触控连接已断开");
        }

        _state.Record(on ? "panel-on" : "panel-off");

        if (on && _state.RestoreFails)
        {
            SimulateDisconnect();
            throw new IOException("模拟物理亮屏失败");
        }

        if (!on && _state.SlowOffDelayMs > 0)
        {
            await Task.Delay(_state.SlowOffDelayMs, ct);
        }

        if (!(on && _state.RestoreNoop) && !(!on && _state.OffNoop))
        {
            _state.SetPanel(on);
        }
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        _connected = false;
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        Disposed = true;
        _connected = false;
    }
}

internal sealed class FakeControlChannelFactory : IControlChannelFactory
{
    private readonly FakeScenarioState _state;

    public int OpenCount { get; private set; }
    public List<FakeControlChannel> CreatedChannels { get; } = [];

    public FakeControlChannelFactory(FakeScenarioState state)
    {
        _state = state;
    }

    public Task<IControlChannel> OpenAsync(string serial, bool stayAwake, CancellationToken ct = default)
    {
        OpenCount++;
        var channel = new FakeControlChannel(serial, stayAwake, _state);
        CreatedChannels.Add(channel);
        return Task.FromResult<IControlChannel>(channel);
    }
}

internal sealed class FakeVideoProcess : IVideoProcess
{
    public IntPtr WindowHandle => IntPtr.Zero;
    public bool HasExited { get; private set; }
    public event Action<int>? OrientationDetected { add { } remove { } }
    public event Action? Exited { add { } remove { } }

    public int TakePendingOrientation() => -1;
    public void SetTitle(string title) { }
    public string GetRecentLog() => "fake-video";

    public void Dispose()
    {
        HasExited = true;
    }
}

internal sealed class FakeVideoProcessFactory : IVideoProcessFactory
{
    public EmulatorStreamOptions? LastOptions { get; private set; }

    public Task<IVideoProcess> StartAsync(
        string serial,
        Size initialScreen,
        EmulatorStreamOptions? options = null,
        CancellationToken ct = default)
    {
        LastOptions = options;
        return Task.FromResult<IVideoProcess>(new FakeVideoProcess());
    }
}
