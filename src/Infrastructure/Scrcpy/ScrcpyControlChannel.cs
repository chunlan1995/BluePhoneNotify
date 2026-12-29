using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using PhoneNotify.Domain;
using PhoneNotify.Infrastructure.Adb;
using PhoneNotify.Infrastructure.Runtime;

namespace PhoneNotify.Infrastructure.Scrcpy;

internal sealed class ScrcpyControlChannel : IControlChannel
{
    private const string RemoteServerJar = "/data/local/tmp/phonenotify-control.jar";
    private const int DropMoveThreshold = 128;
    private const int MaxBatchItems = 64;
    private const int MaxDeviceClipboardPayloadBytes = 1024 * 1024;

    internal readonly record struct WriteItem(byte[] Payload, TaskCompletionSource? Completion);

    private readonly IAdbClient _adb;
    private readonly Channel<WriteItem> _outgoing = Channel.CreateUnbounded<WriteItem>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    private TcpClient? _client;
    private TcpClient? _serverShellSocket;
    private volatile bool _serverShellExited;
    private Process? _serverProcess;
    private string _forwardedPort = "";
    private CancellationTokenSource? _sessionCts;
    private Task? _writerTask;
    private Task? _drainTask;

    private int _connected;
    private int _disposed;
    private int _pendingWrites;
    private long _clipboardSequence;
    private volatile string _lastServerError = "";

    public string Serial { get; private set; } = "";
    public string LastServerDiagnostic => _lastServerError;
    public bool Connected => Volatile.Read(ref _connected) == 1 && Volatile.Read(ref _disposed) == 0;
    public event Action<string>? Disconnected;
    public event Action<string>? ClipboardReceived;

    public ScrcpyControlChannel(IAdbClient adb)
    {
        _adb = adb;
    }

    public async Task OpenAsync(string serial, string scrcpyExecutable, bool stayAwake, CancellationToken ct = default)
    {
        Serial = serial;
        string scid = Random.Shared.Next(1, int.MaxValue).ToString("x8");
        string serverLocalPath = Path.Combine(Path.GetDirectoryName(scrcpyExecutable)!, "scrcpy-server");

        try
        {
            string serverCmd =
                $"CLASSPATH={RemoteServerJar} app_process / com.genymobile.scrcpy.Server 5.0.1 " +
                $"scid={scid} video=false audio=false control=true tunnel_forward=true " +
                $"send_device_meta=false send_dummy_byte=true clipboard_autosync=true " +
                $"power_on=false stay_awake={(stayAwake ? "true" : "false")} keep_active=true";

            if (_adb is AdbClient realAdb)
            {
                var ep = await realAdb.EnsureDaemonOrProxyReadyAsync(ct).ConfigureAwait(false);
                await AdbSmartSocketClient.SyncPushAsync(ep.Host, ep.Port, serial, serverLocalPath, RemoteServerJar, unixMode: 420, ct)
                    .ConfigureAwait(false);

                _serverShellExited = false;
                _serverShellSocket = await AdbSmartSocketClient.OpenDeviceServiceStreamAsync(
                    ep.Host,
                    ep.Port,
                    serial,
                    "shell:" + serverCmd,
                    ct,
                    TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                _ = CaptureServerStreamOutputAsync(_serverShellSocket.GetStream());

                var deadline = DateTime.UtcNow.AddSeconds(8);
                while (DateTime.UtcNow < deadline)
                {
                    ct.ThrowIfCancellationRequested();
                    if (_serverShellExited)
                    {
                        await Task.Delay(50, ct).ConfigureAwait(false);
                        throw new IOException(FormatControlServerFailure(_lastServerError, "手机触控服务启动失败。"));
                    }

                    TcpClient? candidate = null;
                    try
                    {
                        using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        attemptCts.CancelAfter(850);
                        candidate = await AdbSmartSocketClient.OpenDeviceServiceStreamAsync(
                            ep.Host,
                            ep.Port,
                            serial,
                            "localabstract:scrcpy_" + scid,
                            attemptCts.Token,
                            TimeSpan.FromMilliseconds(850)).ConfigureAwait(false);
                        candidate.NoDelay = true;
                        candidate.SendTimeout = 200;

                        var hello = new byte[1];
                        await candidate.GetStream().ReadExactlyAsync(hello, attemptCts.Token).ConfigureAwait(false);

                        _client = candidate;
                        _sessionCts = new CancellationTokenSource();
                        Volatile.Write(ref _connected, 1);
                        _writerTask = Task.Run(() => WriteLoopAsync(_sessionCts.Token));
                        _drainTask = Task.Run(() => DrainLoopAsync(_sessionCts.Token));
                        return;
                    }
                    catch (Exception e) when (e is SocketException or IOException or OperationCanceledException && !ct.IsCancellationRequested)
                    {
                        candidate?.Dispose();
                        await Task.Delay(90, ct).ConfigureAwait(false);
                    }
                }

                throw new IOException(FormatControlServerFailure(_lastServerError, "连接触控服务超时。"));
            }

            await _adb.RunForDeviceAsync(serial, ["push", serverLocalPath, RemoteServerJar], ct).ConfigureAwait(false);
            string portOutput = await _adb.RunForDeviceAsync(
                serial,
                ["forward", "tcp:0", "localabstract:scrcpy_" + scid],
                ct).ConfigureAwait(false);

            string portText = portOutput.Trim();
            if (!int.TryParse(portText, out int port) || port <= 0)
            {
                throw new IOException($"触控端口转发返回无效端口：{portText}");
            }

            _forwardedPort = portText;
            _serverProcess = _adb.StartProcess("-s", serial, "shell", serverCmd);
            _ = CaptureServerOutputAsync(_serverProcess.StandardOutput);
            _ = CaptureServerOutputAsync(_serverProcess.StandardError);

            var legacyDeadline = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < legacyDeadline)
            {
                ct.ThrowIfCancellationRequested();
                if (_serverProcess.HasExited)
                {
                    await Task.Delay(60, ct).ConfigureAwait(false);
                    throw new IOException(FormatControlServerFailure(_lastServerError, "手机触控服务启动失败。"));
                }

                var candidate = new TcpClient { NoDelay = true, SendTimeout = 200 };
                try
                {
                    using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    attemptCts.CancelAfter(500);
                    await candidate.ConnectAsync("127.0.0.1", port, attemptCts.Token).ConfigureAwait(false);
                    var hello = new byte[1];
                    await candidate.GetStream().ReadExactlyAsync(hello, attemptCts.Token).ConfigureAwait(false);

                    _client = candidate;
                    _sessionCts = new CancellationTokenSource();
                    Volatile.Write(ref _connected, 1);
                    _writerTask = Task.Run(() => WriteLoopAsync(_sessionCts.Token));
                    _drainTask = Task.Run(() => DrainLoopAsync(_sessionCts.Token));
                    return;
                }
                catch (Exception e) when (e is SocketException or IOException or OperationCanceledException && !ct.IsCancellationRequested)
                {
                    candidate.Dispose();
                    await Task.Delay(100, ct).ConfigureAwait(false);
                }
            }

            throw new IOException(FormatControlServerFailure(_lastServerError, "连接触控服务超时。"));
        }
        catch
        {
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task CaptureServerStreamOutputAsync(Stream stream)
    {
        try
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 2048, leaveOpen: true);
            await CaptureServerOutputAsync(reader).ConfigureAwait(false);
        }
        finally
        {
            _serverShellExited = true;
        }
    }

    private async Task CaptureServerOutputAsync(StreamReader reader)
    {
        try
        {
            var sb = new StringBuilder();
            while (await reader.ReadLineAsync().ConfigureAwait(false) is string line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                sb.AppendLine(line.Trim());
                if (sb.Length > 2048)
                {
                    sb.Remove(0, sb.Length - 2048);
                }

                _lastServerError = sb.ToString();
            }
        }
        catch
        {
        }
    }

    internal static string FormatControlServerFailure(string? rawLog, string fallback)
    {
        if (string.IsNullOrWhiteSpace(rawLog))
        {
            return fallback;
        }

        if (rawLog.Contains("INJECT_EVENTS", StringComparison.OrdinalIgnoreCase) ||
            rawLog.Contains("SecurityException", StringComparison.OrdinalIgnoreCase) ||
            rawLog.Contains("Permission", StringComparison.OrdinalIgnoreCase))
        {
            return "小米/澎湃OS 等机型需在手机「开发者选项」开启「USB 调试（安全设置）」才能启用鼠标触控与键位控制。";
        }

        string lastLine = rawLog.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? fallback;
        return $"{fallback} ({lastLine})";
    }

    public void SendTouch(long pointerId, TouchAction action, Point point, Size screenSize)
    {
        if (!Connected)
        {
            throw new IOException("触控连接已断开");
        }

        // Drop stale move events only under extreme backpressure; never drop DOWN or UP.
        if (action == TouchAction.Move && Volatile.Read(ref _pendingWrites) >= DropMoveThreshold)
        {
            return;
        }

        EnqueuePacket(ScrcpyPacketEncoder.Touch(pointerId, action, point.X, point.Y, screenSize.Width, screenSize.Height));
    }

    public void SendKeycode(int keycode, TouchAction action, int metaState = 0, int repeat = 0) =>
        EnqueuePacket(ScrcpyPacketEncoder.Keycode(action, keycode, repeat, metaState));

    public void SendKeyTap(int keycode, int metaState = 0)
    {
        EnqueuePacket(ScrcpyPacketEncoder.Keycode(TouchAction.Down, keycode, 0, metaState));
        EnqueuePacket(ScrcpyPacketEncoder.Keycode(TouchAction.Up, keycode, 0, metaState));
    }

    public void SendText(string text)
    {
        foreach (byte[] chunk in ScrcpyPacketEncoder.TextChunks(text))
        {
            EnqueuePacket(chunk);
        }
    }

    public void SendScroll(Point point, Size screenSize, float hScroll, float vScroll) =>
        EnqueuePacket(ScrcpyPacketEncoder.Scroll(point.X, point.Y, screenSize.Width, screenSize.Height, hScroll, vScroll));

    public void SendBackOrScreenOn()
    {
        EnqueuePacket(ScrcpyPacketEncoder.BackOrScreenOn(TouchAction.Down));
        EnqueuePacket(ScrcpyPacketEncoder.BackOrScreenOn(TouchAction.Up));
    }

    public void ExpandNotifications() => EnqueuePacket(ScrcpyPacketEncoder.ExpandNotificationPanel());

    public void ExpandQuickSettings() => EnqueuePacket(ScrcpyPacketEncoder.ExpandSettingsPanel());

    public void CollapsePanels() => EnqueuePacket(ScrcpyPacketEncoder.CollapsePanels());

    public void RequestClipboard(ScrcpyCopyKey copyKey = ScrcpyCopyKey.None) =>
        EnqueuePacket(ScrcpyPacketEncoder.GetClipboard(copyKey));

    public void SetClipboard(string text, bool paste)
    {
        long seq = Interlocked.Increment(ref _clipboardSequence);
        EnqueuePacket(ScrcpyPacketEncoder.SetClipboard(text, paste, seq));
    }

    public void RotateDevice() => EnqueuePacket(ScrcpyPacketEncoder.RotateDevice());

    public void ResetVideo() => EnqueuePacket(ScrcpyPacketEncoder.ResetVideo());

    public async Task SetDisplayPowerAsync(bool on, CancellationToken ct = default)
    {
        if (!Connected)
        {
            throw new IOException("触控连接已断开");
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[] packet = ScrcpyPacketEncoder.DisplayPower(on);

        Interlocked.Increment(ref _pendingWrites);
        if (!_outgoing.Writer.TryWrite(new WriteItem(packet, tcs)))
        {
            Interlocked.Decrement(ref _pendingWrites);
            throw new IOException("触控连接已断开");
        }

        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
        await tcs.Task.ConfigureAwait(false);
    }

    internal static async Task<bool> ReadSingleDeviceMessageAsync(
        Stream stream,
        Action<string>? onClipboard,
        CancellationToken ct = default)
    {
        var typeBuf = new byte[1];
        int read = await stream.ReadAsync(typeBuf, ct).ConfigureAwait(false);
        if (read <= 0)
        {
            return false;
        }

        switch (typeBuf[0])
        {
            case ScrcpyPacketEncoder.DeviceMsgClipboard:
            {
                var lenBuf = new byte[4];
                await stream.ReadExactlyAsync(lenBuf, ct).ConfigureAwait(false);
                int length = BinaryPrimitives.ReadInt32BigEndian(lenBuf);
                if (length < 0 || length > MaxDeviceClipboardPayloadBytes)
                {
                    throw new IOException($"无效的剪贴板消息长度：{length}");
                }

                if (length == 0)
                {
                    onClipboard?.Invoke("");
                    return true;
                }

                var payload = new byte[length];
                await stream.ReadExactlyAsync(payload, ct).ConfigureAwait(false);
                string text = Encoding.UTF8.GetString(payload);
                onClipboard?.Invoke(text);
                return true;
            }
            case ScrcpyPacketEncoder.DeviceMsgAckClipboard:
            {
                var seqBuf = new byte[8];
                await stream.ReadExactlyAsync(seqBuf, ct).ConfigureAwait(false);
                return true;
            }
            case ScrcpyPacketEncoder.DeviceMsgUhidOutput:
            {
                var header = new byte[4];
                await stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
                int size = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
                if (size > 0)
                {
                    var skip = new byte[size];
                    await stream.ReadExactlyAsync(skip, ct).ConfigureAwait(false);
                }

                return true;
            }
            default:
                // Unknown device message framing cannot be skipped safely; close stream cleanly.
                return false;
        }
    }

    private void EnqueuePacket(byte[] packet)
    {
        if (!Connected)
        {
            throw new IOException("触控连接已断开");
        }

        Interlocked.Increment(ref _pendingWrites);
        if (!_outgoing.Writer.TryWrite(new WriteItem(packet, null)))
        {
            Interlocked.Decrement(ref _pendingWrites);
            throw new IOException("触控连接已断开");
        }
    }

    /// <summary>
    /// Coalesces consecutive TouchAction.Move packets for the same pointerId within a pending write burst
    /// so high-rate (500-1000Hz) mouse movements never queue stale positions behind ADB USB multiplex jitter.
    /// Down, Up, and all non-touch control messages preserve strict ordering and are never dropped.
    /// </summary>
    internal static List<WriteItem> CoalesceWriteBatch(IReadOnlyList<WriteItem> rawBatch)
    {
        if (rawBatch.Count <= 1)
        {
            return [.. rawBatch];
        }

        var result = new List<WriteItem>(rawBatch.Count);
        var activeMoveIndexByPointer = new Dictionary<long, int>();

        foreach (var item in rawBatch)
        {
            byte[] p = item.Payload;
            if (item.Completion == null &&
                p.Length == 32 &&
                p[0] == ScrcpyPacketEncoder.TypeInjectTouchEvent)
            {
                byte action = p[1];
                long pointerId = BinaryPrimitives.ReadInt64BigEndian(p.AsSpan(2));

                if (action == (byte)TouchAction.Move)
                {
                    if (activeMoveIndexByPointer.TryGetValue(pointerId, out int prevIdx))
                    {
                        result[prevIdx] = item;
                        continue;
                    }

                    activeMoveIndexByPointer[pointerId] = result.Count;
                    result.Add(item);
                    continue;
                }

                // Touch Down or Up acts as a barrier for that pointerId
                activeMoveIndexByPointer.Remove(pointerId);
                result.Add(item);
                continue;
            }

            result.Add(item);
        }

        return result;
    }

    private async Task WriteLoopAsync(CancellationToken ct)
    {
        try
        {
            var stream = _client?.GetStream();
            if (stream == null)
            {
                MarkDisconnected("触控连接未就绪");
                return;
            }

            var rawBatch = new List<WriteItem>(MaxBatchItems);
            byte[] sendBuffer = new byte[8192];

            while (await _outgoing.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                rawBatch.Clear();
                while (rawBatch.Count < MaxBatchItems && _outgoing.Reader.TryRead(out var item))
                {
                    Interlocked.Decrement(ref _pendingWrites);
                    rawBatch.Add(item);
                }

                if (rawBatch.Count == 0)
                {
                    continue;
                }

                var coalesced = CoalesceWriteBatch(rawBatch);
                int totalBytes = 0;
                foreach (var entry in coalesced)
                {
                    totalBytes += entry.Payload.Length;
                }

                if (sendBuffer.Length < totalBytes)
                {
                    sendBuffer = new byte[Math.Max(totalBytes, sendBuffer.Length * 2)];
                }

                int offset = 0;
                foreach (var entry in coalesced)
                {
                    Buffer.BlockCopy(entry.Payload, 0, sendBuffer, offset, entry.Payload.Length);
                    offset += entry.Payload.Length;
                }

                try
                {
                    await stream.WriteAsync(sendBuffer.AsMemory(0, totalBytes), ct).ConfigureAwait(false);
                    foreach (var entry in rawBatch)
                    {
                        entry.Completion?.TrySetResult();
                    }
                }
                catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
                {
                    var wrapped = new IOException("触控连接已断开", e);
                    foreach (var entry in rawBatch)
                    {
                        entry.Completion?.TrySetException(wrapped);
                    }

                    MarkDisconnected("触控连接已断开");
                    FailPendingWrites(wrapped);
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            FailPendingWrites(new IOException("触控连接已关闭"));
        }
        catch (Exception e)
        {
            MarkDisconnected(e.Message);
            FailPendingWrites(new IOException("触控连接已断开", e));
        }
    }

    private async Task DrainLoopAsync(CancellationToken ct)
    {
        try
        {
            var stream = _client?.GetStream();
            if (stream == null)
            {
                return;
            }

            while (!ct.IsCancellationRequested)
            {
                bool keepGoing = await ReadSingleDeviceMessageAsync(
                    stream,
                    text =>
                    {
                        try { ClipboardReceived?.Invoke(text); } catch { }
                    },
                    ct).ConfigureAwait(false);

                if (!keepGoing)
                {
                    break;
                }
            }
        }
        catch (Exception)
        {
        }
        finally
        {
            MarkDisconnected(FormatControlServerFailure(_lastServerError, "触控连接已断开"));
        }
    }

    private void MarkDisconnected(string reason)
    {
        if (Interlocked.Exchange(ref _connected, 0) == 1)
        {
            _outgoing.Writer.TryComplete();
            try
            {
                _sessionCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            Disconnected?.Invoke(reason);
        }
    }

    private void FailPendingWrites(Exception error)
    {
        while (_outgoing.Reader.TryRead(out var item))
        {
            Interlocked.Decrement(ref _pendingWrites);
            item.Completion?.TrySetException(error);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Volatile.Write(ref _connected, 0);
        _outgoing.Writer.TryComplete();
        FailPendingWrites(new IOException("触控连接已关闭"));

        try
        {
            _sessionCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            _client?.Dispose();
        }
        catch
        {
        }
        _client = null;

        if (_writerTask != null)
        {
            try { await _writerTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); } catch { }
        }

        if (_drainTask != null)
        {
            try { await _drainTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); } catch { }
        }

        _sessionCts?.Dispose();
        _sessionCts = null;

        try
        {
            _serverShellSocket?.Dispose();
        }
        catch
        {
        }
        _serverShellSocket = null;

        if (_serverProcess != null)
        {
            try
            {
                if (!_serverProcess.HasExited)
                {
                    _serverProcess.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                _serverProcess.Dispose();
                _serverProcess = null;
            }
        }

        string port = Interlocked.Exchange(ref _forwardedPort, "");
        if (port.Length > 0 && Serial.Length > 0)
        {
            try
            {
                await _adb.RunRawForDeviceAsync(
                    Serial,
                    ["forward", "--remove", "tcp:" + port],
                    CancellationToken.None,
                    TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

internal sealed class ScrcpyControlChannelFactory : IControlChannelFactory
{
    private readonly IAdbClient _adb;
    private readonly BundledToolsExtractor _tools;

    public ScrcpyControlChannelFactory(IAdbClient adb, BundledToolsExtractor tools)
    {
        _adb = adb;
        _tools = tools;
    }

    public async Task<IControlChannel> OpenAsync(string serial, bool stayAwake, CancellationToken ct = default)
    {
        string scrcpyExe = _tools.EnsureScrcpy();
        var channel = new ScrcpyControlChannel(_adb);
        await channel.OpenAsync(serial, scrcpyExe, stayAwake, ct).ConfigureAwait(false);
        return channel;
    }
}
