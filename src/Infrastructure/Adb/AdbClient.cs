using System.Diagnostics;
using System.Text;
using PhoneNotify.Domain.Parsers;

namespace PhoneNotify.Infrastructure.Adb;

internal sealed class AdbClient : IAdbClient
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly Func<string> _resolveExecutable;
    private long _lastOfflineReconnectTicks;

    public string ExecutablePath => _resolveExecutable();

    public AdbClient(string executablePath)
        : this(() => executablePath)
    {
    }

    public AdbClient(Func<string> resolveExecutable)
    {
        _resolveExecutable = resolveExecutable;
    }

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

        // If bundled adb just killed a mismatched external adb server on port 5037, USB transport takes ~350ms to re-enumerate
        if (combined.Contains("daemon started successfully", StringComparison.OrdinalIgnoreCase) &&
            AdbDeviceListParser.Parse(raw.StandardOutput).Entries.Count == 0)
        {
            await Task.Delay(400, ct).ConfigureAwait(false);
            var second = await ExecuteCoreAsync(["devices", "-l"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
            if (second.ExitCode == 0)
            {
                return second.StandardOutput;
            }
        }

        if (raw.ExitCode != 0)
        {
            // Attempt starting adb daemon once cleanly if daemon startup raced
            await ExecuteCoreAsync(["start-server"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
            return await RunAsync(["devices", "-l"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
        }

        return raw.StandardOutput;
    }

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
