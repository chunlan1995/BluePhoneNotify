using System.Diagnostics;
using System.Globalization;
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
    private long _lastEndpointProbeTicks;
    private volatile string _serverHost = "127.0.0.1";
    private volatile int _serverPort = DefaultAdbPort;
    private volatile bool _useLibUsb;
    private volatile bool _preferSharedAdb = true;
    private volatile string? _matchedClientExePath;
    private volatile ActiveAdbEndpoint? _currentEndpoint;

    public string BundledExecutablePath => _resolveExecutable();
    public string ExecutablePath => _matchedClientExePath ?? _resolveExecutable();
    public ActiveAdbEndpoint? CurrentEndpoint => _currentEndpoint;

    public string ServerHost
    {
        get => _serverHost;
        set => _serverHost = string.IsNullOrWhiteSpace(value) ? "127.0.0.1" : value.Trim();
    }

    public int ServerPort
    {
        get => _serverPort;
        set => _serverPort = value is >= 1 and <= 65535 ? value : DefaultAdbPort;
    }

    public bool UseLibUsb
    {
        get => _useLibUsb;
        set => _useLibUsb = value;
    }

    public bool PreferSharedAdb
    {
        get => _preferSharedAdb;
        set => _preferSharedAdb = value;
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
                    _ = await AdbSmartSocketClient.TryQueryHostAsync(_serverHost, _serverPort, "host:reconnect-offline", 2500, ct)
                        .ConfigureAwait(false);
                    await Task.Delay(350, ct).ConfigureAwait(false);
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
        return new AdbDevicesResult(snapshot.AuthorizedPhoneSerials, snapshot.HasUnauthorized);
    }

    public Task<string> GetSingleUsbDeviceAsync(CancellationToken ct = default) =>
        ResolveTargetDeviceAsync(preferredSerial: null, ct);

    public async Task<ActiveAdbEndpoint> RefreshEndpointAsync(CancellationToken ct = default)
    {
        var ep = await AdbEndpointResolver.DiscoverOrSelectEndpointAsync(
            BundledExecutablePath,
            _serverHost,
            _serverPort,
            _preferSharedAdb,
            ct).ConfigureAwait(false);

        _currentEndpoint = ep;
        _serverHost = ep.Host;
        _serverPort = ep.Port;
        _matchedClientExePath = ep.ClientExecutablePath;
        Interlocked.Exchange(ref _lastEndpointProbeTicks, Environment.TickCount64);
        return ep;
    }

    internal async Task<ActiveAdbEndpoint> EnsureDaemonOrProxyReadyAsync(CancellationToken ct = default)
    {
        var ep = _currentEndpoint;
        long nowTicks = Environment.TickCount64;
        bool needsRefresh = ep == null ||
                            !ep.IsDaemonListening ||
                            (AdbEndpointResolver.IsLoopbackHost(ep.Host) && !IsLocalPortListening(ep.Port)) ||
                            nowTicks - Interlocked.Read(ref _lastEndpointProbeTicks) >= 3000;

        if (needsRefresh)
        {
            ep = await RefreshEndpointAsync(ct).ConfigureAwait(false);
        }

        if (!ep!.IsDaemonListening && AdbEndpointResolver.IsLoopbackHost(_serverHost))
        {
            var startAttempt = await StartDaemonDetachedAsync(ct).ConfigureAwait(false);
            if (!startAttempt.Success && _serverPort == DefaultAdbPort && !IsLocalPortListening(DefaultAdbPort))
            {
                _serverPort = FallbackIsolatedPort;
                _ = await StartDaemonDetachedAsync(ct).ConfigureAwait(false);
            }

            ep = await RefreshEndpointAsync(ct).ConfigureAwait(false);
        }

        return ep;
    }

    private async Task<string> QueryDevicesOutputWithDaemonRetryAsync(CancellationToken ct)
    {
        var ep = await EnsureDaemonOrProxyReadyAsync(ct).ConfigureAwait(false);
        long nowTicks = Environment.TickCount64;

        if (ep.IsDaemonListening)
        {
            var (ok, socketPayload) = await AdbSmartSocketClient.TryQueryDevicesListAsync(ep.Host, ep.Port, 2000, ct).ConfigureAwait(false);
            if (ok)
            {
                var socketParsed = AdbDeviceListParser.Parse(socketPayload);

                // NEVER auto-kill an external project's shared ADB daemon or user's Universal ADB Proxy Service!
                if (!ep.IsExternalSharedDaemon &&
                    !ep.IsCustomProxyDaemon &&
                    socketParsed.Entries.Count == 0 &&
                    !_useLibUsb &&
                    WindowsUsbProbe.CountPresentAdbInterfaces() > 0)
                {
                    long prev = Interlocked.Read(ref _lastWinUsbDaemonHealTicks);
                    if (nowTicks - prev >= 12000 && Interlocked.CompareExchange(ref _lastWinUsbDaemonHealTicks, nowTicks, prev) == prev)
                    {
                        try
                        {
                            _ = await AdbSmartSocketClient.TryQueryHostAsync(_serverHost, _serverPort, "host:kill", 2000, ct).ConfigureAwait(false);
                            await Task.Delay(250, ct).ConfigureAwait(false);
                            _ = await StartDaemonDetachedAsync(ct).ConfigureAwait(false);
                            await Task.Delay(450, ct).ConfigureAwait(false);
                            var (_, healedPayload) = await AdbSmartSocketClient.TryQueryDevicesListAsync(_serverHost, _serverPort, 2000, ct)
                                .ConfigureAwait(false);
                            return healedPayload;
                        }
                        catch (Exception) when (!ct.IsCancellationRequested)
                        {
                        }
                    }
                }

                return socketPayload;
            }
        }

        if (!AdbEndpointResolver.IsLoopbackHost(_serverHost))
        {
            throw new IOException($"无法连接到通用 ADB 服务 ({_serverHost}:{_serverPort})，请检查服务是否已启动。");
        }

        var raw = await ExecuteCoreAsync(["devices", "-l"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
        return raw.StandardOutput;
    }

    /// <summary>
    /// Starts the resident ADB server WITHOUT redirected stdout/stderr handles so the forked daemon never inherits
    /// open pipe handles from the parent client process on Windows.
    /// </summary>
    public async Task<(bool Success, int ExitCode)> StartDaemonDetachedAsync(CancellationToken ct = default)
    {
        if (!AdbEndpointResolver.IsLoopbackHost(_serverHost))
        {
            return (false, 1);
        }

        var info = new ProcessStartInfo(BundledExecutablePath)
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

    public async Task<string> RunForDeviceAsync(string serial, IReadOnlyList<string> args, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        if (args.Count == 0)
        {
            return "";
        }

        var ep = await EnsureDaemonOrProxyReadyAsync(ct).ConfigureAwait(false);
        string host = ep.Host;
        int port = ep.Port;
        string sub = args[0].ToLowerInvariant();

        switch (sub)
        {
            case "shell":
            {
                string cmd = string.Join(" ", args.Skip(1));
                string output = await AdbSmartSocketClient.RunShellAsync(host, port, serial, cmd, ct, timeout).ConfigureAwait(false);
                EnsureNoPermissionDenial(output);
                return output;
            }

            case "push":
            {
                var paths = args.Skip(1).Where(a => !a.StartsWith('-')).ToArray();
                if (paths.Length < 2)
                {
                    throw new IOException("ADB push 缺少源路径或目标路径。");
                }

                await AdbSmartSocketClient.SyncPushAsync(host, port, serial, paths[0], paths[1], unixMode: 420, ct).ConfigureAwait(false);
                return "";
            }

            case "pull":
            {
                var paths = args.Skip(1).Where(a => !a.StartsWith('-')).ToArray();
                if (paths.Length < 2)
                {
                    throw new IOException("ADB pull 缺少源路径或目标路径。");
                }

                await AdbSmartSocketClient.SyncPullAsync(host, port, serial, paths[0], paths[1], ct).ConfigureAwait(false);
                return "";
            }

            case "install":
            {
                bool replace = args.Skip(1).Contains("-r", StringComparer.OrdinalIgnoreCase);
                string? apkPath = args.Skip(1).LastOrDefault(a => !a.StartsWith('-'));
                if (string.IsNullOrWhiteSpace(apkPath))
                {
                    throw new IOException("ADB install 缺少 APK 文件路径。");
                }

                string installOut = await AdbSmartSocketClient.InstallApkAsync(host, port, serial, apkPath, replace, ct).ConfigureAwait(false);
                if (installOut.Contains("Failure [", StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException(installOut.Trim());
                }

                return installOut;
            }

            case "forward":
            {
                if (args.Contains("--remove", StringComparer.OrdinalIgnoreCase))
                {
                    string? rem = args.LastOrDefault(a => a.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase));
                    if (rem != null && int.TryParse(rem["tcp:".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int remPort))
                    {
                        LocalAdbForwardBridge.Shared.StopForward(remPort);
                    }

                    return "";
                }

                bool noRebind = args.Contains("--no-rebind", StringComparer.OrdinalIgnoreCase);
                var specs = args.Skip(1).Where(a => !a.StartsWith('-')).ToArray();
                if (specs.Length >= 2 && specs[0].StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
                {
                    int reqPort = int.TryParse(specs[0]["tcp:".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) ? p : 0;
                    int bound = LocalAdbForwardBridge.Shared.StartOrReplaceForward(host, port, serial, reqPort, specs[1], noRebind);
                    return reqPort == 0 ? bound.ToString(CultureInfo.InvariantCulture) : "";
                }

                break;
            }
        }

        var fullArgs = new string[args.Count + 2];
        fullArgs[0] = "-s";
        fullArgs[1] = serial;
        for (int i = 0; i < args.Count; i++)
        {
            fullArgs[i + 2] = args[i];
        }

        return await RunCheckedAsync(fullArgs, ct, timeout).ConfigureAwait(false);
    }

    public async Task<string> ShellAsync(string serial, string command, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        var ep = await EnsureDaemonOrProxyReadyAsync(ct).ConfigureAwait(false);
        string output = await AdbSmartSocketClient.RunShellAsync(ep.Host, ep.Port, serial, command, ct, timeout).ConfigureAwait(false);
        EnsureNoPermissionDenial(output);
        return output;
    }

    public async Task<AdbRawResult> RunRawForDeviceAsync(
        string serial,
        IReadOnlyList<string> args,
        CancellationToken ct = default,
        TimeSpan? timeout = null)
    {
        try
        {
            string output = await RunForDeviceAsync(serial, args, ct, timeout).ConfigureAwait(false);
            return new AdbRawResult(0, output, "");
        }
        catch (Exception ex) when (ex is IOException or FileNotFoundException)
        {
            return new AdbRawResult(1, "", ex.Message);
        }
    }

    public async Task ExecOutToStreamAsync(
        string serial,
        IReadOnlyList<string> commandArgs,
        Stream destination,
        CancellationToken ct = default,
        TimeSpan? timeout = null)
    {
        var ep = await EnsureDaemonOrProxyReadyAsync(ct).ConfigureAwait(false);
        await AdbSmartSocketClient.ExecOutToStreamAsync(ep.Host, ep.Port, serial, commandArgs, destination, ct, timeout)
            .ConfigureAwait(false);
    }

    public Process StartProcess(params string[] args)
    {
        var info = CreateStartInfo(args);
        return Process.Start(info) ?? throw new IOException("无法启动 ADB 进程。");
    }

    private static void EnsureNoPermissionDenial(string output)
    {
        if (output.Contains("SecurityException", StringComparison.Ordinal) ||
            output.Contains("Permission Denial", StringComparison.Ordinal) ||
            output.Contains("Permission denied", StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(output.Trim());
        }
    }

    private async Task<string> RunCheckedAsync(IReadOnlyList<string> args, CancellationToken ct, TimeSpan? timeout)
    {
        var raw = await ExecuteCoreAsync(args, ct, timeout).ConfigureAwait(false);
        if (raw.ExitCode != 0)
        {
            string detail = !string.IsNullOrWhiteSpace(raw.StandardError)
                ? raw.StandardError.Trim()
                : !string.IsNullOrWhiteSpace(raw.StandardOutput)
                    ? raw.StandardOutput.Trim()
                    : "手机拒绝读取或 USB 已断开";
            throw new IOException(detail);
        }

        EnsureNoPermissionDenial(raw.StandardOutput);
        return raw.StandardOutput;
    }

    private async Task<AdbRawResult> ExecuteCoreAsync(IReadOnlyList<string> args, CancellationToken ct, TimeSpan? timeout)
    {
        if (args.Count == 1 && string.Equals(args[0], "start-server", StringComparison.OrdinalIgnoreCase))
        {
            if (!AdbEndpointResolver.IsLoopbackHost(_serverHost))
            {
                var epRemote = await RefreshEndpointAsync(ct).ConfigureAwait(false);
                return new AdbRawResult(epRemote.IsDaemonListening ? 0 : 1, "", epRemote.IsDaemonListening ? "" : $"无法连接远程 ADB 服务 {_serverHost}:{_serverPort}");
            }

            var started = await StartDaemonDetachedAsync(ct).ConfigureAwait(false);
            return new AdbRawResult(
                started.Success ? 0 : (started.ExitCode != 0 ? started.ExitCode : 1),
                started.Success ? "* daemon started successfully\n" : "",
                started.Success ? "" : $"cannot bind or start daemon on tcp:{_serverPort}");
        }

        if (args.Count == 1 && string.Equals(args[0], "kill-server", StringComparison.OrdinalIgnoreCase))
        {
            // Never kill an external non-adb Universal ADB Proxy Service!
            if (_currentEndpoint?.IsCustomProxyDaemon == true)
            {
                return new AdbRawResult(0, "", "");
            }
        }

        if (args.Count >= 1 && string.Equals(args[0], "devices", StringComparison.OrdinalIgnoreCase))
        {
            var ep = await EnsureDaemonOrProxyReadyAsync(ct).ConfigureAwait(false);
            if (ep.IsDaemonListening)
            {
                var (ok, payload) = await AdbSmartSocketClient.TryQueryDevicesListAsync(ep.Host, ep.Port, 2000, ct).ConfigureAwait(false);
                if (ok)
                {
                    return new AdbRawResult(0, "List of devices attached\n" + payload + "\n", "");
                }
            }
        }

        if (args.Count >= 1 && string.Equals(args[0], "reconnect", StringComparison.OrdinalIgnoreCase))
        {
            string svc = args.Count >= 2 && string.Equals(args[1], "offline", StringComparison.OrdinalIgnoreCase)
                ? "host:reconnect-offline"
                : "host:reconnect-offline";
            var (ok, payload) = await AdbSmartSocketClient.TryQueryHostAsync(_serverHost, _serverPort, svc, 2500, ct).ConfigureAwait(false);
            return new AdbRawResult(ok ? 0 : 1, payload, "");
        }

        bool isVersionProbe = args.Count == 1 && string.Equals(args[0], "version", StringComparison.OrdinalIgnoreCase);
        if (!isVersionProbe &&
            args.Count > 0 &&
            !string.Equals(args[0], "kill-server", StringComparison.OrdinalIgnoreCase))
        {
            _ = await EnsureDaemonOrProxyReadyAsync(ct).ConfigureAwait(false);
        }

        var info = CreateStartInfo(args, forceBundledBinary: isVersionProbe);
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
            await KillSafelyAsync(process, entireTree: false).ConfigureAwait(false);
            if (!ct.IsCancellationRequested)
            {
                throw new IOException("ADB 响应超时，正在重试。");
            }

            throw;
        }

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
        info.Environment["ANDROID_ADB_SERVER_PORT"] = _serverPort.ToString(CultureInfo.InvariantCulture);
        if (!AdbEndpointResolver.IsLoopbackHost(_serverHost))
        {
            info.Environment["ANDROID_ADB_SERVER_ADDRESS"] = _serverHost;
        }
        else
        {
            info.Environment.Remove("ANDROID_ADB_SERVER_ADDRESS");
        }

        info.Environment.Remove("ADB_SERVER_SOCKET");
        info.Environment.Remove("ANDROID_SERIAL");
    }

    private ProcessStartInfo CreateStartInfo(IReadOnlyList<string> args, bool forceBundledBinary = false)
    {
        bool useSelfShim = !forceBundledBinary &&
                           (_currentEndpoint?.IsCustomProxyDaemon == true || !AdbEndpointResolver.IsLoopbackHost(_serverHost)) &&
                           !string.IsNullOrWhiteSpace(Environment.ProcessPath) &&
                           File.Exists(Environment.ProcessPath);

        string binary = forceBundledBinary
            ? BundledExecutablePath
            : (useSelfShim ? Environment.ProcessPath! : ExecutablePath);

        var info = new ProcessStartInfo(binary)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        ApplyCleanAdbEnvironment(info);

        if (useSelfShim)
        {
            info.Environment[AdbCliShim.ShimEnableEnv] = "1";
            info.Environment[AdbCliShim.ShimHostEnv] = _serverHost;
            info.Environment[AdbCliShim.ShimPortEnv] = _serverPort.ToString(CultureInfo.InvariantCulture);
            info.Environment[AdbCliShim.ShimBridgePortEnv] = LocalAdbForwardBridge.Shared.EnsureControlServerStarted().ToString(CultureInfo.InvariantCulture);
        }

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
