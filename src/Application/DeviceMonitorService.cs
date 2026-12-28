using PhoneNotify.Domain;
using PhoneNotify.Infrastructure.Adb;

namespace PhoneNotify.Application;

internal sealed record ScreenBannerState(
    string? SingleSerial,
    bool SupportsShellPanelControl,
    bool ControlsEnabled,
    string DisplayText);

internal sealed class DeviceMonitorService : IAsyncDisposable
{
    private readonly IAdbClient _adb;
    private readonly PhysicalScreenService _screenService;
    private readonly MessageSyncService _messageSync;
    private readonly StartupScreenPolicy _startupPolicy = new();
    private readonly Dictionary<string, int> _sdkCache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private readonly object _lock = new();

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private long _screenQueryGeneration;
    private volatile bool _autoScreenOffEnabled = true;
    private volatile bool _pollingPaused;
    private volatile string? _preferredSerial;

    public string? SingleConnectedSerial => _startupPolicy.CurrentSerial;
    public bool PollingPaused
    {
        get => _pollingPaused;
        set => _pollingPaused = value;
    }
    public string? PreferredSerial
    {
        get => _preferredSerial;
        set => _preferredSerial = value;
    }
    public bool SupportsShellPanelControl { get; private set; }
    public bool AutoScreenOffEnabled
    {
        get => _autoScreenOffEnabled;
        set => _autoScreenOffEnabled = value;
    }

    public event Action<IReadOnlyList<PhoneMessage>, bool>? MessagesReceived;
    public event Action<string>? StatusChanged;
    public event Action<ScreenBannerState>? ScreenStateChanged;
    public event Action<string>? RecoveryNoticeRaised;

    public DeviceMonitorService(
        IAdbClient adb,
        PhysicalScreenService screenService,
        MessageSyncService messageSync)
    {
        _adb = adb;
        _screenService = screenService;
        _messageSync = messageSync;
    }

    public void Start()
    {
        if (_loopTask != null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public void NotifyUsbHotPlugEvent()
    {
        try
        {
            if (_wakeSignal.CurrentCount == 0)
            {
                _wakeSignal.Release();
            }
        }
        catch (SemaphoreFullException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void RequestFullSmsResync()
    {
        _messageSync.RequestFullSmsResync();
        StatusChanged?.Invoke("正在重新读取全部短信…");
        NotifyUsbHotPlugEvent();
    }

    public int? GetCachedSdkVersion(string serial)
    {
        lock (_lock)
        {
            return _sdkCache.TryGetValue(serial, out int api) ? api : null;
        }
    }

    public async Task RefreshPhysicalScreenAsync(string serial, CancellationToken ct = default)
    {
        long generation = Interlocked.Increment(ref _screenQueryGeneration);
        var reading = await _screenService.ReadFullStateAsync(serial, ct).ConfigureAwait(false);
        if (!string.Equals(serial, SingleConnectedSerial, StringComparison.Ordinal) ||
            generation != Volatile.Read(ref _screenQueryGeneration))
        {
            return;
        }

        ScreenStateChanged?.Invoke(new ScreenBannerState(
            serial,
            SupportsShellPanelControl,
            SupportsShellPanelControl,
            reading.FormatDisplayText()));
    }

    public async Task ChangePhysicalScreenAsync(string requestedSerial, bool on, CancellationToken ct = default)
    {
        string? current = SingleConnectedSerial;
        if (current == null || (requestedSerial.Length > 0 && !string.Equals(requestedSerial, current, StringComparison.Ordinal)))
        {
            throw new IOException("手机已断开或切换，请重新连接。");
        }

        await _screenService.SetAsync(current, on, ct).ConfigureAwait(false);
        await RefreshPhysicalScreenAsync(current, ct).ConfigureAwait(false);
    }

    public async Task<List<string>> StopAndRestoreAsync(CancellationToken ct = default)
    {
        if (_cts != null)
        {
            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (_loopTask != null)
        {
            try
            {
                await _loopTask.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        return await _screenService.RestoreAllAsync(ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_cts != null)
        {
            try { _cts.Cancel(); } catch (ObjectDisposedException) { }
            if (_loopTask != null)
            {
                try { await _loopTask.ConfigureAwait(false); } catch { }
            }

            _cts.Dispose();
            _cts = null;
        }

        await _screenService.DisposeAsync().ConfigureAwait(false);
        _wakeSignal.Dispose();
    }

    internal async Task RunSingleIterationAsync(CancellationToken ct)
    {
        var devices = await _adb.ListUsbDevicesAsync(ct).ConfigureAwait(false);
        PruneSdkCache(devices.UsbSerials);

        var states = new List<string>();
        bool recovered = true;
        try
        {
            await _screenService.RecoverConnectedAsync(devices.UsbSerials, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            recovered = false;
            states.Add("屏幕恢复待重试：" + e.Message);
        }

        string? preferred = _preferredSerial;
        string? activeSerial = null;
        if (devices.UsbSerials.Count == 1)
        {
            activeSerial = devices.UsbSerials[0];
        }
        else if (devices.UsbSerials.Count > 1)
        {
            activeSerial = !string.IsNullOrWhiteSpace(preferred) && devices.UsbSerials.Contains(preferred, StringComparer.Ordinal)
                ? preferred
                : devices.UsbSerials[0];
        }

        _startupPolicy.UpdateDevice(activeSerial);

        if (activeSerial == null)
        {
            SupportsShellPanelControl = false;
            string text = devices.HasUnauthorized
                ? "物理屏幕：待手机允许 USB 调试"
                : "物理屏幕：未连接";
            ScreenStateChanged?.Invoke(new ScreenBannerState(null, false, false, text));
        }
        else
        {
            await PollSingleDeviceScreenAsync(activeSerial, recovered, ct).ConfigureAwait(false);
        }

        var syncResult = await _messageSync.SyncDevicesAsync(
            devices.UsbSerials,
            progress => StatusChanged?.Invoke(progress),
            ct).ConfigureAwait(false);

        if (syncResult.RecoveryNotice != null)
        {
            RecoveryNoticeRaised?.Invoke(syncResult.RecoveryNotice);
        }

        if (syncResult.ImportedMessages.Count > 0)
        {
            MessagesReceived?.Invoke(syncResult.ImportedMessages, false);
        }

        if (syncResult.NewLiveMessages.Count > 0)
        {
            MessagesReceived?.Invoke(syncResult.NewLiveMessages, true);
        }

        states.AddRange(syncResult.DeviceStatuses);
        string statusText = states.Count > 0
            ? string.Join("\r\n", states)
            : devices.HasUnauthorized
                ? "请解锁手机，允许此电脑进行 USB 调试。"
                : "等待 USB 手机连接…断开后会自动重连。";
        StatusChanged?.Invoke(statusText);
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        try
        {
            var history = await _messageSync.LoadHistoryAsync(ct).ConfigureAwait(false);
            if (history.RepairError != null)
            {
                RecoveryNoticeRaised?.Invoke("消息尾部修复未完成：" + history.RepairError);
            }
            else if (history.QuarantinedTailPath != null)
            {
                RecoveryNoticeRaised?.Invoke("已隔离未写完的消息，后续消息可正常保存。残片位于保存目录。");
            }

            if (history.DamagedLineCount > 0)
            {
                RecoveryNoticeRaised?.Invoke($"{history.DamagedLineCount} 条历史记录损坏，未载入；原始内容保留在保存目录。");
            }

            MessagesReceived?.Invoke(history.Messages, false);

            while (!ct.IsCancellationRequested)
            {
                if (!_pollingPaused)
                {
                    try
                    {
                        await RunSingleIterationAsync(ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception e)
                    {
                        StatusChanged?.Invoke(e.Message);
                    }
                }

                try
                {
                    await _wakeSignal.WaitAsync(1500, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            StatusChanged?.Invoke("监控停止：" + e.Message);
        }
    }

    private async Task PollSingleDeviceScreenAsync(string serial, bool recovered, CancellationToken ct)
    {
        try
        {
            int api = await GetOrQuerySdkVersionAsync(serial, ct).ConfigureAwait(false);
            bool supported = api >= 35;
            SupportsShellPanelControl = supported;

            string? startupFailure = null;
            if (!ct.IsCancellationRequested && recovered && _startupPolicy.TryClaim(_autoScreenOffEnabled))
            {
                if (supported)
                {
                    try
                    {
                        await _screenService.SetAsync(serial, on: false, ct).ConfigureAwait(false);
                    }
                    catch (Exception) when (!ct.IsCancellationRequested)
                    {
                        startupFailure = "启动关屏失败，可手动重试";
                    }
                }
                else
                {
                    startupFailure = "系统不支持连接时自动关屏";
                }
            }

            long generation = Interlocked.Increment(ref _screenQueryGeneration);
            var reading = await _screenService.ReadFullStateAsync(serial, ct).ConfigureAwait(false);
            if (!string.Equals(serial, SingleConnectedSerial, StringComparison.Ordinal) ||
                generation != Volatile.Read(ref _screenQueryGeneration))
            {
                return;
            }

            string text = reading.FormatDisplayText();
            if (startupFailure != null)
            {
                text += " · " + startupFailure;
            }

            ScreenStateChanged?.Invoke(new ScreenBannerState(serial, supported, supported, text));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            ScreenStateChanged?.Invoke(new ScreenBannerState(serial, SupportsShellPanelControl, false, "屏幕状态：读取失败"));
        }
    }

    private async Task<int> GetOrQuerySdkVersionAsync(string serial, CancellationToken ct)
    {
        lock (_lock)
        {
            if (_sdkCache.TryGetValue(serial, out int cached))
            {
                return cached;
            }
        }

        string raw = (await _adb.ShellAsync(serial, "getprop ro.build.version.sdk", ct).ConfigureAwait(false)).Trim();
        int api = int.TryParse(raw, out int parsed) ? parsed : 0;
        if (api > 0)
        {
            lock (_lock)
            {
                _sdkCache[serial] = api;
            }
        }

        return api;
    }

    private void PruneSdkCache(IReadOnlyList<string> connectedSerials)
    {
        var connected = new HashSet<string>(connectedSerials, StringComparer.Ordinal);
        lock (_lock)
        {
            foreach (string key in _sdkCache.Keys.Where(k => !connected.Contains(k)).ToArray())
            {
                _sdkCache.Remove(key);
            }
        }
    }
}
