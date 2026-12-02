using PhoneNotify.Domain;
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
    private readonly AppPaths _paths;
    private readonly bool _previewMode;
    private readonly CancellationTokenSource _shutdownCts = new();

    private IControlChannel? _channel;
    private IVideoProcess? _video;
    private string _connectedSerial = "";
    private bool _busy;
    private bool _swiping;
    private bool _closing;

    public InputMapperEngine InputEngine { get; } = new();
    public List<GameProfileDescriptor> Profiles { get; private set; } = [];
    public GameProfileDescriptor ActiveDescriptor { get; private set; }
    public GameProfile ActiveProfile { get; private set; }

    public WorkbenchMode Mode { get; private set; } = WorkbenchMode.Browse;
    public Size PhoneScreenSize { get; private set; }
    public float ViewZoom { get; private set; } = 1f;
    public PointF ViewPan { get; private set; } = PointF.Empty;
    public bool IsBusy => _busy;
    public bool IsSwiping => _swiping;
    public bool IsStreaming => _video != null && !_video.HasExited;
    public bool IsChannelConnected => _channel is { Connected: true };
    public IntPtr VideoWindowHandle => _video?.WindowHandle ?? IntPtr.Zero;
    public bool IsActiveProfileBuiltIn => GameProfileStore.IsBuiltIn(ActiveDescriptor.Id);
    public string ConnectedSerial => _connectedSerial;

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

    public WorkbenchController(
        IAdbClient adb,
        IVideoProcessFactory videoFactory,
        ControlChannelHub channelHub,
        GameProfileStore profileStore,
        AppPaths paths,
        bool previewMode = false)
    {
        _adb = adb;
        _videoFactory = videoFactory;
        _channelHub = channelHub;
        _profileStore = profileStore;
        _paths = paths;
        _previewMode = previewMode;

        Profiles = _profileStore.ListProfiles();
        ActiveDescriptor = Profiles[0];
        ActiveProfile = GameProfile.CreateDefault(ActiveDescriptor.DefaultFps, ActiveDescriptor.DisplayName);
        if (!_previewMode)
        {
            TryLoadProfile(ActiveDescriptor, out _);
        }
    }

    public bool TryLoadProfile(GameProfileDescriptor descriptor, out string? errorMessage)
    {
        ActiveDescriptor = descriptor;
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
        StatusChanged?.Invoke("配置已保存。切换游戏前请保存；初始触点需要按游戏布局校准。");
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
                StatusChanged?.Invoke("手机未连接。请先连接画面。");
                return false;
            }

            DispatchCommands(InputEngine.BeginPlayMode(ActiveProfile, isKeyDown));
            Mode = WorkbenchMode.Play;
            _video?.SetTitle("PhoneNotify - 映射中 · F8/Esc 暂停");
            StatusChanged?.Invoke("游玩 · F1 锁定/自由光标 · Alt 临时解锁 · F8/Esc 关闭捕获");
            ModeChanged?.Invoke(Mode);
            return true;
        }

        Mode = nextMode;
        _video?.SetTitle("PhoneNotify - 映射暂停 · F8 启用");
        StatusChanged?.Invoke(nextMode == WorkbenchMode.Edit
            ? "编辑 · 拖动控件定位；轮盘方块调整范围；选中触点录入按键。"
            : "实时串流 · 点击拖动操作手机 · F8 捕获/释放键鼠 · 编辑按键独立呼出");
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
        ExitPlayModeIfActive();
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
        if (_channel == null)
        {
            return;
        }

        _channel.SendTouch(cmd.PointerId, cmd.Action, cmd.Point, PhoneScreenSize);
    }

    public async Task EnsureSessionAsync(CancellationToken ct = default)
    {
        if (_previewMode || _closing || _busy || IsStreaming)
        {
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdownCts.Token);
        bool gotFrame = await RefreshPictureAsync(silentOnNoDevice: true, linked.Token);
        if (gotFrame && PhoneScreenSize.Width > 0 && !_closing && !linked.Token.IsCancellationRequested)
        {
            await StartStreamAsync(linked.Token);
        }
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
            _connectedSerial = await _adb.GetSingleUsbDeviceAsync(ct);
            using var bytes = new MemoryStream();
            await _adb.ExecOutToStreamAsync(_connectedSerial, ["screencap", "-p"], bytes, ct);
            bytes.Position = 0;

            using var image = Image.FromStream(bytes);
            var copy = new Bitmap(image);
            PhoneScreenSize = copy.Size;
            StaticFrameUpdated?.Invoke(IsStreaming ? null : copy);
            StatusChanged?.Invoke($"画面 {PhoneScreenSize.Width}×{PhoneScreenSize.Height} · 拖动放置标记，半径和灵敏度在右侧编辑。");
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            StatusChanged?.Invoke("无法读取画面：" + e.Message);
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
        try
        {
            ActiveProfile.Validate();
            if (PhoneScreenSize.Width <= 0 || _connectedSerial.Length == 0)
            {
                bool ok = await RefreshPictureCoreForStartAsync(token);
                if (!ok)
                {
                    throw new IOException("请先连接一台 USB 手机并刷新画面。");
                }
            }

            bool stayAwake = !(GetCachedSdkVersion?.Invoke(_connectedSerial) >= 35);

            var channel = await _channelHub.AcquireAsync(_connectedSerial, ScrcpyChannelRole.Workbench, stayAwake, token);
            if (_closing || token.IsCancellationRequested)
            {
                await _channelHub.ReleaseAsync(_connectedSerial, ScrcpyChannelRole.Workbench);
                return;
            }

            _channel = channel;
            _channel.Disconnected += OnChannelDisconnected;

            _video = await _videoFactory.StartAsync(_connectedSerial, PhoneScreenSize, token);
            if (_closing || token.IsCancellationRequested)
            {
                await StopStreamAsync();
                return;
            }

            _video.OrientationDetected += _ => OrientationChanged?.Invoke();
            StaticFrameUpdated?.Invoke(null);
            VideoAttached?.Invoke();
            StatusChanged?.Invoke("实时串流已连接 · F8 捕获/释放键鼠 · 编辑按键独立呼出 · 双指上滑退出挂机遮罩");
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

    private async Task<bool> RefreshPictureCoreForStartAsync(CancellationToken ct)
    {
        _connectedSerial = await _adb.GetSingleUsbDeviceAsync(ct);
        using var bytes = new MemoryStream();
        await _adb.ExecOutToStreamAsync(_connectedSerial, ["screencap", "-p"], bytes, ct);
        bytes.Position = 0;
        using var image = Image.FromStream(bytes);
        PhoneScreenSize = image.Size;
        return PhoneScreenSize.Width > 0 && PhoneScreenSize.Height > 0;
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

        // Hardware texture dimensions may be padded (e.g. 1088 for a 1080-wide screen).
        // Swap exact device coordinates while preserving all saved mapping ratios.
        ExitPlayModeIfActive();
        PhoneScreenSize = new Size(PhoneScreenSize.Height, PhoneScreenSize.Width);
        ViewportChanged?.Invoke();
        StatusChanged?.Invoke((orientation == 1 ? "已切换横屏" : "已切换竖屏") + " · 画面与触控已同步 · F8 开始游玩");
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

        if (_channel == null || !_channel.Connected || _video == null || _video.HasExited)
        {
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
            StatusChanged?.Invoke("串流已断开，触点和键鼠已释放。点击“连接画面”重试。" + reason);
        }
    }

    public async Task StopStreamAsync()
    {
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
        _channel = channel;
        PhoneScreenSize = screenSize;
    }

    private void OnChannelDisconnected(string reason)
    {
        // Health check / UI timer picks up disconnected state cleanly on UI thread.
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
