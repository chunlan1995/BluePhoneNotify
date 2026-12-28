using System.Diagnostics;
using System.Text;
using PhoneNotify.Domain.Parsers;
using PhoneNotify.Infrastructure.Native;

namespace PhoneNotify.Infrastructure.Adb;

internal sealed class AdbClient : IAdbClient
{
    public const int DefaultAdbPort = 5037;
    public const int FallbackIsolatedPort = 15037;
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly Func<string> _resolveExecutable;
    private long _lastOfflineReconnectTicks;
    private long _lastWinUsbDaemonHealTicks;
    private volatile int _serverPort = DefaultAdbPort;
    private volatile bool _useLibUsb;

    public string ExecutablePath => _resolveExecutable();

    public int ServerPort
    {
        get => _serverPort;
        set => _serverPort = value is >= 1024 and <= 65535 ? value : DefaultAdbPort;
    }

    public bool UseLibUsb
    {
        get => _useLibUsb;
        set => _useLibUsb = value;
    }

    public AdbClient(string executablePath)
        : this(() => executablePath)
    {
    }

    public AdbClient(Func<string> resolveExecutable)
    {
        _resolveExecutable = resolveExecutable;
    }

    public Task<AdbRawResult> RunRawAsync(IReadOnlyList<string> args, CancellationToken ct = default, TimeSpan? timeout = null) =>
        ExecuteCoreAsync(args, ct, timeout);

    public async Task<AdbDevicesSnapshot> ScanDevicesAsync(bool recoverOffline = false, CancellationToken ct = default)
    {
        string output = await QueryDevicesOutputWithDaemonRetryAsync(ct).ConfigureAwait(false);
        var snapshot = AdbDeviceListParser.Parse(output);

        if (recoverOffline && snapshot.HasOffline)
        {
            long now = Environment.TickCount64;
            long prev = Interlocked.Read(ref _lastOfflineReconnectTicks);
            if (now - prev >= 3500 && Interlocked.CompareExchange(ref _lastOfflineReconnectTicks, now, prev) == prev)
            {
                try
                {
                    await ExecuteCoreAsync(["reconnect", "offline"], ct, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    await Task.Delay(450, ct).ConfigureAwait(false);
                    output = await QueryDevicesOutputWithDaemonRetryAsync(ct).ConfigureAwait(false);
                    snapshot = AdbDeviceListParser.Parse(output);
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                }
            }
        }

        return snapshot;
    }

    public async Task<string> ResolveTargetDeviceAsync(string? preferredSerial = null, CancellationToken ct = default)
    {
        var snapshot = await ScanDevicesAsync(recoverOffline: true, ct).ConfigureAwait(false);
        var target = snapshot.PickBestTarget(preferredSerial);
        if (target != null)
        {
            return target.Serial;
        }

        throw new IOException(snapshot.DescribeWhyNoReadyDevice(preferredSerial));
    }

    public async Task<AdbDevicesResult> ListUsbDevicesAsync(CancellationToken ct = default)
    {
        var snapshot = await ScanDevicesAsync(recoverOffline: false, ct).ConfigureAwait(false);
        return new AdbDevicesResult(snapshot.AuthorizedUsbSerials, snapshot.HasUnauthorized);
    }

    public Task<string> GetSingleUsbDeviceAsync(CancellationToken ct = default) =>
        ResolveTargetDeviceAsync(preferredSerial: null, ct);

    private async Task<string> QueryDevicesOutputWithDaemonRetryAsync(CancellationToken ct)
    {
        var raw = await ExecuteCoreAsync(["devices", "-l"], ct, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        string combined = string.IsNullOrWhiteSpace(raw.StandardError)
            ? raw.StandardOutput
            : raw.StandardOutput + "\n" + raw.StandardError;

        // 1. If current ADB port (e.g. 5037) is blocked by firewall, WinNAT excluded range, or third-party conflict,
        //    automatically hop to isolated conflict-free port 15037!
        if (raw.ExitCode != 0 && IsPortBindOrDaemonConnectFailure(combined))
        {
            if (_serverPort == DefaultAdbPort)
            {
                _serverPort = FallbackIsolatedPort;
            }

            await ExecuteCoreAsync(["start-server"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
            var hopped = await ExecuteCoreAsync(["devices", "-l"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
            if (hopped.ExitCode == 0)
            {
                raw = hopped;
                combined = hopped.StandardOutput;
            }
        }

        // 2. If bundled adb just killed a mismatched external adb server, USB transport takes ~350ms to re-enumerate
        var parsed = AdbDeviceListParser.Parse(raw.StandardOutput);
        if (combined.Contains("daemon started successfully", StringComparison.OrdinalIgnoreCase) &&
            parsed.Entries.Count == 0)
        {
            await Task.Delay(450, ct).ConfigureAwait(false);
            var second = await ExecuteCoreAsync(["devices", "-l"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
            if (second.ExitCode == 0)
            {
                raw = second;
                parsed = AdbDeviceListParser.Parse(raw.StandardOutput);
            }
        }

        if (raw.ExitCode != 0)
        {
            await ExecuteCoreAsync(["start-server"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
            return await RunAsync(["devices", "-l"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
        }

        // 3. CRITICAL WIN11 SELF-HEAL: If adb returned 0 devices, yet Windows SetupAPI sees >= 1 live Android WinUSB ADB
        //    interface plugged in right now, a pre-existing resident adb daemon was almost certainly started with broken
        //    ADB_LIBUSB=1 (platform-tools 36/37 default) or hung USB transport -> restart daemon once with ADB_LIBUSB=0!
        if (parsed.Entries.Count == 0 && WindowsUsbProbe.CountPresentAdbInterfaces() > 0)
        {
            long now = Environment.TickCount64;
            long prev = Interlocked.Read(ref _lastWinUsbDaemonHealTicks);
            if (now - prev >= 10000 && Interlocked.CompareExchange(ref _lastWinUsbDaemonHealTicks, now, prev) == prev)
            {
                try
                {
                    await ExecuteCoreAsync(["kill-server"], ct, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    await Task.Delay(250, ct).ConfigureAwait(false);
                    await ExecuteCoreAsync(["start-server"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
                    await Task.Delay(450, ct).ConfigureAwait(false);
                    var healed = await ExecuteCoreAsync(["devices", "-l"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
                    if (healed.ExitCode == 0)
                    {
                        return healed.StandardOutput;
                    }
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                }
            }
        }

        return raw.StandardOutput;
    }

    internal static bool IsPortBindOrDaemonConnectFailure(string output) =>
        output.Contains("cannot bind", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("10013", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("10048", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("Address already in use", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("cannot connect to daemon", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("failed to start daemon", StringComparison.OrdinalIgnoreCase);

    public Task<string> RunAsync(IReadOnlyList<string> args, CancellationToken ct = default, TimeSpan? timeout = null) =>
        RunCheckedAsync(args, ct, timeout);

    public Task<string> RunForDeviceAsync(string serial, IReadOnlyList<string> args, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        var fullArgs = new string[args.Count + 2];
        fullArgs[0] = "-s";
        fullArgs[1] = serial;
        for (int i = 0; i < args.Count; i++)
        {
            fullArgs[i + 2] = args[i];
        }

        return RunCheckedAsync(fullArgs, ct, timeout);
    }

    public Task<string> ShellAsync(string serial, string command, CancellationToken ct = default, TimeSpan? timeout = null) =>
        RunForDeviceAsync(serial, ["shell", command], ct, timeout);

    public async Task<AdbRawResult> RunRawForDeviceAsync(
        string serial,
        IReadOnlyList<string> args,
        CancellationToken ct = default,
        TimeSpan? timeout = null)
    {
        var fullArgs = new string[args.Count + 2];
        fullArgs[0] = "-s";
        fullArgs[1] = serial;
        for (int i = 0; i < args.Count; i++)
        {
            fullArgs[i + 2] = args[i];
        }

        return await ExecuteCoreAsync(fullArgs, ct, timeout).ConfigureAwait(false);
    }

    public async Task ExecOutToStreamAsync(
        string serial,
        IReadOnlyList<string> commandArgs,
        Stream destination,
        CancellationToken ct = default,
        TimeSpan? timeout = null)
    {
        var info = CreateStartInfo(["-s", serial, "exec-out", .. commandArgs]);
        using var process = Process.Start(info) ?? throw new IOException("无法启动 ADB 进程。");
        var stderrTask = process.StandardError.ReadToEndAsync();

        using var linked = CreateTimeoutCts(ct, timeout ?? TimeSpan.FromSeconds(30));
        try
        {
            await process.StandardOutput.BaseStream.CopyToAsync(destination, linked.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await KillSafelyAsync(process).ConfigureAwait(false);
            if (!ct.IsCancellationRequested)
            {
                throw new IOException("ADB 读取画面超时，正在重试。");
            }

            throw;
        }

        string error = await stderrTask.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new IOException(string.IsNullOrWhiteSpace(error) ? "ADB 执行失败。" : error.Trim());
        }
    }

    public Process StartProcess(params string[] args)
    {
        var info = CreateStartInfo(args);
        return Process.Start(info) ?? throw new IOException("无法启动 ADB 进程。");
    }

    private async Task<string> RunCheckedAsync(IReadOnlyList<string> args, CancellationToken ct, TimeSpan? timeout)
    {
        var raw = await ExecuteCoreAsync(args, ct, timeout).ConfigureAwait(false);
        if (raw.ExitCode != 0 ||
            raw.StandardOutput.Contains("SecurityException", StringComparison.Ordinal) ||
            raw.StandardOutput.Contains("Permission Denial", StringComparison.Ordinal) ||
            raw.StandardOutput.Contains("Permission denied", StringComparison.OrdinalIgnoreCase))
        {
            string detail = !string.IsNullOrWhiteSpace(raw.StandardError)
                ? raw.StandardError.Trim()
                : !string.IsNullOrWhiteSpace(raw.StandardOutput)
                    ? raw.StandardOutput.Trim()
                    : "手机拒绝读取或 USB 已断开";
            throw new IOException(detail);
        }

        return raw.StandardOutput;
    }

    private async Task<AdbRawResult> ExecuteCoreAsync(IReadOnlyList<string> args, CancellationToken ct, TimeSpan? timeout)
    {
        var info = CreateStartInfo(args);
        using var process = Process.Start(info) ?? throw new IOException("无法启动 ADB 进程。");

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        using var linked = CreateTimeoutCts(ct, timeout ?? DefaultTimeout);
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await KillSafelyAsync(process).ConfigureAwait(false);
            if (!ct.IsCancellationRequested)
            {
                throw new IOException("ADB 超时，正在重试。");
            }

            throw;
        }

        string stdout = await stdoutTask.ConfigureAwait(false);
        string stderr = await stderrTask.ConfigureAwait(false);
        return new AdbRawResult(process.ExitCode, stdout, stderr);
    }

    private ProcessStartInfo CreateStartInfo(IReadOnlyList<string> args)
    {
        var info = new ProcessStartInfo(ExecutablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        // Enforce deterministic ADB USB backend (WinUSB ADB_LIBUSB=0 by default) & clean port, stripping poisoned global vars
        info.Environment["ADB_LIBUSB"] = _useLibUsb ? "1" : "0";
        info.Environment["ANDROID_ADB_SERVER_PORT"] = _serverPort.ToString();
        info.Environment.Remove("ADB_SERVER_SOCKET");
        info.Environment.Remove("ANDROID_ADB_SERVER_ADDRESS");
        info.Environment.Remove("ANDROID_SERIAL");

        foreach (string arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        return info;
    }

    private static CancellationTokenSource CreateTimeoutCts(CancellationToken ct, TimeSpan timeout)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout);
        return linked;
    }

    private static async Task KillSafelyAsync(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            await process.WaitForExitAsync().ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
        }
    }
}
