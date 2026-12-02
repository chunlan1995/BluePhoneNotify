using System.Text.Json;

namespace PhoneNotify.Infrastructure.Storage;

/// <summary>
/// Persists pending physical screen restorations (serial -> isLegacyDisplayManagerOverride).
/// Resilient to corrupted JSON files by quarantining damaged contents instead of crashing loops.
/// </summary>
internal sealed class ScreenJournalStore
{
    private readonly string _journalPath;

    public ScreenJournalStore(string journalPath)
    {
        _journalPath = journalPath;
    }

    public Dictionary<string, bool> Load()
    {
        var result = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (!File.Exists(_journalPath))
        {
            return result;
        }

        string raw = File.ReadAllText(_journalPath);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return result;
        }

        try
        {
            using var json = JsonDocument.Parse(raw);
            if (json.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in json.RootElement.EnumerateArray())
                {
                    string? serial = item.GetString();
                    if (!string.IsNullOrWhiteSpace(serial))
                    {
                        result[serial] = true;
                    }
                }
            }
            else if (json.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in json.RootElement.EnumerateObject())
                {
                    result[prop.Name] = prop.Value.ValueKind == JsonValueKind.True;
                }
            }
            else
            {
                QuarantineCorruptFile();
            }
        }
        catch (JsonException)
        {
            QuarantineCorruptFile();
        }

        return result;
    }

    public void Save(IReadOnlyDictionary<string, bool> pending)
    {
        string? directory = Path.GetDirectoryName(_journalPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string temp = _journalPath + ".tmp";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(JsonSerializer.SerializeToUtf8Bytes(pending));
            file.Flush(flushToDisk: true);
        }

        File.Move(temp, _journalPath, overwrite: true);
    }

    private void QuarantineCorruptFile()
    {
        try
        {
            string backup = $"{_journalPath}.damaged-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}";
            File.Move(_journalPath, backup, overwrite: false);
        }
        catch (IOException)
        {
        }
    }
}
