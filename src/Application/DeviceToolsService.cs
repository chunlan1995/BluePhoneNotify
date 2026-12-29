using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using PhoneNotify.Domain;
using PhoneNotify.Domain.Parsers;
using PhoneNotify.Infrastructure.Adb;
using PhoneNotify.Infrastructure.Runtime;

namespace PhoneNotify.Application;

internal sealed class PhoneRecordingSession : IAsyncDisposable
{
    private readonly IAdbClient _adb;
    private readonly string _serial;
    private readonly string _remotePath;
    private readonly Process? _process;
    private readonly TcpClient? _shellSocket;
    private readonly StreamReader _stdoutReader;
    private readonly Task<string> _stderrTask;
    private readonly Task<int> _pidTask;
    private readonly SemaphoreSlim _processGate = new(1, 1);
    private bool _processDisposed;
    private volatile bool _socketExited;

    public string LocalPath { get; }
    public bool Saved { get; private set; }
    public Task Completion { get; }

    private PhoneRecordingSession(
        IAdbClient adb,
        string serial,
        string remotePath,
        string localPath,
        Process? process,
        TcpClient? shellSocket,
        StreamReader stdoutReader,
        Task<string> stderrTask)
    {
        _adb = adb;
        _serial = serial;
        _remotePath = remotePath;
        LocalPath = localPath;
        _process = process;
        _shellSocket = shellSocket;
        _stdoutReader = stdoutReader;
        _stderrTask = stderrTask;
        _pidTask = ReadPidAsync();
        Completion = CompleteAsync();
    }

    public static async Task<PhoneRecordingSession> StartAsync(IAdbClient adb, AppPaths paths, string serial, CancellationToken ct = default)
    {
        string remote = $"/sdcard/Download/PhoneNotify/record-{Guid.NewGuid():N}.mp4";
        await adb.ShellAsync(serial, "mkdir -p /sdcard/Download/PhoneNotify", ct).ConfigureAwait(false);
        string local = paths.NewCaptureFile(".mp4");
        string recordCmd = "echo $$; exec screenrecord --time-limit 180 " + AndroidPathRules.QuoteShell(remote);

        if (adb is AdbClient realAdb)
        {
            var ep = await realAdb.EnsureDaemonOrProxyReadyAsync(ct).ConfigureAwait(false);
            var socket = await AdbSmartSocketClient.OpenDeviceServiceStreamAsync(
                ep.Host,
                ep.Port,
                serial,
                "shell:" + recordCmd,
                ct,
                TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            var reader = new StreamReader(socket.GetStream(), Encoding.UTF8, false, 2048, leaveOpen: true);
            return new PhoneRecordingSession(adb, serial, remote, local, null, socket, reader, Task.FromResult(""));
        }

        var process = adb.StartProcess("-s", serial, "shell", recordCmd);
        return new PhoneRecordingSession(adb, serial, remote, local, process, null, process.StandardOutput, process.StandardError.ReadToEndAsync());
    }

    public async Task StopAsync()
    {
        if (!Completion.IsCompleted)
        {
            int remotePid = await _pidTask.ConfigureAwait(false);
            bool stillRunning;
            await _processGate.WaitAsync().ConfigureAwait(false);
            try
            {
                stillRunning = !_processDisposed && (_process != null ? !_process.HasExited : !_socketExited);
            }
            finally
            {
                _processGate.Release();
            }

            if (stillRunning)
            {
                await _adb.ShellAsync(_serial, "kill -2 " + remotePid, CancellationToken.None, TimeSpan.FromSeconds(10))
                    .ConfigureAwait(false);
            }
        }

        await Completion.ConfigureAwait(false);
    }

    private async Task<int> ReadPidAsync()
    {
        string? line = await _stdoutReader.ReadLineAsync().ConfigureAwait(false);
        if (!int.TryParse(line?.Trim(), out int pid) || pid <= 1)
        {
            throw new IOException("无法获取录屏进程 ID");
        }

        return pid;
    }

    private async Task CompleteAsync()
    {
        try
        {
            _ = await _pidTask.ConfigureAwait(false);
            string remainingOut = await _stdoutReader.ReadToEndAsync().ConfigureAwait(false);
            _socketExited = true;

            int exitCode = 0;
            string errorText = "";
            if (_process != null)
            {
                await _process.WaitForExitAsync().ConfigureAwait(false);
                exitCode = _process.ExitCode;
                errorText = (await _stderrTask.ConfigureAwait(false)).Trim();
            }
            else if (!string.IsNullOrWhiteSpace(remainingOut) &&
                     remainingOut.Contains("ERROR", StringComparison.OrdinalIgnoreCase))
            {
                errorText = remainingOut.Trim();
            }

            if (exitCode != 0 && exitCode != 130)
            {
                throw new IOException($"{errorText} 手机文件保留于 {_remotePath}");
            }

            using var pullCts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            await DeviceToolsService.PullCoreAsync(_adb, _serial, _remotePath, LocalPath, pullCts.Token).ConfigureAwait(false);
            Mp4BoxValidator.Validate(LocalPath);
            Saved = true;

            try
            {
                await _adb.ShellAsync(_serial, "rm -- " + AndroidPathRules.QuoteShell(_remotePath), pullCts.Token)
                    .ConfigureAwait(false);
            }
            catch (IOException)
            {
            }
        }
        catch (Exception e)
        {
            throw new IOException($"{e.Message}；如手机文件已生成，可从 {_remotePath} 手动下载。", e);
        }
        finally
        {
            await DisposeProcessSafelyAsync().ConfigureAwait(false);
        }
    }

    private async Task DisposeProcessSafelyAsync()
    {
        await _processGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_processDisposed)
            {
                _processDisposed = true;
                _socketExited = true;
                try { _stdoutReader.Dispose(); } catch { }
                try { _shellSocket?.Dispose(); } catch { }
                try { _process?.Dispose(); } catch { }
            }
        }
        finally
        {
            _processGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisposeProcessSafelyAsync().ConfigureAwait(false);
        _processGate.Dispose();
    }
}

internal sealed class DeviceToolsService
{
    private readonly IAdbClient _adb;
    private readonly AppPaths _paths;

    public Func<string?>? PreferredSerialProvider { get; set; }

    public DeviceToolsService(IAdbClient adb, AppPaths paths)
    {
        _adb = adb;
        _paths = paths;
    }

    public string CapturesDirectory => _paths.EnsureCapturesDirectory();

    public Task<string> GetSingleDeviceAsync(CancellationToken ct = default) =>
        _adb.ResolveTargetDeviceAsync(PreferredSerialProvider?.Invoke(), ct);

    public async Task<DeviceStatusMetrics> ReadStatusAsync(string serial, CancellationToken ct = default)
    {
        async Task<string> TryReadAsync(string shellCmd)
        {
            try
            {
                return await _adb.ShellAsync(serial, shellCmd, ct, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
            catch (IOException)
            {
                return "";
            }
        }

        var battery = TryReadAsync("dumpsys battery");
        var thermal = TryReadAsync("dumpsys thermalservice");
        var memory = TryReadAsync("dumpsys meminfo");
        var disk = TryReadAsync("df -h /sdcard");
        await Task.WhenAll(battery, thermal, memory, disk).ConfigureAwait(false);

        return DeviceStatusParser.Parse(battery.Result, thermal.Result, memory.Result, disk.Result);
    }

    public async Task<string> CaptureScreenshotAsync(string serial, CancellationToken ct = default)
    {
        string path = _paths.NewCaptureFile(".png");
        try
        {
            using var raw = new MemoryStream();
            await _adb.ExecOutToStreamAsync(serial, ["screencap", "-p"], raw, ct).ConfigureAwait(false);
            if (!PngPayloadExtractor.TryExtract(raw.GetBuffer().AsSpan(0, (int)raw.Length), out byte[] cleanPng, out var dims, out string diag) ||
                dims.Width <= 0)
            {
                throw new IOException(string.IsNullOrWhiteSpace(diag) ? "截图无效" : diag);
            }

            await File.WriteAllBytesAsync(path, cleanPng, ct).ConfigureAwait(false);
            return path;
        }
        catch
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            throw;
        }
    }

    public Task<PhoneRecordingSession> StartRecordingAsync(string serial, CancellationToken ct = default) =>
        PhoneRecordingSession.StartAsync(_adb, _paths, serial, ct);

    public async Task<List<PhoneFile>> ListFilesAsync(string serial, string directory, CancellationToken ct = default)
    {
        string safeDir = AndroidPathRules.ValidateSharedPath(directory);
        var result = new List<PhoneFile>();

        foreach (bool isDir in new[] { true, false })
        {
            string cmd = $"find {AndroidPathRules.QuoteShell(safeDir)} -mindepth 1 -maxdepth 1 -type {(isDir ? "d" : "f")} -print0";
            var raw = await _adb.RunRawForDeviceAsync(serial, ["shell", cmd], ct, TimeSpan.FromSeconds(30)).ConfigureAwait(false);

            var entries = raw.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (raw.ExitCode != 0 && entries.Length == 0)
            {
                string err = !string.IsNullOrWhiteSpace(raw.StandardError)
                    ? raw.StandardError.Trim()
                    : raw.StandardOutput.Trim();
                if (!string.IsNullOrWhiteSpace(err))
                {
                    throw new IOException(err);
                }
            }

            foreach (string entry in entries)
            {
                try
                {
                    string valid = AndroidPathRules.ValidateSharedPath(entry);
                    result.Add(new PhoneFile(valid, isDir));
                }
                catch (IOException)
                {
                }
            }
        }

        return result
            .OrderByDescending(f => f.IsDirectory)
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public Task PullFileAsync(string serial, string remotePath, string localPath, CancellationToken ct = default) =>
        PullCoreAsync(_adb, serial, remotePath, localPath, ct);

    public async Task<string> PushFileAsync(string serial, string localPath, string remoteDirectory, CancellationToken ct = default)
    {
        string safeDir = AndroidPathRules.ValidateSharedPath(remoteDirectory);
        string uniqueName =
            $"{Path.GetFileNameWithoutExtension(localPath)}-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}{Path.GetExtension(localPath)}";
        string remote = AndroidPathRules.ValidateSharedPath($"{safeDir}/{uniqueName}");

        await _adb.RunForDeviceAsync(
            serial,
            ["push", Path.GetFullPath(localPath), remote],
            ct,
            TimeSpan.FromMinutes(30)).ConfigureAwait(false);

        return remote;
    }

    public async Task InstallApkAsync(string serial, string localApkPath, CancellationToken ct = default)
    {
        string fullPath = Path.GetFullPath(localApkPath);
        if (!File.Exists(fullPath))
        {
            throw new IOException("APK 文件不存在：" + fullPath);
        }

        var raw = await _adb.RunRawForDeviceAsync(
            serial,
            ["install", "-r", fullPath],
            ct,
            TimeSpan.FromMinutes(10)).ConfigureAwait(false);

        string combined = $"{raw.StandardOutput}\n{raw.StandardError}".Trim();
        if (raw.ExitCode != 0 || combined.Contains("Failure [", StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(string.IsNullOrWhiteSpace(combined) ? "APK 安装失败。" : combined);
        }
    }

    public async Task<IReadOnlyList<string>> PushDroppedFilesAsync(
        string serial,
        IReadOnlyList<string> localPaths,
        string remoteDirectory = "/sdcard/Download",
        Action<int, int, string>? onProgress = null,
        CancellationToken ct = default)
    {
        string safeDir = AndroidPathRules.ValidateSharedPath(remoteDirectory);
        var uploaded = new List<string>(localPaths.Count);

        for (int i = 0; i < localPaths.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            string local = localPaths[i];
            if (!File.Exists(local))
            {
                continue;
            }

            onProgress?.Invoke(i + 1, localPaths.Count, Path.GetFileName(local));
            string remote = await PushFileAsync(serial, local, safeDir, ct).ConfigureAwait(false);
            uploaded.Add(remote);

            try
            {
                await _adb.ShellAsync(
                    serial,
                    "am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d " +
                    AndroidPathRules.QuoteShell("file://" + remote),
                    ct,
                    TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (IOException)
            {
            }
        }

        return uploaded;
    }

    internal static async Task PullCoreAsync(IAdbClient adb, string serial, string remotePath, string localPath, CancellationToken ct)
    {
        string safeRemote = AndroidPathRules.ValidateSharedPath(remotePath);
        string temp = $"{localPath}.partial-{Guid.NewGuid():N}";
        try
        {
            await adb.RunForDeviceAsync(serial, ["pull", safeRemote, temp], ct, TimeSpan.FromMinutes(30))
                .ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, localPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }
}
