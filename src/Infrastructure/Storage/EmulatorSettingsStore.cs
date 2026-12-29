using System.Text;
using System.Text.Json;
using PhoneNotify.Domain;

namespace PhoneNotify.Infrastructure.Storage;

internal sealed class EmulatorSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _filePath;

    public EmulatorSettingsStore(string filePath)
    {
        _filePath = filePath;
    }

    public EmulatorSettings Load()
    {
        if (!File.Exists(_filePath))
        {
            return new EmulatorSettings();
        }

        try
        {
            string rawJson = File.ReadAllText(_filePath);
            var loaded = JsonSerializer.Deserialize<EmulatorSettings>(rawJson);
            if (loaded == null)
            {
                return new EmulatorSettings();
            }

            // Migrate legacy (< v2) low-bitrate configs OR v2 OpenGL/H.265 auto-migrated configs cleanly to v3 D3D11 + H.264 40Mbps Ultra-Clear!
            bool missingVersion = !rawJson.Contains("\"QualitySchemaVersion\"", StringComparison.Ordinal);
            if (missingVersion || loaded.QualitySchemaVersion < EmulatorSettings.CurrentQualitySchemaVersion)
            {
                if (missingVersion && loaded.VideoBitrateMbps <= 16)
                {
                    loaded.MaxVideoSize = 0;
                    loaded.VideoBitrateMbps = 40;
                    loaded.LowLatencyEncoder = false;
                }

                // Ensure reliable D3D11VA hardware zero-copy H.264 decode out-of-the-box (especially when physical screen is OFF!)
                loaded.VideoCodec = "h264";
                loaded.QualitySchemaVersion = EmulatorSettings.CurrentQualitySchemaVersion;
                loaded.Normalize();
                try { Save(loaded); } catch { }
                return loaded;
            }

            loaded.Normalize();
            return loaded;
        }
        catch
        {
            return new EmulatorSettings();
        }
    }

    public void Save(EmulatorSettings settings)
    {
        settings.Normalize();
        string? dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string temp = _filePath + ".tmp";
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(temp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temp, _filePath, overwrite: true);
    }
}
