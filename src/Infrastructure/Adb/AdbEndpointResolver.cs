using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace PhoneNotify.Infrastructure.Adb;

internal sealed record ActiveAdbEndpoint(
    int Port,
    string ClientExecutablePath,
    int? DaemonPid,
    string? DaemonExecutablePath,
    bool IsDaemonListening,
    bool IsExternalSharedDaemon,
    int? ProtocolVersion);

/// <summary>
/// Discovers any already-running ADB server on the host PC (across standard port 5037, ANDROID_ADB_SERVER_PORT,
/// or custom ports owned by other IDE/Unity/SDK adb.exe processes), speaks Google's native ADB TCP smart-socket
/// multiplex protocol directly on 127.0.0.1:&lt;port&gt;, and matches the exact client adb.exe binary to the running daemon
/// so multiple projects share ONE ADB server concurrently without version-mismatch kill wars or WinUSB handle conflicts!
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

    /// <summary>
    /// Queries 'host:devices-l' directly over the ADB server's TCP smart-socket multiplexer on 127.0.0.1:&lt;port&gt;
    /// (zero adb.exe child process creation, 100% version-agnostic, never triggers 'server version doesn't match; killing...').
    /// </summary>
    public static async Task<(bool Ok, string Payload)> TryQuerySmartSocketAsync(
        int port,
        string service,
        int timeoutMs = 1500,
        CancellationToken ct = default)
    {
        try
        {
            using var client = new TcpClient { NoDelay = true };
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeoutMs);

            await client.ConnectAsync("127.0.0.1", port, linked.Token).ConfigureAwait(false);
            var stream = client.GetStream();

            byte[] svcBytes = Encoding.UTF8.GetBytes(service);
            byte[] headerBytes = Encoding.ASCII.GetBytes(svcBytes.Length.ToString("x4", CultureInfo.InvariantCulture));
            byte[] request = new byte[4 + svcBytes.Length];
            Buffer.BlockCopy(headerBytes, 0, request, 0, 4);
            Buffer.BlockCopy(svcBytes, 0, request, 4, svcBytes.Length);

            await stream.WriteAsync(request, linked.Token).ConfigureAwait(false);

            byte[] statusBuf = new byte[4];
            await stream.ReadExactlyAsync(statusBuf, linked.Token).ConfigureAwait(false);
            string status = Encoding.ASCII.GetString(statusBuf);

            byte[] lenBuf = new byte[4];
            await stream.ReadExactlyAsync(lenBuf, linked.Token).ConfigureAwait(false);
            string lenHex = Encoding.ASCII.GetString(lenBuf);
            if (!int.TryParse(lenHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int payloadLen) ||
                payloadLen < 0 ||
                payloadLen > 4 * 1024 * 1024)
            {
                return (false, "");
            }

            if (payloadLen == 0)
            {
                return (status == "OKAY", "");
            }

            byte[] payloadBuf = new byte[payloadLen];
            await stream.ReadExactlyAsync(payloadBuf, linked.Token).ConfigureAwait(false);
            string payload = Encoding.UTF8.GetString(payloadBuf);
            return (status == "OKAY", payload);
        }
        catch
        {
            return (false, "");
        }
    }

    public static async Task<int?> ProbeAdbDaemonVersionAsync(int port, int timeoutMs = 450, CancellationToken ct = default)
    {
        var (ok, payload) = await TryQuerySmartSocketAsync(port, "host:version", timeoutMs, ct).ConfigureAwait(false);
        if (!ok || payload.Length < 4)
        {
            return null;
        }

        return int.TryParse(payload.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int ver)
            ? ver
            : null;
    }

    public static async Task<ActiveAdbEndpoint> DiscoverOrSelectEndpointAsync(
        string bundledAdbPath,
        int preferredPort,
        bool preferSharedExistingDaemon,
        CancellationToken ct = default)
    {
        string normalizedBundled = Path.GetFullPath(bundledAdbPath);
        string bundledDir = Path.GetDirectoryName(normalizedBundled) ?? "";
        var listeners = GetIpv4TcpListenersWithPid();

        if (preferSharedExistingDaemon)
        {
            // Build candidate ports in priority order:
            // 1) Global ANDROID_ADB_SERVER_PORT (if set by user's dev environment)
            // 2) Standard port 5037
            // 3) Preferred port from settings
            // 4) Any other TCP port currently listened on by an adb-family process!
            var candidatePorts = new List<int>();
            void AddCandidate(int p)
            {
                if (p is >= 1024 and <= 65535 && !candidatePorts.Contains(p))
                {
                    candidatePorts.Add(p);
                }
            }

            if (int.TryParse(Environment.GetEnvironmentVariable("ANDROID_ADB_SERVER_PORT"), out int envPort))
            {
                AddCandidate(envPort);
            }

            AddCandidate(AdbClient.DefaultAdbPort);
            AddCandidate(preferredPort);

            foreach (var (port, pid) in listeners)
            {
                string? exe = TryGetProcessExecutablePath(pid);
                if (!string.IsNullOrEmpty(exe) && IsAdbFamilyExecutable(exe))
                {
                    AddCandidate(port);
                }
            }

            foreach (int port in candidatePorts)
            {
                if (!listeners.TryGetValue(port, out int ownerPid))
                {
                    continue;
                }

                int? protoVer = await ProbeAdbDaemonVersionAsync(port, timeoutMs: 400, ct).ConfigureAwait(false);
                if (!protoVer.HasValue)
                {
                    continue;
                }

                string? daemonExe = TryGetProcessExecutablePath(ownerPid);
                bool isExternal = !string.IsNullOrEmpty(daemonExe)
                    ? !Path.GetFullPath(daemonExe).StartsWith(bundledDir, StringComparison.OrdinalIgnoreCase)
                    : true;

                // Match client executable to the running daemon's own adb.exe binary when accessible so CLI calls
                // (adb forward / adb push / scrcpy) have the exact same version and NEVER kill the shared daemon!
                string clientExe = !string.IsNullOrEmpty(daemonExe) && File.Exists(daemonExe)
                    ? daemonExe
                    : normalizedBundled;

                return new ActiveAdbEndpoint(
                    Port: port,
                    ClientExecutablePath: clientExe,
                    DaemonPid: ownerPid,
                    DaemonExecutablePath: daemonExe,
                    IsDaemonListening: true,
                    IsExternalSharedDaemon: isExternal,
                    ProtocolVersion: protoVer);
            }
        }

        // If preferredPort itself is already listening (e.g. our own daemon), check it
        int targetPort = preferredPort is >= 1024 and <= 65535 ? preferredPort : AdbClient.DefaultAdbPort;
        if (listeners.TryGetValue(targetPort, out int existingPid))
        {
            int? ver = await ProbeAdbDaemonVersionAsync(targetPort, timeoutMs: 400, ct).ConfigureAwait(false);
            if (ver.HasValue)
            {
                string? daemonExe = TryGetProcessExecutablePath(existingPid);
                bool isExternal = !string.IsNullOrEmpty(daemonExe) &&
                                  !Path.GetFullPath(daemonExe).StartsWith(bundledDir, StringComparison.OrdinalIgnoreCase);
                string clientExe = isExternal && !string.IsNullOrEmpty(daemonExe) && File.Exists(daemonExe)
                    ? daemonExe
                    : normalizedBundled;
                return new ActiveAdbEndpoint(targetPort, clientExe, existingPid, daemonExe, true, isExternal, ver);
            }
        }

        // No running ADB server found anywhere on the system -> default to standard port 5037 with bundled adb.exe
        // so any other project started later can also share this standard 5037 daemon!
        int cleanPort = preferSharedExistingDaemon ? AdbClient.DefaultAdbPort : targetPort;
        return new ActiveAdbEndpoint(
            Port: cleanPort,
            ClientExecutablePath: normalizedBundled,
            DaemonPid: null,
            DaemonExecutablePath: null,
            IsDaemonListening: false,
            IsExternalSharedDaemon: false,
            ProtocolVersion: null);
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
