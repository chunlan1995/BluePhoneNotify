using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using PhoneNotify.Domain.Parsers;
using PhoneNotify.Infrastructure.Adb;
using PhoneNotify.Infrastructure.Native;
using PhoneNotify.Infrastructure.Runtime;

namespace PhoneNotify.Application;

internal enum AdbCheckSeverity
{
    Healthy,
    Warning,
    Error
}

internal sealed record AdbDiagnosticItem(
    string Title,
    AdbCheckSeverity Severity,
    string Summary,
    string Detail);

internal sealed record AdbDiagnosticReport(
    DateTimeOffset CheckedAt,
    string ActiveHost,
    int ActivePort,
    bool UseLibUsb,
    bool IsSharingExternalDaemon,
    bool IsCustomProxyDaemon,
    string? SharedDaemonExePath,
    IReadOnlyList<AdbDiagnosticItem> Items,
    IReadOnlyList<AdbDeviceEntry> DetectedDevices,
    bool HasExternalConflictingAdb)
{
    public bool HasErrors => Items.Any(i => i.Severity == AdbCheckSeverity.Error);
    public bool HasWarnings => Items.Any(i => i.Severity == AdbCheckSeverity.Warning);

    public string FormatPlainText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"BluePhoneNotify ADB 配置诊断报告 ({CheckedAt:yyyy-MM-dd HH:mm:ss})");
        string modeDesc = IsCustomProxyDaemon
            ? $"通用 ADB 转接/代理服务纯协议直连 ({SharedDaemonExePath ?? "自定义通用服务"})"
            : IsSharingExternalDaemon
                ? $"多项目共享分流模式 (复用既有 ADB · {SharedDaemonExePath ?? "外部守护进程"})"
                : (UseLibUsb ? "内置守护进程 · LibUSB (ADB_LIBUSB=1)" : "内置守护进程 · WinUSB 原生 (ADB_LIBUSB=0)");
        sb.AppendLine($"当前服务地址: {ActiveHost}:{ActivePort} | 运行模式: {modeDesc}");
        sb.AppendLine(new string('-', 60));
        foreach (var item in Items)
        {
            string tag = item.Severity switch
            {
                AdbCheckSeverity.Healthy => "[正常]",
                AdbCheckSeverity.Warning => "[注意]",
                _ => "[异常]"
            };
            sb.AppendLine($"{tag} {item.Title}：{item.Summary}");
            if (!string.IsNullOrWhiteSpace(item.Detail))
            {
                sb.AppendLine("       " + item.Detail);
            }
        }

        return sb.ToString().TrimEnd();
    }
}

internal sealed class AdbDoctorService
{
    private static readonly string[] KnownAdbProcessNames =
    [
        "adb", "hd-adb", "nox_adb", "adb_server", "tadb", "kadb", "dnplayer_adb", "mumu_adb"
    ];

    private readonly IAdbClient _adb;
    private readonly AppPaths _paths;
    private readonly BundledToolsExtractor _extractor;
    private readonly Func<IReadOnlyList<string>> _usbInterfaceProbe;

    public AdbDoctorService(
        IAdbClient adb,
        AppPaths paths,
        BundledToolsExtractor extractor,
        Func<IReadOnlyList<string>>? usbInterfaceProbeOverride = null)
    {
        _adb = adb;
        _paths = paths;
        _extractor = extractor;
        _usbInterfaceProbe = usbInterfaceProbeOverride ?? WindowsUsbProbe.EnumeratePresentAdbInterfaces;
    }

    public async Task<AdbDiagnosticReport> RunDiagnosticsAsync(CancellationToken ct = default)
    {
        var items = new List<AdbDiagnosticItem>(6);
        var endpoint = await _adb.RefreshEndpointAsync(ct).ConfigureAwait(false);
        string host = endpoint.Host;
        int port = endpoint.Port;
        bool useLibUsb = _adb.UseLibUsb;

        // 1. Bundled ADB & Scrcpy Binary Health + Execution Probe
        items.Add(await CheckBinariesAndExecutionAsync(ct).ConfigureAwait(false));

        // 2. Global Environment Variable Interference Check
        items.Add(CheckEnvironmentVariables());

        // 3. ADB Port & Shared Multiplexing Inspection
        var (portItem, hasExternalConflict) = InspectPortAndProcesses(endpoint);
        items.Add(portItem);

        // 4. RSA Keypair (.android\adbkey) Check
        items.Add(CheckAdbRsaKeys());

        // 5. Windows Kernel SetupAPI WinUSB ADB Hardware Probe + Live ADB Multiplex Enumeration
        IReadOnlyList<string> presentUsbInterfaces;
        try
        {
            presentUsbInterfaces = _usbInterfaceProbe();
        }
        catch
        {
            presentUsbInterfaces = [];
        }

        AdbDevicesSnapshot snapshot = new([]);
        string? daemonError = null;
        try
        {
            if (endpoint.IsDaemonListening)
            {
                var (sockOk, sockPayload) = await AdbEndpointResolver.TryQuerySmartSocketAsync(host, port, "host:devices-l", 1800, ct)
                    .ConfigureAwait(false);
                if (sockOk)
                {
                    snapshot = AdbDeviceListParser.Parse(sockPayload);
                }
                else
                {
                    var raw = await _adb.RunRawAsync(["devices", "-l"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
                    if (raw.ExitCode != 0)
                    {
                        daemonError = !string.IsNullOrWhiteSpace(raw.StandardError) ? raw.StandardError.Trim() : raw.StandardOutput.Trim();
                    }
                    else
                    {
                        snapshot = AdbDeviceListParser.Parse(raw.StandardOutput);
                    }
                }
            }
            else
            {
                var raw = await _adb.RunRawAsync(["devices", "-l"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
                if (raw.ExitCode != 0)
                {
                    daemonError = !string.IsNullOrWhiteSpace(raw.StandardError) ? raw.StandardError.Trim() : raw.StandardOutput.Trim();
                }
                else
                {
                    snapshot = AdbDeviceListParser.Parse(raw.StandardOutput);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            daemonError = ex.Message;
        }

        if (presentUsbInterfaces.Count > 0)
        {
            items.Add(new AdbDiagnosticItem(
                "Windows 底层 USB 硬件驱动",
                AdbCheckSeverity.Healthy,
                $"已识别到 {presentUsbInterfaces.Count} 个在位 WinUSB ADB 接口",
                string.Join("；", presentUsbInterfaces)));
        }
        else
        {
            items.Add(new AdbDiagnosticItem(
                "Windows 底层 USB 硬件驱动",
                snapshot.Entries.Count > 0 ? AdbCheckSeverity.Healthy : AdbCheckSeverity.Warning,
                snapshot.Entries.Count > 0 ? "当前使用无线或非标准 USB 通道" : "Windows 底层未检测到手机 ADB USB 接口",
                "若已插线仍未识别：请排查纯充电线、更换主板 USB 口，并在手机「开发者选项」开启「USB 调试」与「仅充电模式下允许 ADB 调试」。"));
        }

        // 6. Daemon vs Hardware Consistency & Shared Multiplex Status
        if (daemonError != null)
        {
            items.Add(new AdbDiagnosticItem(
                "ADB 守护进程连通性",
                AdbCheckSeverity.Error,
                $"端口 {port} 守护进程响应异常",
                $"{daemonError}（点击「探测并无损复用已有 ADB」或「重启修复 ADB」即可恢复）"));
        }
        else if (presentUsbInterfaces.Count > 0 && snapshot.Entries.Count == 0)
        {
            string hint = endpoint.IsExternalSharedDaemon
                ? $"当前正在共享其他项目启动的 ADB ({endpoint.DaemonExecutablePath ?? ("PID " + endpoint.DaemonPid)})，但该守护进程因 Win11 ADB_LIBUSB=1 兼容问题未枚举到手机；如需修复，可点击「重启并切换 WinUSB 后端」（会短暂重连一次共享 ADB）。"
                : "这是 Windows 11 下旧驻留守护进程启用 ADB_LIBUSB=1 或之前切到独立端口被抢占句柄的现象！先点「🔗 探测并无损复用已有 ADB」，若仍为 0 台再点「重启并修复 ADB」。";
            items.Add(new AdbDiagnosticItem(
                "ADB 设备枚举与多服务复用",
                AdbCheckSeverity.Error,
                "硬件驱动已就绪，但当前 ADB 守护进程被阻塞（枚举为 0 台）",
                hint));
        }
        else if (snapshot.Entries.Count == 0)
        {
            items.Add(new AdbDiagnosticItem(
                "ADB 设备枚举与多服务复用",
                AdbCheckSeverity.Warning,
                endpoint.IsExternalSharedDaemon
                    ? $"已无损接入其他项目的共享 ADB (端口 {port})，暂未发现已连接手机"
                    : $"内置 ADB 服务运行正常 (端口 {port})，暂未发现已连接手机",
                "插入开启了 USB 调试的手机后，将与其他项目共享同一 ADB 管道自动连接。"));
        }
        else
        {
            string summary = string.Join("、", snapshot.Entries.Select(e => e.FormatSelectorText(includeShortSerial: snapshot.Entries.Count > 1)));
            bool anyUnauthOrOffline = snapshot.HasUnauthorized || snapshot.HasOffline;
            string modeBadge = endpoint.IsCustomProxyDaemon
                ? "通用 ADB 服务纯协议直连"
                : (endpoint.IsExternalSharedDaemon ? "多项目共享复用" : "内置 WinUSB 守护进程");
            items.Add(new AdbDiagnosticItem(
                "ADB 设备枚举与多服务复用",
                anyUnauthOrOffline && !snapshot.Entries.Any(e => e.IsReady) ? AdbCheckSeverity.Warning : AdbCheckSeverity.Healthy,
                $"已枚举到 {snapshot.Entries.Count} 台设备 ({modeBadge})",
                summary));
        }

        return new AdbDiagnosticReport(
            DateTimeOffset.Now,
            host,
            port,
            useLibUsb,
            endpoint.IsExternalSharedDaemon,
            endpoint.IsCustomProxyDaemon,
            endpoint.DaemonExecutablePath,
            items,
            snapshot.Entries,
            hasExternalConflict);
    }

    /// <summary>
    /// Non-destructive shared / Universal ADB Service attach: discovers or connects directly to any existing running ADB server
    /// or custom Universal ADB Proxy Service on the PC (or custom host:port) using pure Smart-Socket protocol without kill-server!
    /// </summary>
    public async Task<(bool Success, string EffectiveHost, int EffectivePort, bool IsSharedExternal, string Message)> AttachAndReuseExistingAdbAsync(
        Func<Task>? stopActiveStream,
        Action<string>? onStep = null,
        string? customHostOverride = null,
        int? customPortOverride = null,
        CancellationToken ct = default)
    {
        if (stopActiveStream != null)
        {
            onStep?.Invoke("正在切换会话至通用 / 共享 ADB 复用通道…");
            await stopActiveStream().ConfigureAwait(false);
        }

        bool hasExplicitEndpoint = !string.IsNullOrWhiteSpace(customHostOverride) || customPortOverride.HasValue;
        string targetHost = string.IsNullOrWhiteSpace(customHostOverride) ? "127.0.0.1" : customHostOverride.Trim();
        int targetPort = customPortOverride is >= 1 and <= 65535 ? customPortOverride.Value : AdbClient.DefaultAdbPort;

        _adb.PreferSharedAdb = !hasExplicitEndpoint || (AdbEndpointResolver.IsLoopbackHost(targetHost) && targetPort == AdbClient.DefaultAdbPort);
        _adb.UseLibUsb = false;
        _adb.ServerHost = targetHost;
        _adb.ServerPort = targetPort;

        onStep?.Invoke(hasExplicitEndpoint
            ? $"正在接入通用 ADB 服务 ({targetHost}:{targetPort})…"
            : "正在探测本机已运行的通用 / 其他项目 ADB 服务…");
        var ep = await _adb.RefreshEndpointAsync(ct).ConfigureAwait(false);

        if (!ep.IsDaemonListening && AdbEndpointResolver.IsLoopbackHost(targetHost) && !hasExplicitEndpoint)
        {
            onStep?.Invoke("未发现外部已运行的 ADB 服务，正在按标准端口 5037 启动共享守护进程…");
            if (_adb is AdbClient concrete)
            {
                _ = await concrete.StartDaemonDetachedAsync(ct).ConfigureAwait(false);
            }
            else
            {
                _ = await _adb.RunRawAsync(["start-server"], ct, TimeSpan.FromSeconds(6)).ConfigureAwait(false);
            }

            await Task.Delay(350, ct).ConfigureAwait(false);
            ep = await _adb.RefreshEndpointAsync(ct).ConfigureAwait(false);
        }

        if (!ep.IsDaemonListening)
        {
            return (false, ep.Host, ep.Port, ep.IsExternalSharedDaemon,
                $"未能连接到通用 ADB 服务 ({targetHost}:{targetPort})，请确认该服务已启动并监听 TCP 端口。");
        }

        var snap = await _adb.ScanDevicesAsync(recoverOffline: true, ct).ConfigureAwait(false);
        string sourceDesc = ep.IsCustomProxyDaemon
            ? $"已通过纯协议直连接入通用 ADB 服务 ({ep.Host}:{ep.Port}，投屏/触控/消息已全链路适配)"
            : ep.IsExternalSharedDaemon
                ? $"已无损接入其他项目的 ADB 服务 ({ep.Host}:{ep.Port} · PID {ep.DaemonPid}，未中断任何外部连接)"
                : $"已就绪于标准共享端口 {ep.Host}:{ep.Port}（可供多项目共同复用）";
        string devDesc = snap.Entries.Count > 0
            ? $"识别到 {snap.Entries.Count} 台设备：{string.Join("、", snap.Entries.Select(e => e.FormatSelectorText()))}"
            : "暂未枚举到手机（请确认手机已在通用 ADB 服务中上线）。";

        return (true, ep.Host, ep.Port, ep.IsExternalSharedDaemon, $"✓ {sourceDesc} · {devDesc}");
    }

    public async Task<(bool Success, int EffectivePort, bool EffectiveUseLibUsb, string Message)> ResetAndRepairAdbAsync(
        Func<Task>? stopActiveStream,
        bool killExternalConflictingAdb,
        int? targetPortOverride = null,
        bool? targetUseLibUsbOverride = null,
        Action<string>? onStep = null,
        CancellationToken ct = default)
    {
        if (stopActiveStream != null)
        {
            onStep?.Invoke("正在安全停止当前投屏会话…");
            await stopActiveStream().ConfigureAwait(false);
        }

        int desiredPort = targetPortOverride ?? _adb.ServerPort;
        bool desiredLibUsb = targetUseLibUsbOverride ?? _adb.UseLibUsb;
        _adb.ServerHost = "127.0.0.1";

        // 1. Gracefully ask existing ADB server on both current & desired port to shut down
        onStep?.Invoke("正在关闭旧的 ADB 守护进程…");
        try { await _adb.RunRawAsync(["kill-server"], ct, TimeSpan.FromSeconds(4)).ConfigureAwait(false); } catch { }

        _adb.ServerPort = desiredPort;
        _adb.UseLibUsb = desiredLibUsb;
        try { await _adb.RunRawAsync(["kill-server"], ct, TimeSpan.FromSeconds(4)).ConfigureAwait(false); } catch { }

        // 2. Terminate hung project-local adb/scrcpy processes (and external conflicting adb processes if user checked the option)
        onStep?.Invoke(killExternalConflictingAdb ? "正在清理本机残留与冲突的 ADB 进程…" : "正在清理本项目残留 ADB 进程…");
        TerminateAdbProcesses(includeExternal: killExternalConflictingAdb);
        await Task.Delay(300, ct).ConfigureAwait(false);

        // 3. Force re-extract & verify bundled adb.exe, AdbWinApi.dll, AdbWinUsbApi.dll, and scrcpy
        onStep?.Invoke("正在校验并修复内置 ADB 与投屏组件文件…");
        try
        {
            _extractor.ForceRepairAll();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Keep existing verified binaries if Windows still holds an image lock
            try { _extractor.EnsureAdb(); } catch { }
        }

        // 4. Start clean ADB daemon with deterministic backend (WinUSB ADB_LIBUSB=0 by default)
        onStep?.Invoke($"正在以 {(desiredLibUsb ? "LibUSB" : "WinUSB 原生")} 模式启动 ADB 服务 (端口 {desiredPort})…");
        var startRes = await _adb.RunRawAsync(["start-server"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
        string combined = $"{startRes.StandardOutput}\n{startRes.StandardError}".Trim();

        // Automatic port hop to 15037 if port 5037 is blocked by firewall / WinNAT / unkillable 3rd-party service!
        if (startRes.ExitCode != 0 || AdbClient.IsPortBindOrDaemonConnectFailure(combined))
        {
            int fallbackPort = desiredPort == AdbClient.DefaultAdbPort ? AdbClient.FallbackIsolatedPort : FindFreeLocalTcpPort();
            onStep?.Invoke($"端口 {desiredPort} 被系统或其他软件封锁，正在自动切换至免冲突独立端口 {fallbackPort}…");
            desiredPort = fallbackPort;
            _adb.ServerPort = desiredPort;
            startRes = await _adb.RunRawAsync(["start-server"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
            combined = $"{startRes.StandardOutput}\n{startRes.StandardError}".Trim();
        }

        if (startRes.ExitCode != 0)
        {
            return (false, _adb.ServerPort, _adb.UseLibUsb,
                $"ADB 服务启动失败：{(string.IsNullOrWhiteSpace(combined) ? "被安全软件拦截，请将 Data\\platform-tools\\adb.exe 加入白名单" : combined)}");
        }

        await Task.Delay(450, ct).ConfigureAwait(false);
        try { await _adb.RunRawAsync(["reconnect", "offline"], ct, TimeSpan.FromSeconds(4)).ConfigureAwait(false); } catch { }

        onStep?.Invoke("正在重新扫描 USB 手机设备…");
        var snap = await _adb.ScanDevicesAsync(recoverOffline: true, ct).ConfigureAwait(false);

        // If 0 devices found while hardware WinUSB ADB interface IS present, automatically try opposite USB backend once!
        int usbHwCount = 0;
        try { usbHwCount = _usbInterfaceProbe().Count; } catch { }

        if (snap.Entries.Count == 0 && usbHwCount > 0 && targetUseLibUsbOverride == null && desiredLibUsb)
        {
            onStep?.Invoke("检测到 WinUSB 硬件在位，正在自动切换回 WinUSB 原生模式 (ADB_LIBUSB=0)…");
            desiredLibUsb = false;
            _adb.UseLibUsb = false;
            await _adb.RunRawAsync(["kill-server"], ct, TimeSpan.FromSeconds(4)).ConfigureAwait(false);
            await Task.Delay(250, ct).ConfigureAwait(false);
            await _adb.RunRawAsync(["start-server"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
            await Task.Delay(450, ct).ConfigureAwait(false);
            snap = await _adb.ScanDevicesAsync(recoverOffline: true, ct).ConfigureAwait(false);
        }

        string devMsg = snap.Entries.Count > 0
            ? $"已成功识别 {snap.Entries.Count} 台设备：{string.Join("、", snap.Entries.Select(e => e.FormatSelectorText()))}"
            : "ADB 服务已重置就绪（暂未枚举到手机，请确认数据线连接并开启手机 USB 调试）。";

        return (true, _adb.ServerPort, _adb.UseLibUsb, $"✓ ADB 重置成功 (端口 {_adb.ServerPort}) · {devMsg}");
    }

    public async Task<string> ResetUsbAuthorizationKeysAsync(Func<Task>? stopActiveStream, CancellationToken ct = default)
    {
        if (stopActiveStream != null)
        {
            await stopActiveStream().ConfigureAwait(false);
        }

        try { await _adb.RunRawAsync(["kill-server"], ct, TimeSpan.FromSeconds(4)).ConfigureAwait(false); } catch { }
        TerminateAdbProcesses(includeExternal: false);
        await Task.Delay(250, ct).ConfigureAwait(false);

        string androidDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".android");
        Directory.CreateDirectory(androidDir);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");

        int backedUp = 0;
        foreach (string fileName in new[] { "adbkey", "adbkey.pub" })
        {
            string full = Path.Combine(androidDir, fileName);
            if (File.Exists(full))
            {
                string backup = Path.Combine(androidDir, $"{fileName}.bak-{stamp}");
                File.Move(full, backup, overwrite: true);
                backedUp++;
            }
        }

        await _adb.RunRawAsync(["start-server"], ct, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
        await Task.Delay(400, ct).ConfigureAwait(false);
        try { await _adb.RunRawAsync(["reconnect"], ct, TimeSpan.FromSeconds(4)).ConfigureAwait(false); } catch { }

        return backedUp > 0
            ? "✓ 已生成全新本机 USB 调试密钥（旧密钥已备份至 .android 目录）。请解锁手机并重新插拔数据线，在手机弹窗点击「允许 USB 调试」。"
            : "✓ 已初始化全新 USB 调试密钥并重启 ADB。请解锁手机并在弹窗点击「允许 USB 调试」。";
    }

    private async Task<AdbDiagnosticItem> CheckBinariesAndExecutionAsync(CancellationToken ct)
    {
        string adbPath = _paths.AdbExecutablePath;
        string apiDll = Path.Combine(_paths.PlatformToolsDirectory, "AdbWinApi.dll");
        string usbDll = Path.Combine(_paths.PlatformToolsDirectory, "AdbWinUsbApi.dll");

        if (!File.Exists(adbPath) || !File.Exists(apiDll) || !File.Exists(usbDll))
        {
            return new AdbDiagnosticItem(
                "核心组件完整性",
                AdbCheckSeverity.Error,
                "ADB 核心组件缺失（可能被安全软件误删或隔离）",
                "点击「一键重置并修复 ADB」将自动从内置资源重新释放完整组件。");
        }

        try
        {
            var ver = await _adb.RunRawAsync(["version"], ct, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            if (ver.ExitCode != 0)
            {
                return new AdbDiagnosticItem(
                    "核心组件完整性",
                    AdbCheckSeverity.Error,
                    $"adb.exe 启动返回异常退出码 ({ver.ExitCode})",
                    ver.StandardError.Trim());
            }

            string firstLine = ver.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "ADB 正常";
            return new AdbDiagnosticItem(
                "核心组件完整性",
                AdbCheckSeverity.Healthy,
                firstLine,
                "adb.exe / AdbWinApi.dll / AdbWinUsbApi.dll 校验完整且可正常执行。");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new AdbDiagnosticItem(
                "核心组件完整性",
                AdbCheckSeverity.Error,
                "adb.exe 无法启动（可能被杀毒软件/防火墙拦截）",
                ex.Message);
        }
    }

    private static AdbDiagnosticItem CheckEnvironmentVariables()
    {
        var overrides = new List<string>();
        foreach (string key in new[] { "ADB_SERVER_SOCKET", "ANDROID_ADB_SERVER_PORT", "ANDROID_ADB_SERVER_ADDRESS", "ANDROID_SERIAL", "ADB_LIBUSB" })
        {
            string? val = Environment.GetEnvironmentVariable(key);
            if (!string.IsNullOrWhiteSpace(val))
            {
                overrides.Add($"{key}={val}");
            }
        }

        if (overrides.Count == 0)
        {
            return new AdbDiagnosticItem(
                "系统环境变量检查",
                AdbCheckSeverity.Healthy,
                "未发现异常全局 ADB 环境变量干扰",
                "本工具已自动隔离潜在的全局 SOCKET / SERIAL 变量污染。");
        }

        return new AdbDiagnosticItem(
            "系统环境变量检查",
            AdbCheckSeverity.Warning,
            "检测到系统设置了全局 ADB 环境变量（本工具已自动隔离保护）",
            string.Join(", ", overrides));
    }

    private (AdbDiagnosticItem Item, bool HasExternalConflict) InspectPortAndProcesses(ActiveAdbEndpoint endpoint)
    {
        int configuredPort = endpoint.Port;
        bool portListening = endpoint.IsDaemonListening || IsLocalPortListening(configuredPort);

        string ownAdbFullPath = Path.GetFullPath(_paths.AdbExecutablePath);
        var ownProcs = new List<string>();
        var externalProcs = new List<string>();

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                string name = proc.ProcessName;
                if (!KnownAdbProcessNames.Any(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                string? path = AdbEndpointResolver.TryGetProcessExecutablePath(proc.Id);

                if (!string.IsNullOrEmpty(path) &&
                    string.Equals(Path.GetFullPath(path), ownAdbFullPath, StringComparison.OrdinalIgnoreCase))
                {
                    ownProcs.Add($"{name}.exe (PID {proc.Id} · 本工具内置)");
                }
                else
                {
                    string loc = string.IsNullOrWhiteSpace(path)
                        ? "其他项目 ADB"
                        : Path.GetFileName(Path.GetDirectoryName(path)!) + "\\" + Path.GetFileName(path);
                    externalProcs.Add($"{name}.exe (PID {proc.Id} · {loc})");
                }
            }
            catch
            {
            }
            finally
            {
                proc.Dispose();
            }
        }

        if (endpoint.IsCustomProxyDaemon)
        {
            string procLabel = !string.IsNullOrWhiteSpace(endpoint.DaemonExecutablePath)
                ? Path.GetFileName(endpoint.DaemonExecutablePath)
                : (endpoint.DaemonPid.HasValue ? $"PID {endpoint.DaemonPid}" : "远程/双栈服务");
            return (new AdbDiagnosticItem(
                "通用 ADB 服务纯协议直连复用",
                AdbCheckSeverity.Healthy,
                $"已接入自定义通用 ADB 服务 ({endpoint.Host}:{configuredPort} · {procLabel})",
                "投屏音画、F8 触控、文件传输与消息同步均已切换为纯 Smart-Socket + 进程内端口转发桥直连，不执行服务进程、不触发版本冲突重启。"),
                HasExternalConflict: false);
        }

        if (endpoint.IsExternalSharedDaemon)
        {
            return (new AdbDiagnosticItem(
                "ADB 多项目管道复用分流",
                AdbCheckSeverity.Healthy,
                $"已接入本机既有 ADB 服务 ({endpoint.Host}:{configuredPort} · PID {endpoint.DaemonPid} · 协议 v{endpoint.ProtocolVersion})",
                "一个 ADB 服务同时承载其他项目与本模拟器分流（纯 Smart-Socket + 进程内端口转发桥），互不抢占 WinUSB 句柄，不中断外部项目。"),
                HasExternalConflict: false);
        }

        if (externalProcs.Count > 0 && configuredPort != AdbClient.DefaultAdbPort)
        {
            return (new AdbDiagnosticItem(
                "ADB 端口与多服务复用检测",
                AdbCheckSeverity.Warning,
                $"检测到其他项目的 ADB 正在运行，但当前处于独立端口 {configuredPort}（Windows 下单台 USB 手机只能被一个 ADB 打开！）",
                $"强烈建议点击下方「🔗 探测并无损复用已有 ADB」切回共享管道复用！（当前外部进程：{string.Join("；", externalProcs)}）"),
                HasExternalConflict: true);
        }

        string portDesc = portListening
            ? $"共享端口 127.0.0.1:{configuredPort} 监听正常（支持多项目并发分流）"
            : $"标准端口 127.0.0.1:{configuredPort} 待按需启动";

        return (new AdbDiagnosticItem(
            "ADB 端口与多服务复用检测",
            AdbCheckSeverity.Healthy,
            portDesc,
            ownProcs.Count > 0 ? string.Join("；", ownProcs) : "当前无其他 ADB 守护进程，启动后其他项目亦可直接复用本端口。"),
            HasExternalConflict: false);
    }

    private static AdbDiagnosticItem CheckAdbRsaKeys()
    {
        try
        {
            string androidDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".android");
            string privKey = Path.Combine(androidDir, "adbkey");
            string pubKey = Path.Combine(androidDir, "adbkey.pub");

            if (!File.Exists(privKey) || !File.Exists(pubKey))
            {
                return new AdbDiagnosticItem(
                    "USB 调试 RSA 授权密钥",
                    AdbCheckSeverity.Warning,
                    "尚未生成 .android\\adbkey（启动 ADB 服务时将自动创建）",
                    androidDir);
            }

            long privLen = new FileInfo(privKey).Length;
            long pubLen = new FileInfo(pubKey).Length;
            if (privLen < 64 || pubLen < 64)
            {
                return new AdbDiagnosticItem(
                    "USB 调试 RSA 授权密钥",
                    AdbCheckSeverity.Error,
                    "本机 adbkey 密钥文件损坏或为空，会导致手机无法弹出授权框",
                    "请点击下方「重置授权密钥」一键修复。");
            }

            return new AdbDiagnosticItem(
                "USB 调试 RSA 授权密钥",
                AdbCheckSeverity.Healthy,
                "本机 RSA 授权密钥状态正常",
                "若手机始终不弹「允许 USB 调试」且显示未授权，可点「重置授权密钥」强制重弹。");
        }
        catch (Exception ex)
        {
            return new AdbDiagnosticItem(
                "USB 调试 RSA 授权密钥",
                AdbCheckSeverity.Warning,
                "无法读取 .android 密钥目录：" + ex.Message,
                "");
        }
    }

    private void TerminateAdbProcesses(bool includeExternal)
    {
        string projectRoot = Path.GetFullPath(Path.Combine(_paths.DataDirectory, ".."));
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                string name = proc.ProcessName;
                bool isAdbFamily = KnownAdbProcessNames.Any(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
                if (!isAdbFamily)
                {
                    continue;
                }

                string? path = null;
                try { path = proc.MainModule?.FileName; } catch { }

                bool insideProject = !string.IsNullOrEmpty(path) &&
                                     Path.GetFullPath(path).StartsWith(projectRoot, StringComparison.OrdinalIgnoreCase);
                if (insideProject || includeExternal)
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(1500);
                }
            }
            catch
            {
            }
            finally
            {
                proc.Dispose();
            }
        }
    }

    private static bool IsLocalPortListening(int port)
    {
        try
        {
            var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            return listeners.Any(ep => ep.Port == port);
        }
        catch
        {
            return false;
        }
    }

    private static int FindFreeLocalTcpPort()
    {
        for (int candidate = AdbClient.FallbackIsolatedPort; candidate < AdbClient.FallbackIsolatedPort + 20; candidate++)
        {
            if (!IsLocalPortListening(candidate))
            {
                return candidate;
            }
        }

        using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
