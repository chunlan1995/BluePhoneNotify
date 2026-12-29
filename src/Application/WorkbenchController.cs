using System.Text;
using PhoneNotify.Domain;
using PhoneNotify.Domain.Parsers;
using PhoneNotify.Infrastructure.Adb;
using PhoneNotify.Infrastructure.Runtime;
using PhoneNotify.Infrastructure.Scrcpy;
using PhoneNotify.Infrastructure.Storage;

namespace PhoneNotify.Application;

internal sealed class WorkbenchController : IAsyncDisposable
{
    private readonly IAdbClient _adb;
    private readonly IVideoProcessFactory _videoFactory;
    private readonly ControlChannelHub _channelHub;
    private readonly GameProfileStore _profileStore;
    private readonly EmulatorSettingsStore _settingsStore;
    private readonly DeviceToolsService _deviceTools;
    private readonly AppPaths _paths;
    private readonly bool _previewMode;
    private readonly CancellationTokenSource _shutdownCts = new();

    private IControlChannel? _channel;
    private IVideoProcess? _video;
    private string _connectedSerial = "";
    private bool _busy;
    private bool _swiping;
    private bool _closing;
    private bool _notificationPanelOpen;
    private bool _profileDirty;
    private bool _viewOnlyStream;
    private string _viewOnlyHint = "";
    private string _lastSentClipboard = "";
    private readonly Lock _pasteQueueLock = new();
    private readonly StringBuilder _pendingPasteText = new();
    private readonly Dictionary<string, string> _friendlyNames = new(StringComparer.Ordinal);
    private IReadOnlyList<AdbDeviceEntry> _discoveredDevices = [];
    private string? _preferredSerial;
    private string? _pendingAuthSerial;
    private int _scanningDevices;
    private string _lastIdleDiscoveryDiag = "";
    private string _lastFailedAutoSerial = "";
    private int _autoConnectFailCount;
    private long _lastAutoConnectAttemptMs;
    private bool _userManuallyDisconnected;
    private volatile bool _adbMaintenanceActive;
    private bool _pastePacerActive;
    private int _pasteMinIntervalMs = 65;

    internal int PasteCoalesceIntervalMs
    {
        get => _pasteMinIntervalMs;
        set => _pasteMinIntervalMs = Math.Max(0, value);
    }

    public InputMapperEngine InputEngine { get; } = new();
    public List<GameProfileDescriptor> Profiles { get; private set; } = [];
    public GameProfileDescriptor ActiveDescriptor { get; private set; }
    public GameProfile ActiveProfile { get; private set; }
    public EmulatorSettings Settings { get; private set; }
    public bool IsProfileDirty => _profileDirty;

    public WorkbenchMode Mode { get; private set; } = WorkbenchMode.Browse;
    public Size PhoneScreenSize { get; private set; }
    public float ViewZoom { get; private set; } = 1f;
    public PointF ViewPan { get; private set; } = PointF.Empty;
    public bool IsBusy => _busy;
    public bool IsSwiping => _swiping;
    public bool IsPreviewMode => _previewMode;
    public bool IsStreaming => _video != null && !_video.HasExited;
    public bool IsChannelConnected => _channel is { Connected: true };
    public IntPtr VideoWindowHandle => _video?.WindowHandle ?? IntPtr.Zero;
    public bool IsActiveProfileBuiltIn => GameProfileStore.IsBuiltIn(ActiveDescriptor.Id);
    public string ConnectedSerial => _connectedSerial;
    public string? PreferredSerial => _preferredSerial;
    public IReadOnlyList<AdbDeviceEntry> DiscoveredDevices => _discoveredDevices;
    public DeviceToolsService DeviceTools => _deviceTools;

    public bool IsAdbMaintenanceActive
    {
        get => _adbMaintenanceActive;
        set => _adbMaintenanceActive = value;
    }

    public Func<string, bool, Task>? SharedPhysicalScreenControl { get; set; }
    public Func<string, Task>? SharedPhysicalScreenRefresh { get; set; }
    public Func<string, int?>? GetCachedSdkVersion { get; set; }

    public event Action<string>? StatusChanged;
    public event Action<WorkbenchMode>? ModeChanged;
    public event Action<Bitmap?>? StaticFrameUpdated;
    public event Action? VideoAttached;
    public event Action? SessionStopped;
    public event Action? ViewportChanged;
    public event Action? OrientationChanged;
    public event Action? ProfilesChanged;
    public event Action? SettingsChanged;
    public event Action<string>? PhoneClipboardReceived;
    public event Action? DevicesChanged;
    public event Action<string?>? PreferredSerialChanged;

    public WorkbenchController(
        IAdbClient adb,
        IVideoProcessFactory videoFactory,
        ControlChannelHub channelHub,
        GameProfileStore profileStore,
        AppPaths paths,
        bool previewMode = false,
        EmulatorSettingsStore? settingsStore = null,
        DeviceToolsService? deviceTools = null)
    {
        _adb = adb;
        _videoFactory = videoFactory;
        _channelHub = channelHub;
        _profileStore = profileStore;
        _paths = paths;
        _previewMode = previewMode;
        _settingsStore = settingsStore ?? new EmulatorSettingsStore(paths.EmulatorSettingsPath);
        _deviceTools = deviceTools ?? new DeviceToolsService(adb, paths);
        _deviceTools.PreferredSerialProvider = () => !string.IsNullOrWhiteSpace(_connectedSerial) ? _connectedSerial : _preferredSerial;

        Settings = _previewMode ? new EmulatorSettings() : _settingsStore.Load();
        _adb.PreferSharedAdb = Settings.PreferSharedAdb;
        _adb.ServerHost = Settings.AdbServerHost;
        _adb.ServerPort = Settings.AdbServerPort;
        _adb.UseLibUsb = Settings.AdbUseLibUsb;
        Profiles = _profileStore.ListProfiles();
        ActiveDescriptor = Profiles[0];
        ActiveProfile = GameProfile.CreateDefault(ActiveDescriptor.DefaultFps, ActiveDescriptor.DisplayName);
        if (!_previewMode)
        {
            TryLoadProfile(ActiveDescriptor, out _);
        }
    }

    public void UpdateSettings(Action<EmulatorSettings> mutate, bool persist = true)
    {
        mutate(Settings);
        Settings.Normalize();
        _adb.PreferSharedAdb = Settings.PreferSharedAdb;
        _adb.ServerHost = Settings.AdbServerHost;
        _adb.ServerPort = Settings.AdbServerPort;
        _adb.UseLibUsb = Settings.AdbUseLibUsb;
        if (persist && !_previewMode)
        {
            try { _settingsStore.Save(Settings); } catch { }
        }

        SettingsChanged?.Invoke();
    }

    public void ApplyAdbConfiguration(int port, bool useLibUsb, bool preferSharedAdb = true, string? host = null)
    {
        UpdateSettings(s =>
        {
            s.PreferSharedAdb = preferSharedAdb;
            if (!string.IsNullOrWhiteSpace(host))
            {
                s.AdbServerHost = host.Trim();
            }

            s.AdbServerPort = port;
            s.AdbUseLibUsb = useLibUsb;
        });
    }

    public async Task ApplyStreamQualityAndRestartIfStreamingAsync(Action<EmulatorSettings> mutate, CancellationToken ct = default)
    {
        bool wasStreaming = IsStreaming;
        UpdateSettings(mutate);
        if (wasStreaming)
        {
            ExitPlayModeIfActive();
            await StopStreamAsync();
            await StartStreamAsync(ct);
        }
    }

    public void MarkProfileDirty()
    {
        _profileDirty = true;
    }

    public bool AutoSaveIfDirty()
    {
        if (!_profileDirty || _previewMode)
        {
            return false;
        }

        try
        {
            _profileStore.Save(ActiveDescriptor, ActiveProfile);
            _profileDirty = false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool TryLoadProfile(GameProfileDescriptor descriptor, out string? errorMessage)
    {
        AutoSaveIfDirty();
        ActiveDescriptor = descriptor;
        _profileDirty = false;
        try
        {
            ActiveProfile = _profileStore.Load(descriptor);
            errorMessage = null;
            return true;
        }
        catch (Exception e)
        {
            ActiveProfile = GameProfile.CreateDefault(descriptor.DefaultFps, descriptor.DisplayName);
            errorMessage = e.Message;
            return false;
        }
    }

    public void SaveActiveProfile()
    {
        _profileStore.Save(ActiveDescriptor, ActiveProfile);
        _profileDirty = false;
        StatusChanged?.Invoke($"方案「{ActiveDescriptor.DisplayName}」已保存（共 {ActiveProfile.Bindings.Count} 个键位）。");
    }

    public GameProfileDescriptor SaveActiveAsDefaultProfile()
    {
        var saved = _profileStore.SaveAsDefault(ActiveProfile);
        Profiles = _profileStore.ListProfiles();
        ActiveDescriptor = Profiles.First(p => string.Equals(p.Id, saved.Id, StringComparison.OrdinalIgnoreCase));
        ActiveProfile = _profileStore.Load(ActiveDescriptor);
        _profileDirty = false;
        ProfilesChanged?.Invoke();
        StatusChanged?.Invoke($"当前键位已保存为「{ActiveDescriptor.DisplayName}」（下次启动默认加载）。");
        return ActiveDescriptor;
    }

    public GameProfileDescriptor CreateProfile(string name, bool copyCurrent)
    {
        var created = _profileStore.Create(name, copyCurrent ? ActiveProfile : null);
        Profiles = _profileStore.ListProfiles();
        ActiveDescriptor = Profiles.First(p => p.Id == created.Id);
        ActiveProfile = _profileStore.Load(ActiveDescriptor);
        ProfilesChanged?.Invoke();
        StatusChanged?.Invoke($"已新建方案「{ActiveDescriptor.DisplayName}」。");
        return ActiveDescriptor;
    }

    public GameProfileDescriptor RenameActiveProfile(string newName)
    {
        var updated = _profileStore.Rename(ActiveDescriptor, newName, ActiveProfile);
        Profiles = _profileStore.ListProfiles();
        ActiveDescriptor = Profiles.First(p => p.Id == updated.Id);
        ProfilesChanged?.Invoke();
        StatusChanged?.Invoke($"已重命名为「{ActiveDescriptor.DisplayName}」。");
        return ActiveDescriptor;
    }

    public void DeleteActiveProfile()
    {
        var toDelete = ActiveDescriptor;
        _profileStore.Delete(toDelete);
        Profiles = _profileStore.ListProfiles();
        ActiveDescriptor = Profiles[0];
        TryLoadProfile(ActiveDescriptor, out _);
        ProfilesChanged?.Invoke();
        StatusChanged?.Invoke($"已删除方案「{toDelete.DisplayName}」。");
    }

    public Rectangle GetImageRect(Size canvasSize) =>
        ViewportMath.ViewportBounds(canvasSize, PhoneScreenSize, ViewZoom, ViewPan);

    public void SetPreviewScreenSize(Size size)
    {
        PhoneScreenSize = size;
        ViewportChanged?.Invoke();
    }

    public void ZoomAt(Size canvasSize, float targetZoom, Point anchor)
    {
        if (_swiping)
        {
            return;
        }

        ExitPlayModeIfActive();
        (ViewZoom, ViewPan) = ViewportMath.ZoomAt(canvasSize, PhoneScreenSize, ViewZoom, ViewPan, targetZoom, anchor);
        ViewportChanged?.Invoke();
    }

    public void FitViewport()
    {
        if (_swiping)
        {
            return;
        }

        ExitPlayModeIfActive();
        ViewZoom = 1f;
        ViewPan = PointF.Empty;
        ViewportChanged?.Invoke();
    }

    public void SetPan(Size canvasSize, PointF pan)
    {
        ViewPan = ViewportMath.ClampPan(canvasSize, PhoneScreenSize, ViewZoom, pan);
        ViewportChanged?.Invoke();
    }

    public void ClampViewport(Size canvasSize)
    {
        ViewPan = ViewportMath.ClampPan(canvasSize, PhoneScreenSize, ViewZoom, ViewPan);
        ViewportChanged?.Invoke();
    }

    public bool TrySetMode(WorkbenchMode nextMode, Func<Keys, bool> isKeyDown)
    {
        if (nextMode == Mode && nextMode != WorkbenchMode.Play)
        {
            return true;
        }

        bool leavingEdit = Mode == WorkbenchMode.Edit && nextMode != WorkbenchMode.Edit;
        bool autoSaved = leavingEdit && AutoSaveIfDirty();

        ReleaseAllInputs();

        if (nextMode == WorkbenchMode.Play)
        {
            try
            {
                ActiveProfile.Validate();
            }
            catch (IOException e)
            {
                StatusChanged?.Invoke(e.Message);
                return false;
            }

            if (_channel == null || !_channel.Connected)
            {
                StatusChanged?.Invoke(_viewOnlyStream && _viewOnlyHint.Length > 0
                    ? _viewOnlyHint
                    : "手机触控未连接。请先连接画面（小米/澎湃OS需开启「USB 调试（安全设置）」）。");
                return false;
            }

            DispatchCommands(InputEngine.BeginPlayMode(ActiveProfile, isKeyDown));
            Mode = WorkbenchMode.Play;
            _video?.SetTitle("PhoneNotify - 模拟游玩中 · F8/Esc 暂停");
            string altLabel = GameProfile.FormatKeyLabel(ActiveProfile.FreeCursorKey);
            string altModeText = ActiveProfile.AltCursorMode == FreeCursorTriggerMode.Toggle
                ? $"{altLabel} 切换鼠标"
                : $"按住 {altLabel} 呼出鼠标";
            StatusChanged?.Invoke($"游玩中 · {altModeText}（奔跑不断触） · F12 键位提示 · F8/Esc 退出捕获");
            ModeChanged?.Invoke(Mode);
            return true;
        }

        Mode = nextMode;
        _video?.SetTitle("PhoneNotify - 手机模拟器");
        StatusChanged?.Invoke(nextMode == WorkbenchMode.Edit
            ? "键位编辑 · 修改后退出编辑或关闭窗口均会自动保存；也可在“方案 ⋯”中存为 Default 默认方案。"
            : (autoSaved ? $"键位已自动保存到「{ActiveDescriptor.DisplayName}」 · " : "") +
              "模拟器浏览 · 右键返回 · 中键桌面 · 滚轮滑动 · Ctrl+V 粘贴中文 · F8 游玩");
        ModeChanged?.Invoke(Mode);
        return true;
    }

    public void ExitPlayModeIfActive()
    {
        if (Mode == WorkbenchMode.Play)
        {
            TrySetMode(WorkbenchMode.Browse, _ => false);
        }
        else
        {
            ReleaseAllInputs();
        }
    }

    public void SuspendPage()
    {
        if (Mode != WorkbenchMode.Browse)
        {
            TrySetMode(WorkbenchMode.Browse, _ => false);
        }
        else
        {
            AutoSaveIfDirty();
            ReleaseAllInputs();
        }
    }

    public void ReleaseAllInputs()
    {
        var commands = InputEngine.ReleaseAll();
        try
        {
            DispatchCommands(commands);
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
        {
        }
    }

    public void SendDirectTouch(long pointerId, Point phonePoint, bool down)
    {
        var cmd = InputEngine.TrackTouch(pointerId, phonePoint, down);
        if (cmd.HasValue)
        {
            DispatchCommand(cmd.Value);
        }
    }

    public void DispatchCommands(IReadOnlyList<TouchCommand> commands)
    {
        foreach (var cmd in commands)
        {
            DispatchCommand(cmd);
        }
    }

    private void DispatchCommand(TouchCommand cmd)
    {
        _channel?.SendTouch(cmd.PointerId, cmd.Action, cmd.Point, PhoneScreenSize);
    }

    // --- Emulator Daily Direct Control Actions ---

    public void SendAndroidBack()
    {
        if (_channel is not { Connected: true }) return;
        _channel.SendBackOrScreenOn();
    }

    public void SendAndroidHome()
    {
        if (_channel is not { Connected: true }) return;
        _channel.SendKeyTap(AndroidKeycodes.Home);
    }

    public void SendAndroidAppSwitch()
    {
        if (_channel is not { Connected: true }) return;
        _channel.SendKeyTap(AndroidKeycodes.AppSwitch);
    }

    public void SendVolumeStep(bool up)
    {
        if (_channel is not { Connected: true }) return;
        _channel.SendKeyTap(up ? AndroidKeycodes.VolumeUp : AndroidKeycodes.VolumeDown);
    }

    public void SendRotateDevice()
    {
        if (_channel is not { Connected: true })
        {
            StatusChanged?.Invoke("请先连接手机画面。");
            return;
        }

        ExitPlayModeIfActive();
        _channel.RotateDevice();
        StatusChanged?.Invoke("已向手机发送屏幕旋转指令。");
    }

    public void ToggleNotificationPanel(bool quickSettings = false)
    {
        if (_channel is not { Connected: true })
        {
            StatusChanged?.Invoke("请先连接手机画面。");
            return;
        }

        if (quickSettings)
        {
            _channel.ExpandQuickSettings();
            _notificationPanelOpen = true;
            return;
        }

        if (_notificationPanelOpen)
        {
            _channel.CollapsePanels();
            _notificationPanelOpen = false;
        }
        else
        {
            _channel.ExpandNotifications();
            _notificationPanelOpen = true;
        }
    }

    public void SendBrowseText(string text)
    {
        if (_channel is not { Connected: true } || string.IsNullOrEmpty(text))
        {
            return;
        }

        // Preserve strict character ordering if a clipboard paste burst is currently in flight
        lock (_pasteQueueLock)
        {
            if (_pastePacerActive && _pendingPasteText.Length > 0)
            {
                _pendingPasteText.Append(text);
                return;
            }
        }

        // Pure ASCII short strings go via fast INJECT_TEXT; CJK / Unicode / multi-char goes via paced SET_CLIPBOARD + paste!
        bool pureAscii = text.All(c => c >= 0x20 && c <= 0x7E);
        if (pureAscii && text.Length <= 64)
        {
            _channel.SendText(text);
        }
        else
        {
            PasteTextToPhone(text);
        }
    }

    public void PasteTextToPhone(string text)
    {
        if (_channel is not { Connected: true } || string.IsNullOrEmpty(text))
        {
            return;
        }

        bool sendImmediately = false;
        lock (_pasteQueueLock)
        {
            if (!_pastePacerActive)
            {
                _pastePacerActive = true;
                sendImmediately = true;
            }
            else
            {
                // Coalesce rapid character/IME bursts so back-to-back SET_CLIPBOARD calls never overwrite
                // Android's ClipboardManager before the target app finishes consuming KEYCODE_PASTE!
                _pendingPasteText.Append(text);
            }
        }

        if (sendImmediately)
        {
            _lastSentClipboard = text;
            _channel.SetClipboard(text, paste: true);
            if (_pasteMinIntervalMs <= 0)
            {
                lock (_pasteQueueLock)
                {
                    _pastePacerActive = false;
                }
            }
            else
            {
                _ = DrainPendingPastesAsync();
            }
        }
    }

    private async Task DrainPendingPastesAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(_pasteMinIntervalMs, _shutdownCts.Token).ConfigureAwait(false);

                string nextBatch;
                IControlChannel? activeChannel;
                lock (_pasteQueueLock)
                {
                    activeChannel = _channel;
                    if (_pendingPasteText.Length == 0 || activeChannel is not { Connected: true } || _closing)
                    {
                        _pendingPasteText.Clear();
                        _pastePacerActive = false;
                        return;
                    }

                    nextBatch = _pendingPasteText.ToString();
                    _pendingPasteText.Clear();
                }

                _lastSentClipboard = nextBatch;
                activeChannel.SetClipboard(nextBatch, paste: true);
            }
        }
        catch
        {
            lock (_pasteQueueLock)
            {
                _pendingPasteText.Clear();
                _pastePacerActive = false;
            }
        }
    }

    public void RequestPhoneCopy(bool cut = false)
    {
        if (_channel is not { Connected: true })
        {
            return;
        }

        _channel.RequestClipboard(cut ? ScrcpyCopyKey.Cut : ScrcpyCopyKey.Copy);
    }

    public void SendBrowseKey(int androidKeycode, int metaState = 0)
    {
        if (_channel is not { Connected: true })
        {
            return;
        }

        _channel.SendKeyTap(androidKeycode, metaState);
    }

    public async Task SendBrowseScrollAsync(Point phonePoint, int wheelDelta, bool horizontal = false)
    {
        if (_channel is not { Connected: true } || PhoneScreenSize.IsEmpty || wheelDelta == 0)
        {
            return;
        }

        if (!Settings.TouchScrollFallback)
        {
            float normalizedStep = Math.Clamp(wheelDelta / 120f * 0.25f, -1f, 1f);
            float h = horizontal ? normalizedStep : 0f;
            float v = horizontal ? 0f : normalizedStep;
            _channel.SendScroll(phonePoint, PhoneScreenSize, h, v);
            return;
        }

        // Fallback short touch drag for apps ignoring standard Android scroll events
        if (_swiping)
        {
            return;
        }

        int travel = (int)(PhoneScreenSize.Height * 0.16f) * Math.Sign(wheelDelta);
        var start = phonePoint;
        var end = new Point(
            Math.Clamp(start.X + (horizontal ? travel : 0), 4, Math.Max(4, PhoneScreenSize.Width - 5)),
            Math.Clamp(start.Y + (horizontal ? 0 : travel), 4, Math.Max(4, PhoneScreenSize.Height - 5)));

        SendDirectTouch(InputMapperEngine.TwoFingerFirstId, start, down: true);
        for (int s = 1; s <= 5; s++)
        {
            await Task.Delay(10);
            var mid = new Point(
                start.X + (end.X - start.X) * s / 5,
                start.Y + (end.Y - start.Y) * s / 5);
            SendDirectTouch(InputMapperEngine.TwoFingerFirstId, mid, down: true);
        }

        SendDirectTouch(InputMapperEngine.TwoFingerFirstId, Point.Empty, down: false);
    }

    public async Task PinchZoomOnPhoneAsync(Point centerPhonePoint, bool zoomIn, CancellationToken ct = default)
    {
        if (_swiping || _channel is not { Connected: true } || PhoneScreenSize.IsEmpty)
        {
            return;
        }

        _swiping = true;
        try
        {
            int minSpan = Math.Max(36, Math.Min(PhoneScreenSize.Width, PhoneScreenSize.Height) / 14);
            int maxSpan = Math.Max(minSpan + 60, Math.Min(PhoneScreenSize.Width, PhoneScreenSize.Height) / 4);
            int fromSpan = zoomIn ? minSpan : maxSpan;
            int toSpan = zoomIn ? maxSpan : minSpan;

            const int steps = 8;
            for (int i = 0; i <= steps; i++)
            {
                if (i > 0)
                {
                    await Task.Delay(12, ct);
                }

                int span = fromSpan + (toSpan - fromSpan) * i / steps;
                int offset = (int)(span * 0.707f);
                var p1 = new Point(
                    Math.Clamp(centerPhonePoint.X - offset, 2, PhoneScreenSize.Width - 3),
                    Math.Clamp(centerPhonePoint.Y - offset, 2, PhoneScreenSize.Height - 3));
                var p2 = new Point(
                    Math.Clamp(centerPhonePoint.X + offset, 2, PhoneScreenSize.Width - 3),
                    Math.Clamp(centerPhonePoint.Y + offset, 2, PhoneScreenSize.Height - 3));

                SendDirectTouch(InputMapperEngine.TwoFingerFirstId, p1, down: true);
                SendDirectTouch(InputMapperEngine.TwoFingerSecondId, p2, down: true);
            }
        }
        catch
        {
        }
        finally
        {
            try
            {
                SendDirectTouch(InputMapperEngine.TwoFingerSecondId, Point.Empty, down: false);
                SendDirectTouch(InputMapperEngine.TwoFingerFirstId, Point.Empty, down: false);
            }
            catch
            {
                ReleaseAllInputs();
            }

            _swiping = false;
        }
    }

    public async Task<string> CaptureQuickScreenshotAsync(CancellationToken ct = default)
    {
        string serial = _connectedSerial.Length > 0
            ? _connectedSerial
            : await _adb.ResolveTargetDeviceAsync(_preferredSerial, ct);
        string saved = await _deviceTools.CaptureScreenshotAsync(serial, ct);
        StatusChanged?.Invoke("截图已保存：" + saved);
        return saved;
    }

    public async Task HandleDroppedFilesAsync(IReadOnlyList<string> paths, CancellationToken ct = default)
    {
        var files = paths.Where(File.Exists).ToArray();
        if (files.Length == 0)
        {
            return;
        }

        string serial = _connectedSerial.Length > 0
            ? _connectedSerial
            : await _adb.ResolveTargetDeviceAsync(_preferredSerial, ct);

        var apks = files.Where(f => string.Equals(Path.GetExtension(f), ".apk", StringComparison.OrdinalIgnoreCase)).ToArray();
        var regular = files.Except(apks, StringComparer.OrdinalIgnoreCase).ToArray();

        foreach (string apk in apks)
        {
            string name = Path.GetFileName(apk);
            StatusChanged?.Invoke($"正在安装 APK：{name} …");
            await _deviceTools.InstallApkAsync(serial, apk, ct);
            StatusChanged?.Invoke($"APK 安装成功：{name}");
        }

        if (regular.Length > 0)
        {
            var uploaded = await _deviceTools.PushDroppedFilesAsync(
                serial,
                regular,
                "/sdcard/Download",
                (idx, total, name) => StatusChanged?.Invoke($"正在传输到手机 ({idx}/{total})：{name} …"),
                ct);
            StatusChanged?.Invoke(uploaded.Count == 1
                ? $"已传至手机 Download：{Path.GetFileName(uploaded[0])}"
                : $"已将 {uploaded.Count} 个文件传至手机 /sdcard/Download");
        }
    }

    public void ResetAutoConnectBackoff()
    {
        _autoConnectFailCount = 0;
        _lastAutoConnectAttemptMs = 0;
        _lastFailedAutoSerial = "";
        _userManuallyDisconnected = false;
    }

    public async Task SelectDeviceAsync(string serial, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(serial) || _closing)
        {
            return;
        }

        _preferredSerial = serial;
        PreferredSerialChanged?.Invoke(_preferredSerial);
        ResetAutoConnectBackoff();
        DevicesChanged?.Invoke();

        if (IsStreaming && !string.Equals(_connectedSerial, serial, StringComparison.Ordinal))
        {
            ExitPlayModeIfActive();
            await StopStreamAsync();
        }

        var match = _discoveredDevices.FirstOrDefault(d => string.Equals(d.Serial, serial, StringComparison.Ordinal));
        if (match != null && !match.IsReady)
        {
            await ScanDevicesAndAutoConnectAsync(manualRescan: true, autoConnectIfIdle: true, ct);
            return;
        }

        if (!IsStreaming && !_busy)
        {
            await StartStreamAsync(ct);
        }
    }

    public async Task<AdbDevicesSnapshot> ScanDevicesAndAutoConnectAsync(
        bool manualRescan = false,
        bool autoConnectIfIdle = true,
        CancellationToken ct = default)
    {
        if (_previewMode || _closing || _adbMaintenanceActive)
        {
            return new AdbDevicesSnapshot(_discoveredDevices);
        }

        if (manualRescan)
        {
            ResetAutoConnectBackoff();
        }

        if (Interlocked.CompareExchange(ref _scanningDevices, 1, 0) != 0)
        {
            return new AdbDevicesSnapshot(_discoveredDevices);
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdownCts.Token);
        var token = linked.Token;

        try
        {
            var raw = await _adb.ScanDevicesAsync(recoverOffline: manualRescan || !IsStreaming, token);

            // Query human-friendly retail model name (e.g. "Xiaomi 17 Pro Max") once per authorized device
            foreach (var dev in raw.Entries.Where(e => e.IsReady))
            {
                bool known;
                lock (_friendlyNames)
                {
                    known = _friendlyNames.ContainsKey(dev.Serial);
                }

                if (!known)
                {
                    string friendly = await TryQueryFriendlyDeviceNameAsync(dev.Serial, token);
                    if (!string.IsNullOrWhiteSpace(friendly))
                    {
                        lock (_friendlyNames)
                        {
                            _friendlyNames[dev.Serial] = friendly;
                        }
                    }
                }
            }

            List<AdbDeviceEntry> enrichedList;
            lock (_friendlyNames)
            {
                enrichedList = raw.Entries
                    .Select(e => _friendlyNames.TryGetValue(e.Serial, out string? fn) ? e with { FriendlyName = fn } : e)
                    .ToList();
            }

            var snapshot = new AdbDevicesSnapshot(enrichedList);
            _discoveredDevices = snapshot.Entries;

            // If user just plugged in a phone and tapped "Allow USB debugging" on it, prioritize that newly authorized phone!
            if (!string.IsNullOrWhiteSpace(_pendingAuthSerial) &&
                snapshot.Entries.Any(e => e.IsReady && string.Equals(e.Serial, _pendingAuthSerial, StringComparison.Ordinal)))
            {
                _preferredSerial = _pendingAuthSerial;
                _pendingAuthSerial = null;
                PreferredSerialChanged?.Invoke(_preferredSerial);
            }

            var currentUnauth = snapshot.Entries.FirstOrDefault(e =>
                e.Transport == AdbTransportKind.Usb && e.State is AdbDeviceState.Unauthorized or AdbDeviceState.Connecting);
            if (currentUnauth != null)
            {
                _pendingAuthSerial = currentUnauth.Serial;
            }

            // Keep PreferredSerial valid or automatically adopt best ready USB/Wireless device
            bool preferredStillPresent = !string.IsNullOrWhiteSpace(_preferredSerial) &&
                                         snapshot.Entries.Any(e => string.Equals(e.Serial, _preferredSerial, StringComparison.Ordinal));
            var autoBest = snapshot.PickBestTarget(_preferredSerial, allowEmulatorWithoutExplicitSelection: false);

            if (!preferredStillPresent && autoBest != null)
            {
                _preferredSerial = autoBest.Serial;
                PreferredSerialChanged?.Invoke(_preferredSerial);
            }
            else if (preferredStillPresent && !string.IsNullOrWhiteSpace(_preferredSerial))
            {
                // If previously selected entry was unauthorized/offline and a USB phone is now ready, prefer ready target
                var currentChosen = snapshot.Entries.First(e => string.Equals(e.Serial, _preferredSerial, StringComparison.Ordinal));
                if (!currentChosen.IsReady && autoBest != null)
                {
                    _preferredSerial = autoBest.Serial;
                    PreferredSerialChanged?.Invoke(_preferredSerial);
                }
            }

            DevicesChanged?.Invoke();

            var explicitReady = !string.IsNullOrWhiteSpace(_preferredSerial)
                ? snapshot.Entries.FirstOrDefault(e => e.IsReady && string.Equals(e.Serial, _preferredSerial, StringComparison.Ordinal))
                : null;
            var connectCandidate = explicitReady ?? autoBest;

            if (connectCandidate != null)
            {
                _lastIdleDiscoveryDiag = "";
                bool allowAuto = autoConnectIfIdle && (manualRescan || !_userManuallyDisconnected);
                if (allowAuto && !IsStreaming && !_busy && !_closing)
                {
                    long now = Environment.TickCount64;
                    bool throttled = !manualRescan &&
                                     string.Equals(_lastFailedAutoSerial, connectCandidate.Serial, StringComparison.Ordinal) &&
                                     _autoConnectFailCount > 0 &&
                                     now - _lastAutoConnectAttemptMs < Math.Min(12000, _autoConnectFailCount * 3000);
                    if (!throttled)
                    {
                        _lastAutoConnectAttemptMs = now;
                        try
                        {
                            await StartStreamAsync(token);
                            ResetAutoConnectBackoff();
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            _lastFailedAutoSerial = connectCandidate.Serial;
                            _autoConnectFailCount++;
                            StatusChanged?.Invoke("自动连接重试中：" + ex.Message);
                        }
                    }
                }
                else if (manualRescan && IsStreaming)
                {
                    StatusChanged?.Invoke($"已扫描到 {_discoveredDevices.Count} 台设备 · 当前已连接「{connectCandidate.EffectiveName}」。");
                }
            }
            else if (!IsStreaming && !_busy)
            {
                // All ready phones unplugged -> re-arm auto-connect for the next time user plugs a phone back in!
                _userManuallyDisconnected = false;
                string diag = snapshot.DescribeWhyNoReadyDevice(_preferredSerial);
                if (manualRescan || !string.Equals(_lastIdleDiscoveryDiag, diag, StringComparison.Ordinal))
                {
                    _lastIdleDiscoveryDiag = diag;
                    StatusChanged?.Invoke(diag);
                }
            }

            return snapshot;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            if (manualRescan || !IsStreaming)
            {
                StatusChanged?.Invoke("扫描手机失败：" + e.Message);
            }

            return new AdbDevicesSnapshot(_discoveredDevices);
        }
        finally
        {
            Interlocked.Exchange(ref _scanningDevices, 0);
        }
    }

    private async Task<string> TryQueryFriendlyDeviceNameAsync(string serial, CancellationToken ct)
    {
        foreach (string prop in new[] { "ro.product.marketname", "ro.vendor.oplus.market.name", "ro.config.marketing_name", "ro.product.model" })
        {
            try
            {
                string val = (await _adb.ShellAsync(serial, "getprop " + prop, ct, TimeSpan.FromSeconds(2)).ConfigureAwait(false)).Trim();
                if (!string.IsNullOrWhiteSpace(val))
                {
                    return val;
                }
            }
            catch
            {
            }
        }

        return "";
    }

    public async Task EnsureSessionAsync(CancellationToken ct = default)
    {
        if (_previewMode || _closing || _busy || IsStreaming)
        {
            return;
        }

        await ScanDevicesAndAutoConnectAsync(manualRescan: false, autoConnectIfIdle: true, ct);
    }

    public async Task<bool> RefreshPictureAsync(bool silentOnNoDevice = false, CancellationToken ct = default)
    {
        if (_busy)
        {
            return false;
        }

        if (IsStreaming)
        {
            ExitPlayModeIfActive();
            ApplyPendingOrientation();
            ViewportChanged?.Invoke();
            StatusChanged?.Invoke("实时画面已重新适配；横竖屏自动跟随串流。");
            return true;
        }

        ExitPlayModeIfActive();
        _busy = true;
        try
        {
            _connectedSerial = await _adb.ResolveTargetDeviceAsync(_preferredSerial, ct);
            using var bytes = new MemoryStream();
            await _adb.ExecOutToStreamAsync(_connectedSerial, ["screencap", "-p"], bytes, ct);

            if (!PngPayloadExtractor.TryExtract(
                    bytes.GetBuffer().AsSpan(0, (int)bytes.Length),
                    out byte[] cleanPng,
                    out _,
                    out string diag))
            {
                var fallbackSize = await TryResolveScreenSizeFastAsync(_connectedSerial, ct);
                if (!fallbackSize.IsEmpty)
                {
                    PhoneScreenSize = fallbackSize;
                }

                throw new IOException(diag);
            }

            using var cleanStream = new MemoryStream(cleanPng, writable: false);
            using var image = Image.FromStream(cleanStream);
            var copy = new Bitmap(image);
            PhoneScreenSize = copy.Size;
            StaticFrameUpdated?.Invoke(IsStreaming ? null : copy);
            StatusChanged?.Invoke($"画面 {PhoneScreenSize.Width}×{PhoneScreenSize.Height} · 点击“连接”开启模拟器实时音画串流。");
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            StatusChanged?.Invoke("无法读取静态截图：" + e.Message);
            if (!silentOnNoDevice)
            {
                throw;
            }

            return false;
        }
        finally
        {
            _busy = false;
        }
    }

    public async Task StartStreamAsync(CancellationToken ct = default)
    {
        if (_closing || _busy || IsStreaming)
        {
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdownCts.Token);
        var token = linked.Token;

        _busy = true;
        _userManuallyDisconnected = false;
        _viewOnlyStream = false;
        _viewOnlyHint = "";
        try
        {
            ActiveProfile.Validate();
            _connectedSerial = await _adb.ResolveTargetDeviceAsync(_preferredSerial, token);
            if (!string.Equals(_preferredSerial, _connectedSerial, StringComparison.Ordinal))
            {
                _preferredSerial = _connectedSerial;
                PreferredSerialChanged?.Invoke(_preferredSerial);
            }

            var fastSize = await TryResolveScreenSizeFastAsync(_connectedSerial, token);
            if (!fastSize.IsEmpty)
            {
                PhoneScreenSize = fastSize;
            }
            else if (PhoneScreenSize.Width <= 0 || PhoneScreenSize.Height <= 0)
            {
                PhoneScreenSize = await ResolveScreenSizeForStreamAsync(_connectedSerial, token);
            }

            bool stayAwake = !(GetCachedSdkVersion?.Invoke(_connectedSerial) >= 35);

            try
            {
                var channel = await _channelHub.AcquireAsync(_connectedSerial, ScrcpyChannelRole.Workbench, stayAwake, token);
                if (_closing || token.IsCancellationRequested)
                {
                    await _channelHub.ReleaseAsync(_connectedSerial, ScrcpyChannelRole.Workbench);
                    return;
                }

                _channel = channel;
                _channel.Disconnected += OnChannelDisconnected;
                _channel.ClipboardReceived += OnChannelClipboardReceived;
            }
            catch (Exception controlErr) when (!token.IsCancellationRequested && !_closing)
            {
                _channel = null;
                _viewOnlyStream = true;
                _viewOnlyHint = "画面已连接（仅观看）· " + controlErr.Message;
            }

            _video = await _videoFactory.StartAsync(_connectedSerial, PhoneScreenSize, Settings.ToStreamOptions(), token);
            if (_closing || token.IsCancellationRequested)
            {
                await StopStreamAsync();
                return;
            }

            _video.OrientationDetected += _ => OrientationChanged?.Invoke();
            StaticFrameUpdated?.Invoke(null);
            VideoAttached?.Invoke();

            if (_viewOnlyStream)
            {
                StatusChanged?.Invoke(_viewOnlyHint);
            }
            else
            {
                string devTitle = _discoveredDevices.FirstOrDefault(d => d.Serial == _connectedSerial)?.EffectiveName ?? "";
                string devPrefix = string.IsNullOrWhiteSpace(devTitle) ? "模拟器已连接" : $"已连接 {devTitle}";
                string audioBadge = Settings.AudioEnabled ? "声音已开启" : "已静音";
                StatusChanged?.Invoke($"{devPrefix} ({Settings.MaxFps}FPS · {audioBadge}) · 点击画面可直接中文打字 · F8 游玩");
            }
        }
        catch (Exception)
        {
            await StopStreamAsync();
            throw;
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task<Size> TryResolveScreenSizeFastAsync(string serial, CancellationToken ct)
    {
        try
        {
            string wmOut = await _adb.ShellAsync(serial, "wm size", ct, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            if (DisplaySizeParser.TryParseWmSize(wmOut, out var size))
            {
                try
                {
                    string dispOut = await _adb.ShellAsync(serial, "dumpsys window displays", ct, TimeSpan.FromSeconds(4)).ConfigureAwait(false);
                    size = DisplaySizeParser.ApplyDisplayRotation(size, dispOut);
                }
                catch
                {
                }

                return size;
            }
        }
        catch
        {
        }

        return Size.Empty;
    }

    private async Task<Size> ResolveScreenSizeForStreamAsync(string serial, CancellationToken ct)
    {
        var fast = await TryResolveScreenSizeFastAsync(serial, ct).ConfigureAwait(false);
        if (!fast.IsEmpty)
        {
            return fast;
        }

        try
        {
            using var bytes = new MemoryStream();
            await _adb.ExecOutToStreamAsync(serial, ["screencap", "-p"], bytes, ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
            if (PngPayloadExtractor.TryExtract(bytes.GetBuffer().AsSpan(0, (int)bytes.Length), out _, out var dims, out _) &&
                dims.Width > 0 && dims.Height > 0)
            {
                return dims;
            }
        }
        catch
        {
        }

        return new Size(1080, 2400);
    }

    public bool ApplyPendingOrientation(int? overrideOrientation = null)
    {
        int orientation = overrideOrientation ?? _video?.TakePendingOrientation() ?? -1;
        if (orientation < 0 || PhoneScreenSize.Width <= 0 || PhoneScreenSize.Height <= 0)
        {
            return false;
        }

        int currentOrientation = PhoneScreenSize.Width > PhoneScreenSize.Height ? 1 : 0;
        if (orientation == currentOrientation)
        {
            return false;
        }

        // Keep Play mode seamless or safely release in-flight fingers and re-anchor crosshair center
        bool wasPlaying = Mode == WorkbenchMode.Play;
        ReleaseAllInputs();
        InputEngine.ResetAimAnchorOnOrientationChange();

        PhoneScreenSize = new Size(PhoneScreenSize.Height, PhoneScreenSize.Width);
        ViewportChanged?.Invoke();
        StatusChanged?.Invoke((orientation == 1 ? "已切换横屏" : "已切换竖屏") +
                              (wasPlaying ? " · 准星与触控已同步适应新方向" : " · 画面与触控已同步 · F8 开始游玩"));
        return true;
    }

    public async Task TwoFingerSwipeAsync(CancellationToken ct = default)
    {
        if (_swiping || _channel == null || !_channel.Connected || PhoneScreenSize.IsEmpty)
        {
            StatusChanged?.Invoke("请先连接手机画面。");
            return;
        }

        ExitPlayModeIfActive();
        _swiping = true;
        try
        {
            var start = ViewportMath.TwoFingerSwipePoints(PhoneScreenSize, 0, 24);
            SendDirectTouch(InputMapperEngine.TwoFingerFirstId, start.First, down: true);
            SendDirectTouch(InputMapperEngine.TwoFingerSecondId, start.Second, down: true);

            for (int step = 1; step <= 24; step++)
            {
                await Task.Delay(16, ct);
                var pts = ViewportMath.TwoFingerSwipePoints(PhoneScreenSize, step, 24);
                SendDirectTouch(InputMapperEngine.TwoFingerFirstId, pts.First, down: true);
                SendDirectTouch(InputMapperEngine.TwoFingerSecondId, pts.Second, down: true);
            }

            StatusChanged?.Invoke("双指上滑已发送，串流保持连接。");
        }
        catch (Exception e)
        {
            StatusChanged?.Invoke("双指上滑失败：" + e.Message);
        }
        finally
        {
            try
            {
                SendDirectTouch(InputMapperEngine.TwoFingerSecondId, Point.Empty, down: false);
                SendDirectTouch(InputMapperEngine.TwoFingerFirstId, Point.Empty, down: false);
            }
            catch
            {
                ReleaseAllInputs();
            }

            _swiping = false;
        }
    }

    public async Task SetPhysicalScreenAsync(bool on)
    {
        if (SharedPhysicalScreenControl != null)
        {
            await SharedPhysicalScreenControl(_connectedSerial, on);
            return;
        }

        if (_channel == null || !_channel.Connected)
        {
            StatusChanged?.Invoke("请先连接手机画面。");
            return;
        }

        await _channel.SetDisplayPowerAsync(on);
        if (SharedPhysicalScreenRefresh != null && _connectedSerial.Length > 0)
        {
            await SharedPhysicalScreenRefresh(_connectedSerial);
        }
    }

    public bool CheckStreamHealth()
    {
        if (_video == null && _channel == null)
        {
            return true;
        }

        bool videoDead = _video == null || _video.HasExited;
        bool controlDead = !_viewOnlyStream && (_channel == null || !_channel.Connected);
        if (videoDead || controlDead)
        {
            if (!videoDead && _channel is ScrcpyControlChannel scc &&
                scc.LastServerDiagnostic.Contains("INJECT_EVENTS", StringComparison.OrdinalIgnoreCase))
            {
                _viewOnlyStream = true;
                _viewOnlyHint = "画面仅观看 · " + ScrcpyControlChannel.FormatControlServerFailure(scc.LastServerDiagnostic, "触控权限受限");
                ExitPlayModeIfActive();
                StatusChanged?.Invoke(_viewOnlyHint);
                return true;
            }

            string log = _video?.GetRecentLog() ?? "视频或触控连接已断开";
            TryWriteStreamLog(log);
            _ = HandleDisconnectAsync("视频或触控连接已断开");
            return false;
        }

        return true;
    }

    public async Task HandleDisconnectAsync(string reason)
    {
        await StopStreamAsync();
        if (!_closing)
        {
            StatusChanged?.Invoke("串流已断开，触点和键鼠已释放。点击“连接”重试。" + reason);
        }
    }

    public async Task StopStreamAsync(bool userInitiated = false)
    {
        if (userInitiated)
        {
            _userManuallyDisconnected = true;
        }

        lock (_pasteQueueLock)
        {
            _pendingPasteText.Clear();
            _pastePacerActive = false;
        }

        AutoSaveIfDirty();
        ReleaseAllInputs();
        if (Mode == WorkbenchMode.Play)
        {
            Mode = WorkbenchMode.Browse;
            ModeChanged?.Invoke(Mode);
        }

        string? cleanupError = null;
        if (_channel != null)
        {
            _channel.Disconnected -= OnChannelDisconnected;
            _channel.ClipboardReceived -= OnChannelClipboardReceived;
            _channel = null;
            if (_connectedSerial.Length > 0)
            {
                try
                {
                    await _channelHub.ReleaseAsync(_connectedSerial, ScrcpyChannelRole.Workbench);
                }
                catch (Exception e)
                {
                    cleanupError = e.Message;
                }
            }
        }

        if (_video != null)
        {
            try
            {
                _video.Dispose();
            }
            catch (Exception e)
            {
                cleanupError = e.Message;
            }
            finally
            {
                _video = null;
            }
        }

        _viewOnlyStream = false;
        _viewOnlyHint = "";
        StaticFrameUpdated?.Invoke(null);
        SessionStopped?.Invoke();

        if (!_closing)
        {
            StatusChanged?.Invoke("串流已停止，所有触点和鼠标捕获已释放。" +
                                  (cleanupError == null ? "" : "清理提示：" + cleanupError));
        }
    }

    public async Task ShutdownAsync()
    {
        _closing = true;
        try { _shutdownCts.Cancel(); } catch (ObjectDisposedException) { }
        await StopStreamAsync();
        _shutdownCts.Dispose();
    }

    public ValueTask DisposeAsync() => new(ShutdownAsync());

    internal void AttachChannelForTesting(IControlChannel channel, Size screenSize)
    {
        if (_channel != null)
        {
            _channel.ClipboardReceived -= OnChannelClipboardReceived;
        }

        _channel = channel;
        _channel.ClipboardReceived += OnChannelClipboardReceived;
        PhoneScreenSize = screenSize;
    }

    private void OnChannelDisconnected(string reason)
    {
        // Health check / UI timer picks up disconnected state cleanly on UI thread.
    }

    private void OnChannelClipboardReceived(string text)
    {
        if (!Settings.SyncClipboardFromPhone || string.IsNullOrEmpty(text) || text == _lastSentClipboard)
        {
            return;
        }

        PhoneClipboardReceived?.Invoke(text);
    }

    private void TryWriteStreamLog(string text)
    {
        try
        {
            Directory.CreateDirectory(_paths.DataDirectory);
            File.WriteAllText(_paths.StreamLogPath, text);
        }
        catch
        {
        }
    }
}
