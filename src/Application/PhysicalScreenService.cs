using PhoneNotify.Domain;
using PhoneNotify.Domain.Parsers;
using PhoneNotify.Infrastructure.Adb;
using PhoneNotify.Infrastructure.Scrcpy;
using PhoneNotify.Infrastructure.Storage;

namespace PhoneNotify.Application;

internal sealed record PhysicalScreenReading(PanelPowerState PanelState, string Wakefulness)
{
    public string FormatDisplayText() =>
        $"物理屏幕：{PanelState.ToDisplayText()} · {SurfaceFlingerParser.FormatWakefulness(Wakefulness)}";
}

internal sealed class StartupScreenPolicy
{
    private readonly object _lock = new();
    private string? _serial;
    private bool _applied;

    public string? CurrentSerial
    {
        get { lock (_lock) return _serial; }
    }

    public void UpdateDevice(string? singleSerial)
    {
        lock (_lock)
        {
            if (!string.Equals(_serial, singleSerial, StringComparison.Ordinal))
            {
                _serial = singleSerial;
                _applied = false;
            }
        }
    }

    public bool TryClaim(bool autoOffEnabled)
    {
        lock (_lock)
        {
            if (!autoOffEnabled || _serial == null || _applied)
            {
                return false;
            }

            _applied = true;
            return true;
        }
    }
}

internal sealed class PhysicalScreenService : IAsyncDisposable
{
    private readonly IAdbClient _adb;
    private readonly ControlChannelHub _channels;
    private readonly ScreenJournalStore _journal;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private Dictionary<string, bool> _pending = new(StringComparer.Ordinal);
    private bool _loaded;
    private bool _stopping;
    private bool _disposed;

    public PhysicalScreenService(IAdbClient adb, ControlChannelHub channels, ScreenJournalStore journal)
    {
        _adb = adb;
        _channels = channels;
        _journal = journal;
    }

    public async Task<PanelPowerState> ReadPanelStateAsync(string serial, CancellationToken ct = default)
    {
        string dump = await _adb.ShellAsync(serial, "dumpsys SurfaceFlinger --displays", ct).ConfigureAwait(false);
        return SurfaceFlingerParser.ParsePanelState(dump);
    }

    public async Task<PhysicalScreenReading> ReadFullStateAsync(string serial, CancellationToken ct = default)
    {
        var panel = await ReadPanelStateAsync(serial, ct).ConfigureAwait(false);
        string powerDump = await _adb.ShellAsync(serial, "dumpsys power", ct).ConfigureAwait(false);
        string wakefulness = SurfaceFlingerParser.ParseWakefulness(powerDump);
        return new PhysicalScreenReading(panel, wakefulness);
    }

    public async Task SetAsync(string serial, bool on, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_stopping || _disposed)
            {
                throw new IOException("正在退出，屏幕控制已停止。");
            }

            EnsureLoaded();

            if (on)
            {
                await RunCheckedShellAsync(serial, "input keyevent KEYCODE_WAKEUP", ct).ConfigureAwait(false);
                await RestoreCoreAsync(serial, ct).ConfigureAwait(false);
                return;
            }

            if (_pending.GetValueOrDefault(serial))
            {
                await RestoreCoreAsync(serial, ct).ConfigureAwait(false);
            }

            var currentState = await ReadPanelStateAsync(serial, ct).ConfigureAwait(false);
            if (!_pending.ContainsKey(serial) && currentState == PanelPowerState.Off)
            {
                return;
            }

            if (currentState == PanelPowerState.Unknown)
            {
                throw new IOException("无法读取物理面板状态，未执行关屏。");
            }

            _pending[serial] = false;
            _journal.Save(_pending);
            await SendPowerAndConfirmAsync(serial, on: false, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RecoverConnectedAsync(IReadOnlyCollection<string> connectedSerials, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_stopping || _disposed)
            {
                return;
            }

            EnsureLoaded();
            var devices = new HashSet<string>(connectedSerials, StringComparer.Ordinal);
            await _channels.PruneDisconnectedAsync(devices).ConfigureAwait(false);

            foreach (string serial in _pending.Keys.ToArray())
            {
                if (!devices.Contains(serial))
                {
                    continue;
                }

                if (await _channels.HasActiveLeaseAsync(serial, ScrcpyChannelRole.PhysicalScreen).ConfigureAwait(false))
                {
                    continue;
                }

                await RestoreCoreAsync(serial, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<List<string>> RestoreAllAsync(CancellationToken ct = default)
    {
        _stopping = true;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureLoaded();
            var failures = new List<string>();

            foreach (string serial in _pending.Keys.ToArray())
            {
                try
                {
                    await RestoreCoreAsync(serial, ct).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    failures.Add($"{serial}：{e.Message}");
                }
            }

            try
            {
                await _channels.ReleaseAllForRoleAsync(ScrcpyChannelRole.PhysicalScreen).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                failures.Add(e.Message);
            }

            return failures;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stopping = true;
        await _channels.ReleaseAllForRoleAsync(ScrcpyChannelRole.PhysicalScreen).ConfigureAwait(false);
        _gate.Dispose();
    }

    private void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        _pending = _journal.Load();
        _loaded = true;
    }

    private async Task RunCheckedShellAsync(string serial, string command, CancellationToken ct)
    {
        string result = await _adb.ShellAsync(serial, command, ct).ConfigureAwait(false);
        if (result.Contains("Unknown", StringComparison.Ordinal) ||
            result.Contains("Error", StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(result.Trim());
        }
    }

    private async Task SendPowerAndConfirmAsync(string serial, bool on, CancellationToken ct)
    {
        var channel = await _channels
            .AcquireAsync(serial, ScrcpyChannelRole.PhysicalScreen, stayAwake: false, ct)
            .ConfigureAwait(false);

        await channel.SetDisplayPowerAsync(on, ct).ConfigureAwait(false);

        var expected = on ? PanelPowerState.On : PanelPowerState.Off;
        for (int attempt = 0; attempt < 12; attempt++)
        {
            if (await ReadPanelStateAsync(serial, ct).ConfigureAwait(false) == expected)
            {
                return;
            }

            await Task.Delay(100, ct).ConfigureAwait(false);
        }

        throw new IOException($"手机未确认物理{(on ? "亮屏" : "关屏")}，已保留恢复记录。");
    }

    private async Task RestoreCoreAsync(string serial, CancellationToken ct)
    {
        bool legacyOverride = _pending.GetValueOrDefault(serial);
        if (legacyOverride)
        {
            await RunCheckedShellAsync(serial, "cmd display power-reset 0", ct).ConfigureAwait(false);
        }

        string powerDump = await _adb.ShellAsync(serial, "dumpsys power", ct).ConfigureAwait(false);
        string wakefulness = SurfaceFlingerParser.ParseWakefulness(powerDump);

        if (wakefulness == "Awake")
        {
            if (legacyOverride)
            {
                string displayDump = await _adb.ShellAsync(serial, "dumpsys display", ct).ConfigureAwait(false);
                if (!SurfaceFlingerParser.IsInternalLogicalDisplayOn(displayDump))
                {
                    throw new IOException("旧版系统显示关屏尚未恢复，已保留恢复记录。");
                }
            }

            await SendPowerAndConfirmAsync(serial, on: true, ct).ConfigureAwait(false);
        }
        else if (!SurfaceFlingerParser.IsSleepingWakefulness(wakefulness))
        {
            throw new IOException("无法确认系统唤醒状态，已保留恢复记录。");
        }

        if (_pending.Remove(serial, out bool oldValue))
        {
            try
            {
                _journal.Save(_pending);
            }
            catch
            {
                _pending[serial] = oldValue;
                throw;
            }
        }

        await _channels.ReleaseAsync(serial, ScrcpyChannelRole.PhysicalScreen).ConfigureAwait(false);
    }
}
