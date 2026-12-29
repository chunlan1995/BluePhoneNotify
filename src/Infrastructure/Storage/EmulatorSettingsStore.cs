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

            // Note: JsonSerializer sets QualitySchemaVersion to property initializer (2) unless explicitly missing in legacy JSON;
            // check rawJson for "QualitySchemaVersion" so legacy low-bitrate configs (12-16Mbps H.264) auto-upgrade once to Ultra-Clear!
            if (!rawJson.Contains("\"QualitySchemaVersion\"", StringComparison.Ordinal))
            {
                if (loaded.VideoBitrateMbps <= 16)
                {
                    loaded.MaxVideoSize = 0;
                    loaded.VideoBitrateMbps = 40;
                    loaded.VideoCodec = "h265";
                    loaded.LowLatencyEncoder = false;
                }

                loaded.MipmapSharpRender = true;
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
