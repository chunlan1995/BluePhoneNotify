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
            var loaded = JsonSerializer.Deserialize<EmulatorSettings>(File.ReadAllText(_filePath));
            if (loaded == null)
            {
                return new EmulatorSettings();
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
