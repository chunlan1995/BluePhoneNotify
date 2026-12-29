using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace PhoneNotify.Infrastructure.Adb;

internal sealed record ActiveAdbEndpoint(
    string Host,
    int Port,
    string ClientExecutablePath,
    int? DaemonPid,
    string? DaemonExecutablePath,
    bool IsDaemonListening,
    bool IsExternalSharedDaemon,
    bool IsCustomProxyDaemon,
    int? ProtocolVersion)
{
    public ActiveAdbEndpoint(
        int Port,
        string ClientExecutablePath,
        int? DaemonPid,
        string? DaemonExecutablePath,
        bool IsDaemonListening,
        bool IsExternalSharedDaemon,
        int? ProtocolVersion)
        : this(
            "127.0.0.1",
            Port,
            ClientExecutablePath,
            DaemonPid,
            DaemonExecutablePath,
            IsDaemonListening,
            IsExternalSharedDaemon,
            IsCustomProxyDaemon: IsExternalSharedDaemon &&
                                 (string.IsNullOrWhiteSpace(DaemonExecutablePath) ||
                                  !string.Equals(Path.GetFileName(DaemonExecutablePath), "adb.exe", StringComparison.OrdinalIgnoreCase)),
            ProtocolVersion)
    {
    }
}

/// <summary>
/// Discovers any already-running ADB server OR custom Universal ADB Proxy/Multiplexer Service on the host PC
/// (across standard port 5037, custom host:port, ADB_SERVER_SOCKET, ANDROID_ADB_SERVER_ADDRESS/PORT, IPv4 &amp; IPv6 dual-stack),
/// probes via pure TCP smart-socket, and NEVER executes a non-adb.exe proxy server process as a CLI binary!
/// </summary>
internal static class AdbEndpointResolver
{
    private const int AfInet = 2;
    private const int TcpTableOwnerPidListener = 3;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private static readonly string[] AdbFamilyNames =
    [
        "adb.exe", "hd-adb.exe", "nox_adb.exe", "adb_server.exe", "tadb.exe", "kadb.exe", "dnplayer_adb.exe", "mumu_adb.exe"
    ];

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable,
        ref int pdwSize,
        [MarshalAs(UnmanagedType.Bool)] bool bOrder,
        int ulAf,
        int tableClass,
        uint reserved);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        int dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(
        IntPtr hProcess,
        uint dwFlags,
        StringBuilder lpExeName,
        ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return true;
        }

        string h = host.Trim();
        return string.Equals(h, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(h, "localhost", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(h, "::1", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(h, "[::1]", StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryParseHostPort(string? input, out string host, out int port)
    {
        host = "127.0.0.1";
        port = AdbClient.DefaultAdbPort;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        string s = input.Trim();
        if (s.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
        {
            s = s["tcp:".Length..].Trim();
        }

        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int onlyPort) &&
            onlyPort is >= 1 and <= 65535)
        {
            port = onlyPort;
            return true;
        }

        if (s.StartsWith('['))
        {
            int closeBracket = s.IndexOf(']');
            if (closeBracket > 1)
            {
                string ipv6 = s[1..closeBracket];
                if (closeBracket + 1 == s.Length)
                {
                    host = ipv6;
                    return true;
                }

                if (s[closeBracket + 1] == ':' &&
                    int.TryParse(s[(closeBracket + 2)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int v6Port) &&
                    v6Port is >= 1 and <= 65535)
                {
                    host = ipv6;
                    port = v6Port;
                    return true;
                }
            }

            return false;
        }

        int lastColon = s.LastIndexOf(':');
        if (lastColon > 0 && lastColon < s.Length - 1)
        {
            if (int.TryParse(s[(lastColon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedPort) &&
                parsedPort is >= 1 and <= 65535)
            {
                host = s[..lastColon].Trim();
                port = parsedPort;
                return !string.IsNullOrWhiteSpace(host);
            }
        }

        if (!s.Contains(':') && !s.Contains(' '))
        {
            host = s;
            return true;
        }

        return false;
    }

    public static Task<(bool Ok, string Payload)> TryQuerySmartSocketAsync(
        int port,
        string service,
        int timeoutMs = 1500,
        CancellationToken ct = default) =>
        TryQuerySmartSocketAsync("127.0.0.1", port, service, timeoutMs, ct);

    public static async Task<(bool Ok, string Payload)> TryQuerySmartSocketAsync(
        string host,
        int port,
        string service,
        int timeoutMs = 1500,
        CancellationToken ct = default)
    {
        if (string.Equals(service, "host:devices-l", StringComparison.OrdinalIgnoreCase))
        {
            return await AdbSmartSocketClient.TryQueryDevicesListAsync(host, port, timeoutMs, ct).ConfigureAwait(false);
        }

        return await AdbSmartSocketClient.TryQueryHostAsync(host, port, service, timeoutMs, ct).ConfigureAwait(false);
    }

    public static Task<int?> ProbeAdbDaemonVersionAsync(int port, int timeoutMs = 450, CancellationToken ct = default) =>
        ProbeAdbDaemonVersionAsync("127.0.0.1", port, timeoutMs, ct);

    public static async Task<int?> ProbeAdbDaemonVersionAsync(
        string host,
        int port,
        int timeoutMs = 550,
        CancellationToken ct = default)
    {
        var (ok, payload) = await AdbSmartSocketClient.TryQueryHostAsync(host, port, "host:version", timeoutMs, ct)
            .ConfigureAwait(false);
        if (ok)
        {
            string trimmed = payload.Trim();
            if (trimmed.Length > 0 && int.TryParse(trimmed, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int ver))
            {
                return ver;
            }

            // Custom Universal ADB Service returned OKAY with non-hex version label -> treat as valid custom proxy (version 0)
            return 0;
        }

        // Fallback: minimalist custom Universal ADB Service that implements 'host:devices' / 'host:devices-l' without 'host:version'
        var devProbe = await AdbSmartSocketClient.TryQueryDevicesListAsync(host, port, timeoutMs, ct).ConfigureAwait(false);
        if (devProbe.Ok)
        {
            return 0;
        }

        return null;
    }

    public static Task<ActiveAdbEndpoint> DiscoverOrSelectEndpointAsync(
        string bundledAdbPath,
        int preferredPort,
        bool preferSharedExistingDaemon,
        CancellationToken ct = default) =>
        DiscoverOrSelectEndpointAsync(bundledAdbPath, "127.0.0.1", preferredPort, preferSharedExistingDaemon, ct);

    public static async Task<ActiveAdbEndpoint> DiscoverOrSelectEndpointAsync(
        string bundledAdbPath,
        string? preferredHost,
        int preferredPort,
        bool preferSharedExistingDaemon,
        CancellationToken ct = default)
    {
        string normalizedBundled = Path.GetFullPath(bundledAdbPath);
        string bundledDir = Path.GetDirectoryName(normalizedBundled) ?? "";
        string cleanPreferredHost = string.IsNullOrWhiteSpace(preferredHost) ? "127.0.0.1" : preferredHost.Trim();
        int targetPort = preferredPort is >= 1 and <= 65535 ? preferredPort : AdbClient.DefaultAdbPort;

        var listeners = GetIpv4TcpListenersWithPid();
        var candidates = new List<(string Host, int Port)>();

        void AddCandidate(string h, int p)
        {
            if (string.IsNullOrWhiteSpace(h) || p is < 1 or > 65535)
            {
                return;
            }

            string nh = h.Trim();
            if (!candidates.Any(c => c.Port == p && string.Equals(c.Host, nh, StringComparison.OrdinalIgnoreCase)))
            {
                candidates.Add((nh, p));
            }
        }

        // 1. If user explicitly configured a non-default host or custom port, check it FIRST!
        if (!IsLoopbackHost(cleanPreferredHost) || targetPort != AdbClient.DefaultAdbPort)
        {
            AddCandidate(cleanPreferredHost, targetPort);
        }

        if (preferSharedExistingDaemon)
        {
            // 2. Global ADB_SERVER_SOCKET (e.g. tcp:127.0.0.1:5037) or ANDROID_ADB_SERVER_ADDRESS / PORT
            if (TryParseHostPort(Environment.GetEnvironmentVariable("ADB_SERVER_SOCKET"), out string sockHost, out int sockPort))
            {
                AddCandidate(sockHost, sockPort);
            }

            string? envAddr = Environment.GetEnvironmentVariable("ANDROID_ADB_SERVER_ADDRESS");
            int envPort = int.TryParse(Environment.GetEnvironmentVariable("ANDROID_ADB_SERVER_PORT"), out int ep) && ep is >= 1 and <= 65535
                ? ep
                : AdbClient.DefaultAdbPort;
            if (!string.IsNullOrWhiteSpace(envAddr) || Environment.GetEnvironmentVariable("ANDROID_ADB_SERVER_PORT") != null)
            {
                AddCandidate(string.IsNullOrWhiteSpace(envAddr) ? "127.0.0.1" : envAddr, envPort);
            }

            // 3. Standard port 5037 on IPv4 loopback (and IPv6 ::1 if service bound AF_INET6 only!)
            AddCandidate(cleanPreferredHost, targetPort);
            AddCandidate("127.0.0.1", AdbClient.DefaultAdbPort);
            AddCandidate("::1", AdbClient.DefaultAdbPort);

            // 4. Any other local IPv4 TCP port owned by an adb-family executable
            foreach (var (port, pid) in listeners)
            {
                string? exe = TryGetProcessExecutablePath(pid);
                if (!string.IsNullOrEmpty(exe) && IsAdbFamilyExecutable(exe))
                {
                    AddCandidate("127.0.0.1", port);
                }
            }
        }
        else
        {
            AddCandidate(cleanPreferredHost, targetPort);
            if (IsLoopbackHost(cleanPreferredHost))
            {
                AddCandidate("::1", targetPort);
            }
        }

        // CRITICAL: Always probe candidates directly over TCP (never skip just because GetExtendedTcpTable(AF_INET)
        // didn't list the port — Go/Node/.NET/Java Universal ADB Services often bind dual-stack IPv6 [::]:5037!).
        foreach (var (candHost, candPort) in candidates)
        {
            int timeout = IsLoopbackHost(candHost) ? 450 : 1200;
            int? protoVer = await ProbeAdbDaemonVersionAsync(candHost, candPort, timeout, ct).ConfigureAwait(false);
            if (!protoVer.HasValue)
            {
                continue;
            }

            return BuildResolvedEndpoint(candHost, candPort, protoVer.Value, listeners, normalizedBundled, bundledDir);
        }

        // No running ADB server or proxy found -> default to standard port 5037 (or user's explicit host:port)
        string fallbackHost = !IsLoopbackHost(cleanPreferredHost) ? cleanPreferredHost : "127.0.0.1";
        int fallbackPort = !IsLoopbackHost(cleanPreferredHost)
            ? targetPort
            : (preferSharedExistingDaemon ? AdbClient.DefaultAdbPort : targetPort);

        return new ActiveAdbEndpoint(
            Host: fallbackHost,
            Port: fallbackPort,
            ClientExecutablePath: normalizedBundled,
            DaemonPid: null,
            DaemonExecutablePath: null,
            IsDaemonListening: false,
            IsExternalSharedDaemon: !IsLoopbackHost(fallbackHost),
            IsCustomProxyDaemon: !IsLoopbackHost(fallbackHost),
            ProtocolVersion: null);
    }

    private static ActiveAdbEndpoint BuildResolvedEndpoint(
        string host,
        int port,
        int protoVer,
        Dictionary<int, int> ipv4Listeners,
        string normalizedBundled,
        string bundledDir)
    {
        int? ownerPid = null;
        string? daemonExe = null;
        if (IsLoopbackHost(host) && ipv4Listeners.TryGetValue(port, out int pid) && pid > 0)
        {
            ownerPid = pid;
            daemonExe = TryGetProcessExecutablePath(pid);
        }

        bool isLoopback = IsLoopbackHost(host);
        bool isOurBundledDaemon = isLoopback &&
                                  !string.IsNullOrEmpty(daemonExe) &&
                                  !string.IsNullOrEmpty(bundledDir) &&
                                  Path.GetFullPath(daemonExe).StartsWith(bundledDir, StringComparison.OrdinalIgnoreCase);

        bool isExternal = !isOurBundledDaemon;
        bool isRealAdbExe = !string.IsNullOrEmpty(daemonExe) &&
                            File.Exists(daemonExe) &&
                            string.Equals(Path.GetFileName(daemonExe), "adb.exe", StringComparison.OrdinalIgnoreCase);

        // CRITICAL FIX: NEVER use a custom Universal ADB Proxy Service executable (e.g. UniversalAdb.exe / python.exe / node.exe)
        // as ClientExecutablePath! Only use daemonExe if it is genuinely 'adb.exe', otherwise keep normalizedBundled.
        string clientExe = isRealAdbExe ? daemonExe! : normalizedBundled;
        bool isCustomProxy = isExternal && (!isLoopback || !isRealAdbExe || protoVer != 41);

        return new ActiveAdbEndpoint(
            Host: host,
            Port: port,
            ClientExecutablePath: clientExe,
            DaemonPid: ownerPid,
            DaemonExecutablePath: daemonExe,
            IsDaemonListening: true,
            IsExternalSharedDaemon: isExternal,
            IsCustomProxyDaemon: isCustomProxy,
            ProtocolVersion: protoVer);
    }

    public static Dictionary<int, int> GetIpv4TcpListenersWithPid()
    {
        var map = new Dictionary<int, int>();
        int size = 0;
        _ = GetExtendedTcpTable(IntPtr.Zero, ref size, false, AfInet, TcpTableOwnerPidListener, 0);
        if (size <= 0)
        {
            return map;
        }

        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            uint ret = GetExtendedTcpTable(buffer, ref size, false, AfInet, TcpTableOwnerPidListener, 0);
            if (ret != 0)
            {
                return map;
            }

            int count = Marshal.ReadInt32(buffer);
            IntPtr rowPtr = buffer + 4;
            for (int i = 0; i < count; i++)
            {
                uint rawPort = (uint)Marshal.ReadInt32(rowPtr + 8);
                int port = (int)(((rawPort & 0xFF) << 8) | ((rawPort >> 8) & 0xFF));
                int pid = Marshal.ReadInt32(rowPtr + 20);
                if (port is > 0 and <= 65535 && pid > 0)
                {
                    map.TryAdd(port, pid);
                }

                rowPtr += 24;
            }
        }
        catch
        {
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return map;
    }

    public static string? TryGetProcessExecutablePath(int pid)
    {
        if (pid <= 4)
        {
            return null;
        }

        IntPtr hProc = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (hProc == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var sb = new StringBuilder(1024);
            uint cap = (uint)sb.Capacity;
            if (QueryFullProcessImageNameW(hProc, 0, sb, ref cap) && cap > 0)
            {
                return sb.ToString();
            }
        }
        catch
        {
        }
        finally
        {
            _ = CloseHandle(hProc);
        }

        try
        {
            using var p = Process.GetProcessById(pid);
            return p.MainModule?.FileName;
        }
        catch
        {
            return null;
        }
    }

    public static bool IsAdbFamilyExecutable(string path)
    {
        string file = Path.GetFileName(path);
        return AdbFamilyNames.Any(n => string.Equals(n, file, StringComparison.OrdinalIgnoreCase)) ||
               file.Contains("adb", StringComparison.OrdinalIgnoreCase);
    }
}
