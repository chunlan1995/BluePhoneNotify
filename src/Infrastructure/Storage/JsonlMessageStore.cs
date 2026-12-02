using System.Text;
using System.Text.Json;
using PhoneNotify.Domain;

namespace PhoneNotify.Infrastructure.Storage;

internal sealed record MessageHistoryLoadResult(
    IReadOnlyList<PhoneMessage> Messages,
    int DamagedLineCount,
    string? QuarantinedTailPath,
    string? RepairError);

internal sealed class JsonlMessageStore : IDisposable
{
    private readonly string _historyPath;
    private readonly SemaphoreSlim _ioGate = new(1, 1);

    public JsonlMessageStore(string historyPath)
    {
        _historyPath = historyPath;
    }

    public async Task<MessageHistoryLoadResult> LoadAsync(CancellationToken ct = default)
    {
        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => LoadSync(), ct).ConfigureAwait(false);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public async Task<string?> RepairTailAsync(CancellationToken ct = default)
    {
        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => RepairTail(_historyPath), ct).ConfigureAwait(false);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public Task<string?> AppendAsync(PhoneMessage item, CancellationToken ct = default) =>
        AppendBatchAsync([item], ct);

    public async Task<string?> AppendBatchAsync(IReadOnlyList<PhoneMessage> items, CancellationToken ct = default)
    {
        if (items.Count == 0)
        {
            return null;
        }

        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => AppendBatchSync(_historyPath, items), ct).ConfigureAwait(false);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    private MessageHistoryLoadResult LoadSync()
    {
        string? quarantinedPath = null;
        string? repairError = null;
        try
        {
            quarantinedPath = RepairTail(_historyPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            repairError = e.Message;
        }

        var messages = new List<PhoneMessage>();
        int damaged = 0;

        if (File.Exists(_historyPath))
        {
            using var stream = new FileStream(_historyPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is string line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                try
                {
                    var item = JsonSerializer.Deserialize<PhoneMessage>(line);
                    if (item != null && !string.IsNullOrEmpty(item.Id))
                    {
                        messages.Add(item);
                    }
                    else
                    {
                        damaged++;
                    }
                }
                catch (JsonException)
                {
                    damaged++;
                }
            }
        }

        return new MessageHistoryLoadResult(messages, damaged, quarantinedPath, repairError);
    }

    public static string? RepairTail(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        // Healthy files ending with '\n' do not require write access.
        using (var existing = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            if (existing.Length == 0)
            {
                return null;
            }

            existing.Position = existing.Length - 1;
            if (existing.ReadByte() == '\n')
            {
                return null;
            }
        }

        using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        return RepairTailStream(file, path);
    }

    public static string? AppendBatchSync(string path, IReadOnlyList<PhoneMessage> items)
    {
        if (items.Count == 0)
        {
            return null;
        }

        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        string? recovered = RepairTailStream(file, path);
        file.Position = file.Length;

        var builder = new StringBuilder(items.Count * 256);
        foreach (var item in items)
        {
            builder.Append(JsonSerializer.Serialize(item));
            builder.Append(Environment.NewLine);
        }

        byte[] bytes = Encoding.UTF8.GetBytes(builder.ToString());
        file.Write(bytes);
        file.Flush(flushToDisk: true);
        return recovered;
    }

    private static string? RepairTailStream(FileStream file, string path)
    {
        if (file.Length == 0)
        {
            return null;
        }

        file.Position = file.Length - 1;
        if (file.ReadByte() == '\n')
        {
            return null;
        }

        long start = 0;
        long end = file.Length;
        var buffer = new byte[4096];
        while (end > 0)
        {
            int count = (int)Math.Min(buffer.Length, end);
            file.Position = end - count;
            file.ReadExactly(buffer.AsSpan(0, count));
            int newline = Array.LastIndexOf(buffer, (byte)'\n', count - 1, count);
            if (newline >= 0)
            {
                start = end - count + newline + 1;
                break;
            }

            end -= count;
        }

        file.Position = start;
        var tail = new byte[checked((int)(file.Length - start))];
        file.ReadExactly(tail);

        bool complete = false;
        try
        {
            string decoded = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString(tail)
                .TrimStart('\uFEFF');
            var item = JsonSerializer.Deserialize<PhoneMessage>(decoded);
            complete = item != null && !string.IsNullOrEmpty(item.Id);
        }
        catch (Exception e) when (e is JsonException or DecoderFallbackException)
        {
        }

        if (complete)
        {
            file.Position = file.Length;
            file.Write(Encoding.UTF8.GetBytes(Environment.NewLine));
            file.Flush(flushToDisk: true);
            return null;
        }

        string backup = $"{path}.damaged-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}";
        // Persist original bytes durably before truncating the interrupted record.
        using (var saved = new FileStream(backup, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
        {
            saved.Write(tail);
            saved.Flush(flushToDisk: true);
        }

        file.SetLength(start);
        file.Flush(flushToDisk: true);
        return backup;
    }

    public void Dispose()
    {
        _ioGate.Dispose();
    }
}
