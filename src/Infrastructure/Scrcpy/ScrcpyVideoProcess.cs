using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using PhoneNotify.Domain;
using PhoneNotify.Domain.Parsers;
using PhoneNotify.Infrastructure.Native;

namespace PhoneNotify.Infrastructure.Scrcpy;

internal interface IVideoProcess : IDisposable
{
    IntPtr WindowHandle { get; }
    bool HasExited { get; }
    event Action<int>? OrientationDetected;
    event Action? Exited;

    int TakePendingOrientation();
    void SetTitle(string title);
    string GetRecentLog();
}

internal interface IVideoProcessFactory
{
    Task<IVideoProcess> StartAsync(
        string serial,
        Size initialScreen,
        EmulatorStreamOptions? options = null,
        CancellationToken ct = default);
}

internal sealed class ScrcpyVideoProcessFactory : IVideoProcessFactory
{
    private readonly Runtime.BundledToolsExtractor _tools;
    private readonly Adb.IAdbClient _adb;

    public ScrcpyVideoProcessFactory(Runtime.BundledToolsExtractor tools, Adb.IAdbClient adb)
    {
        _tools = tools;
        _adb = adb;
    }

    public async Task<IVideoProcess> StartAsync(
        string serial,
        Size initialScreen,
        EmulatorStreamOptions? options = null,
        CancellationToken ct = default)
    {
        string scrcpyExe = _tools.EnsureScrcpy();
        if (_adb.CurrentEndpoint == null)
        {
            await _adb.RefreshEndpointAsync(ct).ConfigureAwait(false);
        }

        // Route scrcpy's ADB invocations through our pure Smart-Socket AdbCliShim + LocalAdbForwardBridge
        // so scrcpy video & audio work seamlessly over ANY custom Universal ADB Proxy Service or shared ADB version!
        bool canUseShim = !string.IsNullOrWhiteSpace(Environment.ProcessPath) && File.Exists(Environment.ProcessPath);
        var effectiveOpts = (options ?? EmulatorStreamOptions.Default) with
        {
            AdbServerHost = _adb.ServerHost,
            AdbServerPort = _adb.ServerPort,
            AdbUseLibUsb = _adb.UseLibUsb,
            UseAdbShim = canUseShim,
            ForceAdbForward = canUseShim
        };
        return await ScrcpyVideoProcess.StartAsync(scrcpyExe, _adb.ExecutablePath, serial, initialScreen, effectiveOpts, ct)
            .ConfigureAwait(false);
    }
}

internal sealed class ScrcpyVideoProcess : IVideoProcess
{
    private readonly Process _process;
    private readonly string _bridgeSessionId;
    private readonly Task<string> _outputTask;
    private int _pendingOrientation = -1;
    private int _disposed;
    private int _timerAcquired;

    public IntPtr WindowHandle { get; private set; }
    public bool HasExited
    {
        get
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return true;
            }

            try
            {
                return _process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
    }

    public event Action<int>? OrientationDetected;
    public event Action? Exited;

    private ScrcpyVideoProcess(Process process, string bridgeSessionId)
    {
        _process = process;
        _bridgeSessionId = bridgeSessionId;
        _process.EnableRaisingEvents = true;
        _process.Exited += (_, _) => Exited?.Invoke();
        _outputTask = ReadAllOutputAsync(process);

        NativeMethods.AcquireHighResolutionTimer();
        _timerAcquired = 1;

        try
        {
            _process.PriorityClass = ProcessPriorityClass.AboveNormal;
            NativeMethods.DisableProcessPowerThrottling(_process.Handle);
        }
        catch
        {
        }

        try
        {
            using var current = Process.GetCurrentProcess();
            NativeMethods.DisableProcessPowerThrottling(current.Handle);
        }
        catch
        {
        }
    }

    public static Size ComputeStreamWindowSize(Size screen, int maxVideoSize)
    {
        if (screen.Width <= 0 || screen.Height <= 0)
        {
            return Size.Empty;
        }

        if (maxVideoSize <= 0)
        {
            return screen;
        }

        int longEdge = Math.Max(screen.Width, screen.Height);
        if (longEdge <= maxVideoSize)
        {
            return screen;
        }

        double scale = (double)maxVideoSize / longEdge;
        int w = Math.Max(2, ((int)Math.Round(screen.Width * scale)) & ~1);
        int h = Math.Max(2, ((int)Math.Round(screen.Height * scale)) & ~1);
        return new Size(w, h);
    }

    public static string[] BuildArguments(string serial, Size screen = default, EmulatorStreamOptions? options = null)
    {
        var opts = options ?? EmulatorStreamOptions.Default;
        var args = new List<string>(28)
        {
            "--serial=" + serial,
            "--display-id=0",
            "--no-control",
            "--no-power-on",
            "--video-buffer=0",
            "--window-borderless",
            "--window-x=-32000",
            "--window-y=-32000",
            "--window-title=PhoneNotify - 手机模拟器"
        };

        if (opts.MipmapSharpRender)
        {
            // OpenGL 3.0+ enables scrcpy's GPU hardware glGenerateMipmap trilinear filtering for razor-sharp text & UI downscaling!
            args.Add("--render-driver=opengl");
        }
        else
        {
            args.Add("--no-mipmaps");
        }

        if (opts.ForceAdbForward)
        {
            args.Add("--force-adb-forward");
        }

        if (opts.AudioEnabled)
        {
            string audioCodec = string.Equals(opts.AudioCodec, "opus", StringComparison.OrdinalIgnoreCase) ? "opus" : "raw";
            int audioBuf = Math.Clamp(opts.AudioBufferMs <= 0 ? 15 : opts.AudioBufferMs, 10, 120);
            args.Add("--audio-codec=" + audioCodec);
            args.Add("--audio-buffer=" + audioBuf);
            args.Add("--audio-output-buffer=5");
        }
        else
        {
            args.Add("--no-audio");
        }

        if (opts.MaxVideoSize > 0)
        {
            args.Add("--max-size=" + opts.MaxVideoSize);
        }

        if (opts.MaxFps > 0)
        {
            args.Add("--max-fps=" + Math.Clamp(opts.MaxFps, 30, 240));
        }

        if (opts.VideoBitrateMbps > 0)
        {
            args.Add("--video-bit-rate=" + Math.Clamp(opts.VideoBitrateMbps, 4, 96) + "M");
        }

        string codec = string.IsNullOrWhiteSpace(opts.VideoCodec) ? "h264" : opts.VideoCodec.Trim().ToLowerInvariant();
        if (codec is "h264" or "h265")
        {
            args.Add("--video-codec=" + codec);
        }

        if (opts.LowLatencyEncoder)
        {
            args.Add("--video-codec-options=low-latency=1,priority=0");
        }

        var windowSize = ComputeStreamWindowSize(screen, opts.MaxVideoSize);
        if (windowSize.Width > 0 && windowSize.Height > 0)
        {
            args.Add("--window-width=" + windowSize.Width);
            args.Add("--window-height=" + windowSize.Height);
        }

        return args.ToArray();
    }

    public static async Task<ScrcpyVideoProcess> StartAsync(
        string scrcpyExecutable,
        string adbExecutable,
        string serial,
        Size initialScreen,
        EmulatorStreamOptions? options = null,
        CancellationToken ct = default)
    {
        var effective = options ?? EmulatorStreamOptions.Default;
        try
        {
            return await StartCoreAsync(scrcpyExecutable, adbExecutable, serial, initialScreen, effective, ct).ConfigureAwait(false);
        }
        catch (IOException) when (!ct.IsCancellationRequested)
        {
            // Progressive hardware compatibility fallback chain:
            // 1) H.265 -> H.264 + LowLatencyEncoder off
            // 2) OpenGL Mipmap -> Direct3D11
            // 3) Audio projection off
            var candidates = new List<EmulatorStreamOptions>();
            if (string.Equals(effective.VideoCodec, "h265", StringComparison.OrdinalIgnoreCase) || effective.LowLatencyEncoder)
            {
                candidates.Add(effective with { VideoCodec = "h264", LowLatencyEncoder = false });
            }

            if (effective.MipmapSharpRender)
            {
                candidates.Add(effective with { VideoCodec = "h264", LowLatencyEncoder = false, MipmapSharpRender = false });
            }

            if (effective.AudioEnabled)
            {
                candidates.Add(effective with { VideoCodec = "h264", LowLatencyEncoder = false, MipmapSharpRender = false, AudioEnabled = false });
            }

            Exception? lastErr = null;
            foreach (var fallback in candidates)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    return await StartCoreAsync(scrcpyExecutable, adbExecutable, serial, initialScreen, fallback, ct).ConfigureAwait(false);
                }
                catch (IOException ex) when (!ct.IsCancellationRequested)
                {
                    lastErr = ex;
                }
            }

            if (lastErr != null)
            {
                throw lastErr;
            }

            throw;
        }
    }

    private static async Task<ScrcpyVideoProcess> StartCoreAsync(
        string scrcpyExecutable,
        string adbExecutable,
        string serial,
        Size initialScreen,
        EmulatorStreamOptions options,
        CancellationToken ct)
    {
        var info = new ProcessStartInfo(scrcpyExecutable)
        {
            WorkingDirectory = Path.GetDirectoryName(scrcpyExecutable)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        int effectivePort = options.AdbServerPort is >= 1 and <= 65535 ? options.AdbServerPort : 5037;
        string effectiveHost = string.IsNullOrWhiteSpace(options.AdbServerHost) ? "127.0.0.1" : options.AdbServerHost.Trim();
        string bridgeSessionId = Guid.NewGuid().ToString("N");

        bool activateShim = options.UseAdbShim &&
                            !string.IsNullOrWhiteSpace(Environment.ProcessPath) &&
                            File.Exists(Environment.ProcessPath);
        if (activateShim)
        {
            int bridgePort = Adb.LocalAdbForwardBridge.Shared.EnsureControlServerStarted();
            info.Environment["ADB"] = Environment.ProcessPath!;
            info.Environment[Adb.AdbCliShim.ShimEnableEnv] = "1";
            info.Environment[Adb.AdbCliShim.ShimHostEnv] = effectiveHost;
            info.Environment[Adb.AdbCliShim.ShimPortEnv] = effectivePort.ToString();
            info.Environment[Adb.AdbCliShim.ShimBridgePortEnv] = bridgePort.ToString();
            info.Environment[Adb.AdbCliShim.ShimSessionEnv] = bridgeSessionId;
        }
        else
        {
            info.Environment["ADB"] = adbExecutable;
        }

        info.Environment["ADB_LIBUSB"] = options.AdbUseLibUsb ? "1" : "0";
        info.Environment["ANDROID_ADB_SERVER_PORT"] = effectivePort.ToString();
        info.Environment.Remove("ADB_SERVER_SOCKET");
        info.Environment.Remove("ANDROID_ADB_SERVER_ADDRESS");
        info.Environment["SDL_RENDER_VSYNC"] = "0";

        foreach (string arg in BuildArguments(serial, initialScreen, options))
        {
            info.ArgumentList.Add(arg);
        }

        var process = Process.Start(info) ?? throw new IOException("无法启动实时投屏进程。");
        var host = new ScrcpyVideoProcess(process, bridgeSessionId);
        try
        {
            await host.WaitForWindowAndPrepareAsync(ct).ConfigureAwait(false);
            return host;
        }
        catch
        {
            string detail = await host.GetDiagnosticTailAsync().ConfigureAwait(false);
            host.Dispose();
            if (!string.IsNullOrWhiteSpace(detail))
            {
                throw new IOException($"实时投屏窗口启动失败：{detail}");
            }

            throw;
        }
    }

    public static void PrepareOffscreenVideoWindow(IntPtr handle)
    {
        // Keep SDL's window independent: cross-process parenting couples its input queue to the host's modal resize loop.
        int exStyle = NativeMethods.GetWindowLong(handle, NativeMethods.GwlExStyle);
        exStyle = (exStyle & ~NativeMethods.WsExAppWindow) | NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate;
        NativeMethods.SetWindowLong(handle, NativeMethods.GwlExStyle, exStyle);

        uint flags = NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate |
                     NativeMethods.SwpFrameChanged | NativeMethods.SwpShowWindow | NativeMethods.SwpAsyncWindowPos;
        if (!NativeMethods.SetWindowPos(handle, IntPtr.Zero, -32000, -32000, 0, 0, flags))
        {
            throw new IOException("无法准备实时视频窗口：" + Marshal.GetLastWin32Error());
        }
    }

    public int TakePendingOrientation() => Interlocked.Exchange(ref _pendingOrientation, -1);

    public void SetTitle(string title)
    {
        if (WindowHandle != IntPtr.Zero && !HasExited)
        {
            NativeMethods.SetWindowText(WindowHandle, title);
        }
    }

    public string GetRecentLog() =>
        _outputTask.IsCompletedSuccessfully ? _outputTask.Result : "视频或触控连接已断开";

    private async Task<string> GetDiagnosticTailAsync()
    {
        try
        {
            string full = await _outputTask.WaitAsync(TimeSpan.FromMilliseconds(400)).ConfigureAwait(false);
            var errLine = full
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .LastOrDefault(l => l.Contains("ERROR:", StringComparison.OrdinalIgnoreCase) ||
                                    l.Contains("Exception", StringComparison.OrdinalIgnoreCase));
            return errLine?.Trim() ?? "";
        }
        catch
        {
            return "";
        }
    }

    private async Task WaitForWindowAndPrepareAsync(CancellationToken ct)
    {
        var until = DateTime.UtcNow.AddSeconds(8);
        while (!HasExited && _process.MainWindowHandle == IntPtr.Zero && DateTime.UtcNow < until)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(50, ct).ConfigureAwait(false);
            _process.Refresh();
        }

        if (HasExited || _process.MainWindowHandle == IntPtr.Zero)
        {
            throw new IOException("实时投屏窗口启动失败。");
        }

        WindowHandle = _process.MainWindowHandle;
        PrepareOffscreenVideoWindow(WindowHandle);
    }

    private async Task<string> ReadAllOutputAsync(Process process)
    {
        async Task<string> ReadStreamAsync(StreamReader reader)
        {
            var log = new StringBuilder();
            while (await reader.ReadLineAsync().ConfigureAwait(false) is string line)
            {
                int orientation = StreamLogParser.ParseOrientation(line);
                if (orientation >= 0)
                {
                    Interlocked.Exchange(ref _pendingOrientation, orientation);
                    OrientationDetected?.Invoke(orientation);
                }

                log.AppendLine(line);
                if (log.Length > 8192)
                {
                    log.Remove(0, log.Length - 8192);
                }
            }

            return log.ToString();
        }

        var stdout = ReadStreamAsync(process.StandardOutput);
        var stderr = ReadStreamAsync(process.StandardError);
        await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
        return stdout.Result + "\n" + stderr.Result;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (Interlocked.Exchange(ref _timerAcquired, 0) == 1)
        {
            NativeMethods.ReleaseHighResolutionTimer();
        }

        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            _process.Dispose();
            Adb.LocalAdbForwardBridge.Shared.StopSession(_bridgeSessionId);
        }
    }
}
