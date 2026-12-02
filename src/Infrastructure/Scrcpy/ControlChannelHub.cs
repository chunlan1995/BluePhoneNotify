namespace PhoneNotify.Infrastructure.Scrcpy;

/// <summary>
/// Maintains a single shared scrcpy control channel per device, ref-counted by role
/// (PhysicalScreen and Workbench), eliminating duplicate scrcpy-server instances and
/// stay_awake conflicts while keeping physical screen control alive across workbench disconnects.
/// </summary>
internal sealed class ControlChannelHub : IAsyncDisposable
{
    private sealed class Entry
    {
        public required IControlChannel Channel { get; init; }
        public HashSet<ScrcpyChannelRole> Roles { get; } = [];
    }

    private readonly IControlChannelFactory _factory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private int _disposed;

    public ControlChannelHub(IControlChannelFactory factory)
    {
        _factory = factory;
    }

    public async Task<IControlChannel> AcquireAsync(
        string serial,
        ScrcpyChannelRole role,
        bool stayAwake,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            if (_entries.TryGetValue(serial, out var existing))
            {
                if (existing.Channel.Connected)
                {
                    existing.Roles.Add(role);
                    return existing.Channel;
                }

                _entries.Remove(serial);
                await DisposeQuietlyAsync(existing.Channel).ConfigureAwait(false);
            }

            var channel = await _factory.OpenAsync(serial, stayAwake, ct).ConfigureAwait(false);
            var entry = new Entry { Channel = channel };
            entry.Roles.Add(role);
            _entries[serial] = entry;
            return channel;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ReleaseAsync(string serial, ScrcpyChannelRole role)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        IControlChannel? toDispose = null;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0 || !_entries.TryGetValue(serial, out var entry))
            {
                return;
            }

            entry.Roles.Remove(role);
            if (entry.Roles.Count == 0 || !entry.Channel.Connected)
            {
                _entries.Remove(serial);
                toDispose = entry.Channel;
            }
        }
        finally
        {
            _gate.Release();
        }

        if (toDispose != null)
        {
            await DisposeQuietlyAsync(toDispose).ConfigureAwait(false);
        }
    }

    public async Task<bool> HasActiveLeaseAsync(string serial, ScrcpyChannelRole role)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return Volatile.Read(ref _disposed) == 0 &&
                   _entries.TryGetValue(serial, out var entry) &&
                   entry.Channel.Connected &&
                   entry.Roles.Contains(role);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task PruneDisconnectedAsync(IReadOnlySet<string> connectedSerials)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var stale = new List<IControlChannel>();

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            foreach (string serial in _entries.Keys.ToArray())
            {
                var entry = _entries[serial];
                if (!connectedSerials.Contains(serial) || !entry.Channel.Connected)
                {
                    _entries.Remove(serial);
                    stale.Add(entry.Channel);
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        foreach (var channel in stale)
        {
            await DisposeQuietlyAsync(channel).ConfigureAwait(false);
        }
    }

    public async Task ReleaseAllForRoleAsync(ScrcpyChannelRole role)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var toDispose = new List<IControlChannel>();

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            foreach (string serial in _entries.Keys.ToArray())
            {
                var entry = _entries[serial];
                entry.Roles.Remove(role);
                if (entry.Roles.Count == 0 || !entry.Channel.Connected)
                {
                    _entries.Remove(serial);
                    toDispose.Add(entry.Channel);
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        foreach (var channel in toDispose)
        {
            await DisposeQuietlyAsync(channel).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        List<IControlChannel> all;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            all = _entries.Values.Select(e => e.Channel).ToList();
            _entries.Clear();
        }
        finally
        {
            _gate.Release();
        }

        foreach (var channel in all)
        {
            await DisposeQuietlyAsync(channel).ConfigureAwait(false);
        }

        _gate.Dispose();
    }

    private static async Task DisposeQuietlyAsync(IControlChannel channel)
    {
        try
        {
            await channel.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
        }
    }
}
