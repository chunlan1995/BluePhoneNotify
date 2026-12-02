using System.Diagnostics;
using System.Net.Sockets;
using System.Threading.Channels;
using PhoneNotify.Domain;
using PhoneNotify.Infrastructure.Adb;
using PhoneNotify.Infrastructure.Runtime;

namespace PhoneNotify.Infrastructure.Scrcpy;

internal sealed class ScrcpyControlChannel : IControlChannel
{
    private const string RemoteServerJar = "/data/local/tmp/phonenotify-control.jar";
    private const int DropMoveThreshold = 128;

    private readonly record struct WriteItem(byte[] Payload, TaskCompletionSource? Completion);

    private readonly IAdbClient _adb;
    private readonly Channel<WriteItem> _outgoing = Channel.CreateUnbounded<WriteItem>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    private TcpClient? _client;
    private Process? _serverProcess;
    private string _forwardedPort = "";
    private CancellationTokenSource? _sessionCts;
    private Task? _writerTask;
    private Task? _drainTask;

    private int _connected;
    private int _disposed;
    private int _pendingWrites;

    public string Serial { get; private set; } = "";
    public bool Connected => Volatile.Read(ref _connected) == 1 && Volatile.Read(ref _disposed) == 0;
    public event Action<string>? Disconnected;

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
            string serverCmd =
                $"CLASSPATH={RemoteServerJar} app_process / com.genymobile.scrcpy.Server 5.0.1 " +
                $"scid={scid} video=false audio=false control=true tunnel_forward=true " +
                $"send_device_meta=false send_dummy_byte=true clipboard_autosync=false " +
                $"power_on=false stay_awake={(stayAwake ? "true" : "false")} keep_active=true";

            _serverProcess = _adb.StartProcess("-s", serial, "shell", serverCmd);
            _ = _serverProcess.StandardOutput.ReadToEndAsync();
            _ = _serverProcess.StandardError.ReadToEndAsync();

            var deadline = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                if (_serverProcess.HasExited)
                {
                    throw new IOException("手机触控服务启动失败。");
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

            throw new IOException("连接触控服务超时。");
        }
        catch
        {
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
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

        byte[] packet = ScrcpyPacketEncoder.Touch(pointerId, action, point.X, point.Y, screenSize.Width, screenSize.Height);
        Interlocked.Increment(ref _pendingWrites);
        if (!_outgoing.Writer.TryWrite(new WriteItem(packet, null)))
        {
            Interlocked.Decrement(ref _pendingWrites);
            throw new IOException("触控连接已断开");
        }
    }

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

            await foreach (var item in _outgoing.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                Interlocked.Decrement(ref _pendingWrites);
                try
                {
                    await stream.WriteAsync(item.Payload, ct).ConfigureAwait(false);
                    item.Completion?.TrySetResult();
                }
                catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
                {
                    var wrapped = new IOException("触控连接已断开", e);
                    item.Completion?.TrySetException(wrapped);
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

            var buffer = new byte[256];
            while (!ct.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read <= 0)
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
            MarkDisconnected("触控连接已断开");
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
