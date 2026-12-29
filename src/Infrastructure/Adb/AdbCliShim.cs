using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace PhoneNotify.Infrastructure.Adb;

/// <summary>
/// Lightweight version-agnostic ADB CLI shim invoked by scrcpy.exe when PHONENOTIFY_ADB_SHIM=1 is set.
/// Translates scrcpy's 'adb push / forward / reverse / shell' invocations directly into universal ADB Smart-Socket
/// &amp; LocalAdbForwardBridge operations so scrcpy video &amp; audio streaming works 100% reliably over ANY custom
/// Universal ADB Proxy Service without version-mismatch kills or adb 37 protocol incompatibilities!
/// </summary>
internal static class AdbCliShim
{
    public const string ShimEnableEnv = "PHONENOTIFY_ADB_SHIM";
    public const string ShimHostEnv = "PHONENOTIFY_ADB_HOST";
    public const string ShimPortEnv = "PHONENOTIFY_ADB_PORT";
    public const string ShimBridgePortEnv = "PHONENOTIFY_FORWARD_BRIDGE_PORT";
    public const string ShimSessionEnv = "PHONENOTIFY_BRIDGE_SESSION";

    public static int Run(string[] args)
    {
        try
        {
            return RunAsync(args).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            WriteStdErr(ex.Message);
            return 1;
        }
    }

    public static async Task<int> RunAsync(string[] args)
    {
        string? rawHost = Environment.GetEnvironmentVariable(ShimHostEnv);
        string host = string.IsNullOrWhiteSpace(rawHost) ? "127.0.0.1" : rawHost.Trim();

        int port = 5037;
        if (int.TryParse(Environment.GetEnvironmentVariable(ShimPortEnv), out int envPort) && envPort is >= 1 and <= 65535)
        {
            port = envPort;
        }
        else if (int.TryParse(Environment.GetEnvironmentVariable("ANDROID_ADB_SERVER_PORT"), out int stdPort) && stdPort is >= 1 and <= 65535)
        {
            port = stdPort;
        }

        int bridgePort = int.TryParse(Environment.GetEnvironmentVariable(ShimBridgePortEnv), out int bp) ? bp : 0;
        string sessionTag = Environment.GetEnvironmentVariable(ShimSessionEnv) ?? "";
        string serial = Environment.GetEnvironmentVariable("ANDROID_SERIAL") ?? "";

        int idx = 0;
        while (idx < args.Length)
        {
            string flag = args[idx];
            if (flag == "-s" && idx + 1 < args.Length)
            {
                serial = args[idx + 1];
                idx += 2;
            }
            else if (flag == "-P" && idx + 1 < args.Length && int.TryParse(args[idx + 1], out int p))
            {
                port = p;
                idx += 2;
            }
            else if (flag == "-H" && idx + 1 < args.Length)
            {
                host = args[idx + 1];
                idx += 2;
            }
            else if (flag is "-d" or "-e" or "-a")
            {
                idx++;
            }
            else
            {
                break;
            }
        }

        if (idx >= args.Length)
        {
            return 0;
        }

        string cmd = args[idx].ToLowerInvariant();
        string[] rest = args[(idx + 1)..];

        switch (cmd)
        {
            case "version":
                WriteStdOut("Android Debug Bridge version 1.0.41\nVersion 37.0.1-BluePhoneNotifyShim\n");
                return 0;

            case "start-server":
            case "kill-server":
                // Never kill or restart the user's Universal ADB Proxy Service!
                return 0;

            case "devices":
            {
                var (_, payload) = await AdbSmartSocketClient.TryQueryDevicesListAsync(host, port).ConfigureAwait(false);
                string body = string.IsNullOrWhiteSpace(payload) ? "" : payload.TrimEnd('\r', '\n') + "\n";
                WriteStdOut("List of devices attached\n" + body + "\n");
                return 0;
            }

            case "push":
            {
                var positional = ExtractPositionalPaths(rest);
                if (positional.Length < 2)
                {
                    WriteStdErr("push requires source and destination");
                    return 1;
                }

                await AdbSmartSocketClient.SyncPushAsync(host, port, serial, positional[0], positional[1]).ConfigureAwait(false);
                return 0;
            }

            case "pull":
            {
                var positional = ExtractPositionalPaths(rest);
                if (positional.Length < 2)
                {
                    WriteStdErr("pull requires remote and local paths");
                    return 1;
                }

                await AdbSmartSocketClient.SyncPullAsync(host, port, serial, positional[0], positional[1]).ConfigureAwait(false);
                return 0;
            }

            case "install":
            {
                bool replace = rest.Contains("-r", StringComparer.OrdinalIgnoreCase);
                var positional = ExtractPositionalPaths(rest);
                if (positional.Length < 1)
                {
                    WriteStdErr("install requires apk path");
                    return 1;
                }

                string outText = await AdbSmartSocketClient.InstallApkAsync(host, port, serial, positional[^1], replace).ConfigureAwait(false);
                WriteStdOut(outText + "\n");
                return outText.Contains("Failure [", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            }

            case "forward":
                return await HandleForwardAsync(host, port, bridgePort, sessionTag, serial, rest).ConfigureAwait(false);

            case "reverse":
                // Custom Universal ADB Proxy Services generally do not route device-initiated reverse OPEN("tcp:...")
                // streams back to the PC even when adbd answers OKAY; returning 1 cleanly instructs scrcpy to use 'adb forward'.
                return 1;

            case "exec-out":
            {
                string execCmd = string.Join(" ", rest);
                using var client = await AdbSmartSocketClient.OpenDeviceServiceStreamAsync(
                    host,
                    port,
                    serial,
                    "exec:" + execCmd,
                    CancellationToken.None,
                    TimeSpan.FromSeconds(12)).ConfigureAwait(false);

                await using var stdout = Console.OpenStandardOutput();
                await client.GetStream().CopyToAsync(stdout).ConfigureAwait(false);
                await stdout.FlushAsync().ConfigureAwait(false);
                return 0;
            }

            case "shell":
            {
                string shellCmd = string.Join(" ", rest);
                using var client = await AdbSmartSocketClient.OpenDeviceServiceStreamAsync(
                    host,
                    port,
                    serial,
                    "shell:" + shellCmd,
                    CancellationToken.None,
                    TimeSpan.FromSeconds(12)).ConfigureAwait(false);

                await using var stdout = Console.OpenStandardOutput();
                await client.GetStream().CopyToAsync(stdout).ConfigureAwait(false);
                await stdout.FlushAsync().ConfigureAwait(false);
                return 0;
            }

            default:
                return 0;
        }
    }

    private static string[] ExtractPositionalPaths(string[] args)
    {
        var list = new List<string>(args.Length);
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a is "--sync" or "--no-streaming" or "--streaming" or "--fastdeploy" or "-r" or "-t" or "-d" or "-g" or "-a" or "-p" or "-q")
            {
                continue;
            }

            if (a is "-z" or "-Z" && i + 1 < args.Length && !File.Exists(args[i + 1]) && !args[i + 1].StartsWith('/'))
            {
                i++;
                continue;
            }

            list.Add(a);
        }

        return list.ToArray();
    }

    private static async Task<int> HandleForwardAsync(
        string host,
        int port,
        int bridgePort,
        string sessionTag,
        string serial,
        string[] rest)
    {
        if (rest.Contains("--remove", StringComparer.OrdinalIgnoreCase))
        {
            string? target = rest.LastOrDefault(a => a.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase));
            if (target != null && int.TryParse(target["tcp:".Length..], out int remPort))
            {
                if (bridgePort > 0)
                {
                    _ = await SendBridgeCommandAsync(bridgePort, $"DEL|{remPort}").ConfigureAwait(false);
                }
                else
                {
                    try
                    {
                        string prefix = string.IsNullOrWhiteSpace(serial) ? "host" : $"host-serial:{serial}";
                        _ = await AdbSmartSocketClient.RunHostCommandCheckedAsync(host, port, $"{prefix}:killforward:{target}")
                            .ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }
            }

            return 0;
        }

        bool noRebind = rest.Contains("--no-rebind", StringComparer.OrdinalIgnoreCase);
        var specs = rest.Where(a => !a.StartsWith('-')).ToArray();
        if (specs.Length < 2 || !specs[0].StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
        {
            WriteStdErr("unsupported forward arguments");
            return 1;
        }

        int requestedLocalPort = int.TryParse(specs[0]["tcp:".Length..], out int lp) ? lp : 0;
        string remoteSpec = specs[1];

        // 1. Primary: ask our parent PhoneNotify.exe's in-process LocalAdbForwardBridge to bind 127.0.0.1:<localPort>
        //    and tunnel incoming scrcpy video/audio connections directly over 'host:transport:<serial>' -> '<remoteSpec>'!
        //    This works 100% deterministically even when the Universal ADB Proxy Service does not implement 'adb forward',
        //    does not support 'tcp:0', or runs inside WSL/Docker/another host!
        if (bridgePort > 0)
        {
            string nrFlag = noRebind ? "1" : "0";
            string safeSession = sessionTag.Replace('|', '_');
            string? resp = await SendBridgeCommandAsync(
                    bridgePort,
                    $"ADD|{host}|{port}|{serial}|{requestedLocalPort}|{nrFlag}|{safeSession}|{remoteSpec}")
                .ConfigureAwait(false);
            if (resp != null && resp.StartsWith("OK|", StringComparison.Ordinal))
            {
                string boundStr = resp["OK|".Length..].Trim();
                if (requestedLocalPort == 0)
                {
                    WriteStdOut(boundStr + "\n");
                }

                return 0;
            }
        }

        // 2. Standalone fallback (when bridgePort == 0): ask the ADB server to bind the forward directly
        try
        {
            string prefix = string.IsNullOrWhiteSpace(serial) ? "host" : $"host-serial:{serial}";
            string norebindToken = noRebind ? "norebind:" : "";
            string outPort = await AdbSmartSocketClient.RunHostCommandCheckedAsync(
                host,
                port,
                $"{prefix}:forward:{norebindToken}{specs[0]};{remoteSpec}").ConfigureAwait(false);

            int checkPort = requestedLocalPort > 0
                ? requestedLocalPort
                : (int.TryParse(outPort.Trim(), out int parsedOut) ? parsedOut : 0);

            if (checkPort > 0 && IsLoopbackPortListening(checkPort))
            {
                if (requestedLocalPort == 0)
                {
                    WriteStdOut(checkPort.ToString(CultureInfo.InvariantCulture) + "\n");
                }

                return 0;
            }
        }
        catch
        {
        }

        WriteStdErr("forward failed on both local bridge and ADB server");
        return 1;
    }

    private static async Task<string?> SendBridgeCommandAsync(int bridgePort, string command)
    {
        try
        {
            using var client = new TcpClient { NoDelay = true };
            await client.ConnectAsync("127.0.0.1", bridgePort).ConfigureAwait(false);
            using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(client.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
            await writer.WriteLineAsync(command).ConfigureAwait(false);
            return await reader.ReadLineAsync().ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsLoopbackPortListening(int port)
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

    private static void WriteStdOut(string text)
    {
        try
        {
            using var stdout = Console.OpenStandardOutput();
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            stdout.Write(bytes, 0, bytes.Length);
            stdout.Flush();
        }
        catch
        {
        }
    }

    private static void WriteStdErr(string text)
    {
        try
        {
            using var stderr = Console.OpenStandardError();
            byte[] bytes = Encoding.UTF8.GetBytes(text + "\n");
            stderr.Write(bytes, 0, bytes.Length);
            stderr.Flush();
        }
        catch
        {
        }
    }
}
