using System.Diagnostics;
using System.Net.NetworkInformation;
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
        // Pre-start the resident ADB daemon WITHOUT redirected stdout/stderr pipes whenever the port is not yet listening!
        // Otherwise, if 'adb devices -l' auto-spawns 'adb fork-server' while stdout/stderr are redirected, the long-lived
        // child daemon inherits the open pipe write handles on Windows and causes ReadToEndAsync() to block!
        if (!IsLocalPortListening(_serverPort))
        {
            var startAttempt = await StartDaemonDetachedAsync(ct).ConfigureAwait(false);
            if (!startAttempt.Success && _serverPort == DefaultAdbPort)
            {
                _serverPort = FallbackIsolatedPort;
                _ = await StartDaemonDetachedAsync(ct).ConfigureAwait(false);
            }
        }

        var raw = await ExecuteCoreAsync(["devices", "-l"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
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

            _ = await StartDaemonDetachedAsync(ct).ConfigureAwait(false);
            var hopped = await ExecuteCoreAsync(["devices", "-l"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
            if (hopped.ExitCode == 0)
            {
                raw = hopped;
                combined = hopped.StandardOutput;
            }
        }

        // 2. If bundled adb just restarted an external adb server, USB transport takes ~350ms to re-enumerate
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
            _ = await StartDaemonDetachedAsync(ct).ConfigureAwait(false);
            return await RunAsync(["devices", "-l"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
        }

        // 3. CRITICAL WIN11 SELF-HEAL: If adb returned 0 devices, yet Windows SetupAPI sees >= 1 live Android WinUSB ADB
        //    interface plugged in right now, a pre-existing resident adb daemon was started with broken ADB_LIBUSB=1
        //    (platform-tools 36/37 default) or hung USB transport -> restart daemon detached with ADB_LIBUSB=0!
        if (parsed.Entries.Count == 0 && !_useLibUsb && WindowsUsbProbe.CountPresentAdbInterfaces() > 0)
        {
            long now = Environment.TickCount64;
            long prev = Interlocked.Read(ref _lastWinUsbDaemonHealTicks);
            if (now - prev >= 10000 && Interlocked.CompareExchange(ref _lastWinUsbDaemonHealTicks, now, prev) == prev)
            {
                try
                {
                    await ExecuteCoreAsync(["kill-server"], ct, TimeSpan.FromSeconds(4)).ConfigureAwait(false);
                    await Task.Delay(250, ct).ConfigureAwait(false);
                    _ = await StartDaemonDetachedAsync(ct).ConfigureAwait(false);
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

    /// <summary>
    /// Starts the resident ADB server WITHOUT redirected stdout/stderr handles so the forked daemon never inherits
    /// open pipe handles from the parent client process on Windows.
    /// </summary>
    public async Task<(bool Success, int ExitCode)> StartDaemonDetachedAsync(CancellationToken ct = default)
    {
        var info = new ProcessStartInfo(ExecutablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = false,
            RedirectStandardError = false
        };
        ApplyCleanAdbEnvironment(info);
        info.ArgumentList.Add("start-server");

        using var process = Process.Start(info) ?? throw new IOException("无法启动 ADB 守护进程。");
        using var linked = CreateTimeoutCts(ct, TimeSpan.FromSeconds(7));
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await KillSafelyAsync(process, entireTree: false).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            return (IsLocalPortListening(_serverPort), -1);
        }

        // Wait briefly if daemon just bound its TCP listener
        for (int i = 0; i < 8 && !IsLocalPortListening(_serverPort); i++)
        {
            await Task.Delay(60, ct).ConfigureAwait(false);
        }

        return (process.ExitCode == 0 && IsLocalPortListening(_serverPort), process.ExitCode);
    }

    public static bool IsLocalPortListening(int port)
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties()
                .GetActiveTcpListeners()
                .Any(ep => ep.Port == port);
        }
        catch
        {
            return false;
        }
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
        // Route explicit "start-server" through pipe-free detached launcher so fork-server never inherits pipe handles!
        if (args.Count == 1 && string.Equals(args[0], "start-server", StringComparison.OrdinalIgnoreCase))
        {
            var started = await StartDaemonDetachedAsync(ct).ConfigureAwait(false);
            return new AdbRawResult(
                started.Success ? 0 : (started.ExitCode != 0 ? started.ExitCode : 1),
                started.Success ? "* daemon started successfully\n" : "",
                started.Success ? "" : $"cannot bind or start daemon on tcp:{_serverPort}");
        }

        // Also pre-start daemon detached before ANY daemon-backed command (devices/shell/push/forward/reconnect)
        // when port is not listening yet, so client commands NEVER auto-fork a daemon that inherits redirected pipes!
        if (args.Count > 0 &&
            !string.Equals(args[0], "kill-server", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(args[0], "version", StringComparison.OrdinalIgnoreCase) &&
            !IsLocalPortListening(_serverPort))
        {
            _ = await StartDaemonDetachedAsync(ct).ConfigureAwait(false);
        }

        var info = CreateStartInfo(args);
        using var process = Process.Start(info) ?? throw new IOException("无法启动 ADB 进程。");

        var stdoutBuilder = new StringBuilder();
        var stderrBuilder = new StringBuilder();
        var stdoutTask = PumpStreamAsync(process.StandardOutput, stdoutBuilder);
        var stderrTask = PumpStreamAsync(process.StandardError, stderrBuilder);

        using var linked = CreateTimeoutCts(ct, timeout ?? DefaultTimeout);
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Kill ONLY the timed-out client process, NEVER entireProcessTree (which would kill a forked adb daemon!)
            await KillSafelyAsync(process, entireTree: false).ConfigureAwait(false);
            if (!ct.IsCancellationRequested)
            {
                throw new IOException("ADB 响应超时，正在重试。");
            }

            throw;
        }

        // Bound post-exit pipe drain to 250ms so an inherited child daemon handle can NEVER hang the caller!
        _ = await Task.WhenAny(Task.WhenAll(stdoutTask, stderrTask), Task.Delay(250)).ConfigureAwait(false);

        string stdout;
        string stderr;
        lock (stdoutBuilder) { stdout = stdoutBuilder.ToString(); }
        lock (stderrBuilder) { stderr = stderrBuilder.ToString(); }
        return new AdbRawResult(process.ExitCode, stdout, stderr);
    }

    private static async Task PumpStreamAsync(StreamReader reader, StringBuilder target)
    {
        char[] buf = new char[2048];
        try
        {
            while (true)
            {
                int read = await reader.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                lock (target)
                {
                    target.Append(buf, 0, read);
                }
            }
        }
        catch
        {
        }
    }

    private void ApplyCleanAdbEnvironment(ProcessStartInfo info)
    {
        info.Environment["ADB_LIBUSB"] = _useLibUsb ? "1" : "0";
        info.Environment["ANDROID_ADB_SERVER_PORT"] = _serverPort.ToString();
        info.Environment.Remove("ADB_SERVER_SOCKET");
        info.Environment.Remove("ANDROID_ADB_SERVER_ADDRESS");
        info.Environment.Remove("ANDROID_SERIAL");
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

        ApplyCleanAdbEnvironment(info);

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

    private static async Task KillSafelyAsync(Process process, bool entireTree = false)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: entireTree);
            }

            await process.WaitForExitAsync().ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
        }
    }
}
