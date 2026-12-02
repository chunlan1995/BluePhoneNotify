using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace PhoneNotify.Infrastructure.Adb;

internal sealed partial class AdbClient : IAdbClient
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly Func<string> _resolveExecutable;

    [GeneratedRegex(@"^(\S+)\s+device(?:\s+.*)?$", RegexOptions.Multiline)]
    private static partial Regex DeviceLineRegex();

    public string ExecutablePath => _resolveExecutable();

    public AdbClient(string executablePath)
        : this(() => executablePath)
    {
    }

    public AdbClient(Func<string> resolveExecutable)
    {
        _resolveExecutable = resolveExecutable;
    }

    public async Task<AdbDevicesResult> ListUsbDevicesAsync(CancellationToken ct = default)
    {
        string output = await RunAsync(["devices", "-l"], ct).ConfigureAwait(false);
        var serials = DeviceLineRegex()
            .Matches(output)
            .Select(m => m.Groups[1].Value)
            .Where(s => !s.StartsWith("emulator-", StringComparison.Ordinal) && !s.Contains(':'))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        bool unauthorized = output.Contains("unauthorized", StringComparison.OrdinalIgnoreCase);
        return new AdbDevicesResult(serials, unauthorized);
    }

    public async Task<string> GetSingleUsbDeviceAsync(CancellationToken ct = default)
    {
        var result = await ListUsbDevicesAsync(ct).ConfigureAwait(false);
        if (result.UsbSerials.Count != 1)
        {
            throw new IOException("请只连接一台已授权的 USB 手机。");
        }

        return result.UsbSerials[0];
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
