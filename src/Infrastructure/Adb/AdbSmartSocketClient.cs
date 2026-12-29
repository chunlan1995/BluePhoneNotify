using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using PhoneNotify.Domain.Parsers;

namespace PhoneNotify.Infrastructure.Adb;

/// <summary>
/// Pure-C# implementation of Google's universal ADB Smart-Socket &amp; Sync v1 wire protocol over TCP.
/// Talks directly to ANY ADB server or custom Universal ADB Proxy/Relay Service (127.0.0.1:5037 or custom host:port)
/// without spawning adb.exe subprocesses, without triggering client/server version-mismatch kills, and without
/// requiring bleeding-edge adb 37 features (tport v2, shell v2, SND2, or server-side tcp:0 dynamic forwarding).
/// </summary>
internal static class AdbSmartSocketClient
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static async Task<(bool Ok, string Payload)> TryQueryHostAsync(
        string host,
        int port,
        string service,
        int timeoutMs = 2000,
        CancellationToken ct = default)
    {
        try
        {
            using var client = new TcpClient { NoDelay = true };
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeoutMs);

            await client.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
            var stream = client.GetStream();

            await WriteSmartRequestAsync(stream, service, linked.Token).ConfigureAwait(false);
            string status = await ReadAsciiExactAsync(stream, 4, linked.Token).ConfigureAwait(false);
            string lenHex = await ReadAsciiExactAsync(stream, 4, linked.Token).ConfigureAwait(false);

            if (!int.TryParse(lenHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int len) ||
                len < 0 ||
                len > 8 * 1024 * 1024)
            {
                if (status == "OKAY")
                {
                    using var rawReader = new StreamReader(stream, Encoding.UTF8, false, 4096, leaveOpen: true);
                    string rest = await rawReader.ReadToEndAsync(linked.Token).ConfigureAwait(false);
                    return (true, lenHex + rest);
                }

                return (false, "");
            }

            string payload = len == 0 ? "" : await ReadUtf8UpToAsync(stream, len, linked.Token).ConfigureAwait(false);
            return (status == "OKAY", payload);
        }
        catch
        {
            return (false, "");
        }
    }

    public static async Task<(bool Ok, string Payload)> TryQueryDevicesListAsync(
        string host,
        int port,
        int timeoutMs = 2000,
        CancellationToken ct = default)
    {
        var res = await TryQueryHostAsync(host, port, "host:devices-l", timeoutMs, ct).ConfigureAwait(false);
        if (res.Ok && !string.IsNullOrWhiteSpace(res.Payload))
        {
            return res;
        }

        // Fallback for minimalist custom ADB proxy services that only implement 'host:devices' (or return empty on 'host:devices-l')
        var basic = await TryQueryHostAsync(host, port, "host:devices", timeoutMs, ct).ConfigureAwait(false);
        if (basic.Ok && !string.IsNullOrWhiteSpace(basic.Payload))
        {
            return basic;
        }

        return res.Ok ? res : basic;
    }

    public static async Task<string> RunHostCommandCheckedAsync(
        string host,
        int port,
        string service,
        CancellationToken ct = default,
        TimeSpan? timeout = null)
    {
        using var client = new TcpClient { NoDelay = true };
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout ?? TimeSpan.FromSeconds(10));

        await client.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
        var stream = client.GetStream();

        await WriteSmartRequestAsync(stream, service, linked.Token).ConfigureAwait(false);
        string status = await ReadAsciiExactAsync(stream, 4, linked.Token).ConfigureAwait(false);
        if (status == "FAIL")
        {
            string err = await ReadOptionalErrorPayloadAsync(stream, linked.Token).ConfigureAwait(false);
            throw new IOException(string.IsNullOrWhiteSpace(err) ? $"ADB 服务拒绝请求：{service}" : err);
        }

        if (status != "OKAY")
        {
            throw new IOException($"ADB 服务返回未知状态：{status}");
        }

        // Some host commands (like host-serial:...:forward:tcp:0;... on modern ADB) append a second OKAY + length-prefixed port,
        // or a single length-prefixed string, or close immediately with 0 bytes.
        var rest = new MemoryStream();
        byte[] buf = new byte[256];
        while (true)
        {
            int n = await stream.ReadAsync(buf, linked.Token).ConfigureAwait(false);
            if (n <= 0)
            {
                break;
            }

            rest.Write(buf, 0, n);
        }

        if (rest.Length == 0)
        {
            return "";
        }

        string tail = Encoding.UTF8.GetString(rest.GetBuffer(), 0, (int)rest.Length);
        if (tail.StartsWith("OKAY", StringComparison.Ordinal))
        {
            tail = tail[4..];
        }

        if (tail.Length >= 4 &&
            int.TryParse(tail[..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int pLen) &&
            pLen >= 0 &&
            4 + pLen <= tail.Length)
        {
            return tail.Substring(4, pLen);
        }

        return tail.Trim();
    }

    /// <summary>
    /// Opens a raw TCP connection to the ADB server/proxy, switches transport to <paramref name="serial"/>
    /// (supporting BOTH classic 'host:transport:&lt;serial&gt;' AND modern 'host:tport:serial:&lt;serial&gt;'),
    /// opens <paramref name="deviceService"/> (e.g. 'shell:...', 'exec:...', 'sync:', 'localabstract:...'),
    /// and returns the connected TcpClient whose stream is now directly attached to the phone service.
    /// </summary>
    public static async Task<TcpClient> OpenDeviceServiceStreamAsync(
        string host,
        int port,
        string serial,
        string deviceService,
        CancellationToken ct = default,
        TimeSpan? connectTimeout = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(connectTimeout ?? TimeSpan.FromSeconds(10));
        var token = linked.Token;

        var client = await ConnectAndSelectTransportAsync(host, port, serial, token).ConfigureAwait(false);
        try
        {
            var stream = client.GetStream();
            await WriteSmartRequestAsync(stream, deviceService, token).ConfigureAwait(false);
            string svcStatus = await ReadAsciiExactAsync(stream, 4, token).ConfigureAwait(false);
            if (svcStatus != "OKAY")
            {
                string err = svcStatus == "FAIL"
                    ? await ReadOptionalErrorPayloadAsync(stream, token).ConfigureAwait(false)
                    : $"未知响应 {svcStatus}";
                throw new IOException(string.IsNullOrWhiteSpace(err) ? $"设备服务打开失败：{deviceService}" : err);
            }

            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    internal static void ConfigureLongLivedSocket(TcpClient client)
    {
        try
        {
            client.NoDelay = true;
            var sock = client.Client;
            sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            sock.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 15);
            sock.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 5);
            sock.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
        }
        catch
        {
        }
    }

    private static async Task<TcpClient> ConnectAndSelectTransportAsync(
        string host,
        int port,
        string serial,
        CancellationToken token)
    {
        // 1. Primary: universal classic 'host:transport:<serial>' (supported by AOSP adb 1.0..37 AND custom proxies)
        var client = new TcpClient { NoDelay = true };
        try
        {
            await client.ConnectAsync(host, port, token).ConfigureAwait(false);
            ConfigureLongLivedSocket(client);
            var stream = client.GetStream();
            string req = string.IsNullOrWhiteSpace(serial) ? "host:transport-any" : $"host:transport:{serial}";
            await WriteSmartRequestAsync(stream, req, token).ConfigureAwait(false);
            string status = await ReadAsciiExactAsync(stream, 4, token).ConfigureAwait(false);
            if (status == "OKAY")
            {
                return client;
            }

            string firstErr = status == "FAIL"
                ? await ReadOptionalErrorPayloadAsync(stream, token).ConfigureAwait(false)
                : $"状态 {status}";
            client.Dispose();

            // 2. Fallback: if a custom proxy ONLY implemented modern adb 36/37 'host:tport:serial:<serial>' (returns OKAY + 8-byte transport_id)
            if (!string.IsNullOrWhiteSpace(serial))
            {
                var modernClient = new TcpClient { NoDelay = true };
                try
                {
                    await modernClient.ConnectAsync(host, port, token).ConfigureAwait(false);
                    ConfigureLongLivedSocket(modernClient);
                    var mStream = modernClient.GetStream();
                    await WriteSmartRequestAsync(mStream, $"host:tport:serial:{serial}", token).ConfigureAwait(false);
                    string mStatus = await ReadAsciiExactAsync(mStream, 4, token).ConfigureAwait(false);
                    if (mStatus == "OKAY")
                    {
                        byte[] transportIdBuf = new byte[8];
                        await mStream.ReadExactlyAsync(transportIdBuf, token).ConfigureAwait(false);
                        return modernClient;
                    }

                    modernClient.Dispose();
                }
                catch
                {
                    modernClient.Dispose();
                }
            }

            throw new IOException(string.IsNullOrWhiteSpace(firstErr) ? $"无法切换到设备 {serial}" : firstErr);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public static async Task<string> RunShellAsync(
        string host,
        int port,
        string serial,
        string shellCommand,
        CancellationToken ct = default,
        TimeSpan? timeout = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout ?? AdbClient.DefaultTimeout);
        var token = linked.Token;

        try
        {
            using var client = await OpenDeviceServiceStreamAsync(
                host,
                port,
                serial,
                "shell:" + shellCommand,
                token,
                timeout ?? AdbClient.DefaultTimeout).ConfigureAwait(false);

            using var reader = new StreamReader(client.GetStream(), Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 8192, leaveOpen: true);
            return await reader.ReadToEndAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException("ADB Shell 响应超时，正在重试。");
        }
    }

    public static async Task ExecOutToStreamAsync(
        string host,
        int port,
        string serial,
        IReadOnlyList<string> commandArgs,
        Stream destination,
        CancellationToken ct = default,
        TimeSpan? timeout = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout ?? TimeSpan.FromSeconds(30));
        var token = linked.Token;

        string joinedCmd = string.Join(" ", commandArgs);
        bool isScreencapPng = commandArgs.Count >= 2 &&
                              string.Equals(commandArgs[0], "screencap", StringComparison.OrdinalIgnoreCase) &&
                              string.Equals(commandArgs[1], "-p", StringComparison.OrdinalIgnoreCase);

        try
        {
            long startPos = destination.CanSeek ? destination.Position : 0;
            bool execSucceeded = false;

            try
            {
                using var client = await OpenDeviceServiceStreamAsync(
                    host,
                    port,
                    serial,
                    "exec:" + joinedCmd,
                    token,
                    timeout).ConfigureAwait(false);
                await client.GetStream().CopyToAsync(destination, token).ConfigureAwait(false);
                execSucceeded = true;
            }
            catch (IOException) when (isScreencapPng)
            {
                execSucceeded = false;
            }

            if (isScreencapPng)
            {
                bool validPng = false;
                if (execSucceeded && destination is MemoryStream ms)
                {
                    validPng = PngPayloadExtractor.TryExtract(ms.GetBuffer().AsSpan(0, (int)ms.Length), out _, out var dims, out _) &&
                               dims.Width > 0;
                }

                // Fallback for custom ADB proxy services that don't implement 'exec:' or alter raw stdout newlines:
                // capture directly to /data/local/tmp on device and pull binary-clean via 'sync:' RECV!
                if (!validPng)
                {
                    if (destination.CanSeek)
                    {
                        destination.Position = startPos;
                        destination.SetLength(startPos);
                    }

                    string remoteTmp = $"/data/local/tmp/pn_cap_{Guid.NewGuid():N}.png";
                    try
                    {
                        _ = await RunShellAsync(host, port, serial, $"screencap -p {remoteTmp}", token, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                        await SyncPullToStreamAsync(host, port, serial, remoteTmp, destination, token).ConfigureAwait(false);
                    }
                    finally
                    {
                        try { _ = await RunShellAsync(host, port, serial, $"rm -f {remoteTmp}", CancellationToken.None, TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { }
                    }
                }
            }
            else if (!execSucceeded)
            {
                throw new IOException($"ADB exec-out 执行失败：{joinedCmd}");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException("ADB 读取画面超时，正在重试。");
        }
    }

    public static async Task SyncPushAsync(
        string host,
        int port,
        string serial,
        string localFilePath,
        string remotePath,
        int unixMode = 420, // 0644 decimal = 420; 0100644 = 33188
        CancellationToken ct = default)
    {
        if (!File.Exists(localFilePath))
        {
            throw new FileNotFoundException("待推送的本地文件不存在", localFilePath);
        }

        int fullMode = (unixMode & 0x8000) != 0 ? unixMode : (0x8000 | unixMode); // S_IFREG | mode
        using var client = await OpenDeviceServiceStreamAsync(host, port, serial, "sync:", ct, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        var stream = client.GetStream();

        byte[] specBytes = Utf8NoBom.GetBytes($"{remotePath},{fullMode.ToString(CultureInfo.InvariantCulture)}");
        await WriteSyncPacketHeaderAsync(stream, "SEND", specBytes.Length, ct).ConfigureAwait(false);
        await stream.WriteAsync(specBytes, ct).ConfigureAwait(false);

        byte[] chunk = new byte[64 * 1024];
        await using (var fs = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true))
        {
            while (true)
            {
                int read = await fs.ReadAsync(chunk, ct).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                await WriteSyncPacketHeaderAsync(stream, "DATA", read, ct).ConfigureAwait(false);
                await stream.WriteAsync(chunk.AsMemory(0, read), ct).ConfigureAwait(false);
            }
        }

        int mtime = (int)Math.Clamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), 0, int.MaxValue);
        await WriteSyncPacketHeaderAsync(stream, "DONE", mtime, ct).ConfigureAwait(false);

        var (respTag, respLen) = await ReadSyncPacketHeaderAsync(stream, ct).ConfigureAwait(false);
        if (respTag == "FAIL")
        {
            string err = respLen > 0 ? await ReadUtf8ExactAsync(stream, respLen, ct).ConfigureAwait(false) : "ADB sync push 失败";
            throw new IOException(err);
        }

        if (respTag != "OKAY")
        {
            throw new IOException($"ADB sync push 返回异常响应：{respTag}");
        }

        try { await WriteSyncPacketHeaderAsync(stream, "QUIT", 0, ct).ConfigureAwait(false); } catch { }
    }

    public static async Task SyncPullAsync(
        string host,
        int port,
        string serial,
        string remotePath,
        string localFilePath,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(localFilePath))!);
        await using var fs = new FileStream(localFilePath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        await SyncPullToStreamAsync(host, port, serial, remotePath, fs, ct).ConfigureAwait(false);
    }

    public static async Task SyncPullToStreamAsync(
        string host,
        int port,
        string serial,
        string remotePath,
        Stream destination,
        CancellationToken ct = default)
    {
        using var client = await OpenDeviceServiceStreamAsync(host, port, serial, "sync:", ct, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        var stream = client.GetStream();

        byte[] pathBytes = Utf8NoBom.GetBytes(remotePath);
        await WriteSyncPacketHeaderAsync(stream, "RECV", pathBytes.Length, ct).ConfigureAwait(false);
        await stream.WriteAsync(pathBytes, ct).ConfigureAwait(false);

        byte[] buffer = new byte[64 * 1024];
        while (true)
        {
            var (tag, len) = await ReadSyncPacketHeaderAsync(stream, ct).ConfigureAwait(false);
            if (tag == "DONE")
            {
                break;
            }

            if (tag == "FAIL")
            {
                string err = len > 0 ? await ReadUtf8ExactAsync(stream, len, ct).ConfigureAwait(false) : $"无法读取手机文件：{remotePath}";
                throw new IOException(err);
            }

            if (tag != "DATA" || len < 0 || len > 16 * 1024 * 1024)
            {
                throw new IOException($"ADB sync pull 数据帧异常：{tag} ({len})");
            }

            int remaining = len;
            while (remaining > 0)
            {
                int toRead = Math.Min(remaining, buffer.Length);
                await stream.ReadExactlyAsync(buffer.AsMemory(0, toRead), ct).ConfigureAwait(false);
                await destination.WriteAsync(buffer.AsMemory(0, toRead), ct).ConfigureAwait(false);
                remaining -= toRead;
            }
        }

        try { await WriteSyncPacketHeaderAsync(stream, "QUIT", 0, ct).ConfigureAwait(false); } catch { }
    }

    public static async Task<string> InstallApkAsync(
        string host,
        int port,
        string serial,
        string localApkPath,
        bool replaceExisting = true,
        CancellationToken ct = default)
    {
        string fullPath = Path.GetFullPath(localApkPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("APK 文件不存在", fullPath);
        }

        string remoteTmp = $"/data/local/tmp/pn_pkg_{Guid.NewGuid():N}.apk";
        try
        {
            await SyncPushAsync(host, port, serial, fullPath, remoteTmp, unixMode: 420, ct).ConfigureAwait(false);
            string flag = replaceExisting ? "-r " : "";
            string output = await RunShellAsync(
                host,
                port,
                serial,
                $"pm install {flag}'{remoteTmp}'",
                ct,
                TimeSpan.FromMinutes(10)).ConfigureAwait(false);
            return output;
        }
        finally
        {
            try
            {
                _ = await RunShellAsync(host, port, serial, $"rm -f '{remoteTmp}'", CancellationToken.None, TimeSpan.FromSeconds(5))
                    .ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private static async Task WriteSmartRequestAsync(Stream stream, string service, CancellationToken ct)
    {
        byte[] body = Utf8NoBom.GetBytes(service);
        byte[] prefix = Encoding.ASCII.GetBytes(body.Length.ToString("x4", CultureInfo.InvariantCulture));
        byte[] packet = new byte[4 + body.Length];
        Buffer.BlockCopy(prefix, 0, packet, 0, 4);
        Buffer.BlockCopy(body, 0, packet, 4, body.Length);
        await stream.WriteAsync(packet, ct).ConfigureAwait(false);
    }

    private static async Task WriteSyncPacketHeaderAsync(Stream stream, string fourCc, int value, CancellationToken ct)
    {
        byte[] hdr = new byte[8];
        Encoding.ASCII.GetBytes(fourCc, 0, 4, hdr, 0);
        BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(4), value);
        await stream.WriteAsync(hdr, ct).ConfigureAwait(false);
    }

    private static async Task<(string Tag, int Length)> ReadSyncPacketHeaderAsync(Stream stream, CancellationToken ct)
    {
        byte[] hdr = new byte[8];
        await stream.ReadExactlyAsync(hdr, ct).ConfigureAwait(false);
        string tag = Encoding.ASCII.GetString(hdr, 0, 4);
        int len = BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(4));
        return (tag, len);
    }

    private static async Task<string> ReadAsciiExactAsync(Stream stream, int count, CancellationToken ct)
    {
        byte[] buf = new byte[count];
        await stream.ReadExactlyAsync(buf, ct).ConfigureAwait(false);
        return Encoding.ASCII.GetString(buf);
    }

    private static async Task<string> ReadUtf8ExactAsync(Stream stream, int count, CancellationToken ct)
    {
        byte[] buf = new byte[count];
        await stream.ReadExactlyAsync(buf, ct).ConfigureAwait(false);
        return Encoding.UTF8.GetString(buf);
    }

    private static async Task<string> ReadUtf8UpToAsync(Stream stream, int count, CancellationToken ct)
    {
        byte[] buf = new byte[count];
        int total = 0;
        while (total < count)
        {
            int n = await stream.ReadAsync(buf.AsMemory(total, count - total), ct).ConfigureAwait(false);
            if (n <= 0)
            {
                break;
            }

            total += n;
        }

        return Encoding.UTF8.GetString(buf, 0, total);
    }

    private static async Task<string> ReadOptionalErrorPayloadAsync(Stream stream, CancellationToken ct)
    {
        try
        {
            string lenHex = await ReadAsciiExactAsync(stream, 4, ct).ConfigureAwait(false);
            if (int.TryParse(lenHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int len) &&
                len is > 0 and <= 65536)
            {
                return await ReadUtf8ExactAsync(stream, len, ct).ConfigureAwait(false);
            }
        }
        catch
        {
        }

        return "";
    }
}

/// <summary>
/// In-process local TCP port forwarder that bridges 127.0.0.1:&lt;localPort&gt; (used by scrcpy.exe video/audio sockets)
/// directly into 'host:transport:&lt;serial&gt;' -&gt; '&lt;remoteSpec&gt;' (e.g. 'localabstract:scrcpy_xxx') on the Universal ADB Proxy!
/// Works even when the user's Universal ADB Proxy Service does NOT implement 'adb forward' or runs remotely/in WSL/Docker.
/// </summary>
internal sealed class LocalAdbForwardBridge : IDisposable
{
    private sealed class ForwardListenerEntry : IDisposable
    {
        public int LocalPort { get; }
        public string SessionTag { get; }
        public TcpListener Listener { get; }
        public CancellationTokenSource AcceptCts { get; } = new();

        public ForwardListenerEntry(int localPort, string sessionTag, TcpListener listener)
        {
            LocalPort = localPort;
            SessionTag = sessionTag;
            Listener = listener;
        }

        public void Dispose()
        {
            try { AcceptCts.Cancel(); } catch { }
            try { Listener.Stop(); } catch { }
            AcceptCts.Dispose();
        }
    }

    private sealed class ActiveTunnelStream : IDisposable
    {
        public long Id { get; }
        public string SessionTag { get; }
        public TcpClient LocalClient { get; }
        public TcpClient UpstreamClient { get; }
        public CancellationTokenSource StreamCts { get; } = new();

        public ActiveTunnelStream(long id, string sessionTag, TcpClient localClient, TcpClient upstreamClient)
        {
            Id = id;
            SessionTag = sessionTag;
            LocalClient = localClient;
            UpstreamClient = upstreamClient;
        }

        public void Dispose()
        {
            try { StreamCts.Cancel(); } catch { }
            try { LocalClient.Dispose(); } catch { }
            try { UpstreamClient.Dispose(); } catch { }
            try { StreamCts.Dispose(); } catch { }
        }
    }

    public static LocalAdbForwardBridge Shared { get; } = new();

    private readonly ConcurrentDictionary<int, ForwardListenerEntry> _forwards = new();
    private readonly ConcurrentDictionary<long, ActiveTunnelStream> _activeTunnels = new();
    private long _nextTunnelId;
    private readonly object _controlLock = new();
    private TcpListener? _controlListener;
    private CancellationTokenSource? _controlCts;
    private int _controlPort;

    public int EnsureControlServerStarted()
    {
        lock (_controlLock)
        {
            if (_controlListener != null && _controlPort > 0)
            {
                return _controlPort;
            }

            _controlCts = new CancellationTokenSource();
            _controlListener = new TcpListener(IPAddress.Loopback, 0);
            _controlListener.Start();
            _controlPort = ((IPEndPoint)_controlListener.LocalEndpoint).Port;
            _ = AcceptControlLoopAsync(_controlListener, _controlCts.Token);
            return _controlPort;
        }
    }

    public int StartOrReplaceForward(
        string adbHost,
        int adbPort,
        string serial,
        int requestedLocalPort,
        string remoteService,
        bool noRebind = false,
        string sessionTag = "")
    {
        if (requestedLocalPort > 0)
        {
            if (noRebind && _forwards.ContainsKey(requestedLocalPort))
            {
                throw new IOException($"本地转发端口 {requestedLocalPort} 已在使用中");
            }

            if (!noRebind && _forwards.TryRemove(requestedLocalPort, out var old))
            {
                old.Dispose();
            }
        }

        var listener = new TcpListener(IPAddress.Loopback, requestedLocalPort);
        listener.Start();
        int boundPort = ((IPEndPoint)listener.LocalEndpoint).Port;

        var entry = new ForwardListenerEntry(boundPort, sessionTag ?? "", listener);
        if (_forwards.TryRemove(boundPort, out var prev))
        {
            prev.Dispose();
        }

        _forwards[boundPort] = entry;
        _ = AcceptBridgeConnectionsAsync(entry, adbHost, adbPort, serial, remoteService);
        return boundPort;
    }

    /// <summary>
    /// Stops ONLY the listening port (matching standard 'adb forward --remove tcp:&lt;port&gt;' which scrcpy invokes
    /// immediately after establishing video_socket and audio_socket!). Already-accepted active video/audio streams
    /// MUST continue running uninterrupted until the peer disconnects or StopSession is called!
    /// </summary>
    public void StopForward(int localPort)
    {
        if (_forwards.TryRemove(localPort, out var entry))
        {
            entry.Dispose();
        }
    }

    public void StopSession(string? sessionTag)
    {
        if (string.IsNullOrWhiteSpace(sessionTag))
        {
            return;
        }

        foreach (var kv in _forwards)
        {
            if (string.Equals(kv.Value.SessionTag, sessionTag, StringComparison.Ordinal) &&
                _forwards.TryRemove(kv.Key, out var entry))
            {
                entry.Dispose();
            }
        }

        foreach (var kv in _activeTunnels)
        {
            if (string.Equals(kv.Value.SessionTag, sessionTag, StringComparison.Ordinal) &&
                _activeTunnels.TryRemove(kv.Key, out var tunnel))
            {
                tunnel.Dispose();
            }
        }
    }

    private async Task AcceptBridgeConnectionsAsync(
        ForwardListenerEntry entry,
        string adbHost,
        int adbPort,
        string serial,
        string remoteService)
    {
        var acceptToken = entry.AcceptCts.Token;
        while (!acceptToken.IsCancellationRequested)
        {
            TcpClient localClient;
            try
            {
                localClient = await entry.Listener.AcceptTcpClientAsync(acceptToken).ConfigureAwait(false);
                AdbSmartSocketClient.ConfigureLongLivedSocket(localClient);
            }
            catch
            {
                break;
            }

            // Establish upstream ADB device service stream BEFORE accepting the next local socket so multi-socket
            // handshakes (e.g. scrcpy video socket #1 followed by audio socket #2) preserve 100% strict FIFO order!
            TcpClient? adbStreamClient = null;
            try
            {
                adbStreamClient = await AdbSmartSocketClient.OpenDeviceServiceStreamAsync(
                    adbHost,
                    adbPort,
                    serial,
                    remoteService,
                    CancellationToken.None,
                    TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch
            {
                adbStreamClient?.Dispose();
                localClient.Dispose();
                continue;
            }

            long id = Interlocked.Increment(ref _nextTunnelId);
            var tunnel = new ActiveTunnelStream(id, entry.SessionTag, localClient, adbStreamClient);
            _activeTunnels[id] = tunnel;

            _ = Task.Run(async () =>
            {
                var streamToken = tunnel.StreamCts.Token;
                try
                {
                    var sLocal = tunnel.LocalClient.GetStream();
                    var sUpstream = tunnel.UpstreamClient.GetStream();

                    // Phone -> PC (video/audio stream): completes when scrcpy-server closes or scrcpy.exe closes its socket
                    var upstreamToLocal = sUpstream.CopyToAsync(sLocal, streamToken);
                    // PC -> Phone: if scrcpy.exe (--no-control) half-closes SD_SEND with 0-byte FIN, keep Phone -> PC alive!
                    var localToUpstream = PumpLocalToUpstreamAsync(sLocal, sUpstream, streamToken);
                    await Task.WhenAny(upstreamToLocal, localToUpstream).ConfigureAwait(false);
                }
                catch
                {
                }
                finally
                {
                    _activeTunnels.TryRemove(id, out _);
                    tunnel.Dispose();
                }
            }, CancellationToken.None);
        }
    }

    private static async Task PumpLocalToUpstreamAsync(NetworkStream localStream, NetworkStream upstreamStream, CancellationToken ct)
    {
        byte[] buffer = new byte[32 * 1024];
        while (!ct.IsCancellationRequested)
        {
            int n = await localStream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (n <= 0)
            {
                // Clean half-close (SD_SEND) from local read-only video/audio consumer: do not tear down upstream->local!
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                return;
            }

            await upstreamStream.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
        }
    }

    private async Task AcceptControlLoopAsync(TcpListener control, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await control.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                break;
            }

            _ = Task.Run(async () =>
            {
                using (client)
                using (var reader = new StreamReader(client.GetStream(), Encoding.UTF8))
                using (var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true })
                {
                    try
                    {
                        string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(line))
                        {
                            return;
                        }

                        // Protocol:
                        // ADD|<adbHost>|<adbPort>|<serial>|<localPort>|<noRebind:0|1>|<sessionTag>|<remoteSpec>
                        // DEL|<localPort>
                        string[] parts = line.Split('|');
                        if (parts[0] == "ADD" && parts.Length >= 8)
                        {
                            string host = parts[1];
                            int adbPort = int.Parse(parts[2], CultureInfo.InvariantCulture);
                            string serial = parts[3];
                            int localPort = int.Parse(parts[4], CultureInfo.InvariantCulture);
                            bool noRebind = parts[5] == "1";
                            string sessionTag = parts[6];
                            string remoteSpec = string.Join('|', parts.Skip(7));
                            int bound = StartOrReplaceForward(host, adbPort, serial, localPort, remoteSpec, noRebind, sessionTag);
                            await writer.WriteLineAsync("OK|" + bound).ConfigureAwait(false);
                        }
                        else if (parts[0] == "DEL" && parts.Length >= 2 &&
                                 int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int delPort))
                        {
                            StopForward(delPort);
                            await writer.WriteLineAsync("OK|0").ConfigureAwait(false);
                        }
                        else
                        {
                            await writer.WriteLineAsync("ERR|invalid").ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex)
                    {
                        try { await writer.WriteLineAsync("ERR|" + ex.Message).ConfigureAwait(false); } catch { }
                    }
                }
            }, CancellationToken.None);
        }
    }

    public void Dispose()
    {
        foreach (var kv in _forwards)
        {
            if (_forwards.TryRemove(kv.Key, out var entry))
            {
                entry.Dispose();
            }
        }

        foreach (var kv in _activeTunnels)
        {
            if (_activeTunnels.TryRemove(kv.Key, out var tunnel))
            {
                tunnel.Dispose();
            }
        }

        lock (_controlLock)
        {
            try { _controlCts?.Cancel(); } catch { }
            try { _controlListener?.Stop(); } catch { }
            _controlCts?.Dispose();
            _controlCts = null;
            _controlListener = null;
            _controlPort = 0;
        }
    }
}
