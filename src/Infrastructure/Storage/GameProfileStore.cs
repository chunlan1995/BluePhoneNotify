using System.Text;
using System.Text.Json;
using PhoneNotify.Domain;

namespace PhoneNotify.Infrastructure.Storage;

internal sealed class GameProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly (string Id, string DefaultDisplayName, bool DefaultFps)[] BuiltInProfiles =
    [
        ("default", "Default 默认", true),
        ("arena", "FPS 默认", true),
        ("maplestory", "通用默认", false)
    ];

    private readonly string _dataDirectory;

    public GameProfileStore(string dataDirectory)
    {
        _dataDirectory = dataDirectory;
    }

    public List<GameProfileDescriptor> ListProfiles()
    {
        var list = new List<GameProfileDescriptor>();
        var knownIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (id, defaultName, defaultFps) in BuiltInProfiles)
        {
            string filePath = GetPath(id);
            string displayName = TryReadDisplayName(filePath) ?? defaultName;
            list.Add(new GameProfileDescriptor(id, displayName, filePath, defaultFps));
            knownIds.Add(id);
        }

        if (Directory.Exists(_dataDirectory))
        {
            foreach (string file in Directory.GetFiles(_dataDirectory, "mapping-*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                string fileName = Path.GetFileNameWithoutExtension(file);
                if (!fileName.StartsWith("mapping-", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string id = fileName["mapping-".Length..];
                if (string.IsNullOrWhiteSpace(id) || !knownIds.Add(id))
                {
                    continue;
                }

                string displayName = TryReadDisplayName(file) ?? id;
                list.Add(new GameProfileDescriptor(id, displayName, file, DefaultFps: true));
            }
        }

        return list;
    }

    public GameProfile Load(GameProfileDescriptor descriptor)
    {
        string targetPath = descriptor.FilePath;
        if (!File.Exists(targetPath) && string.Equals(descriptor.Id, "default", StringComparison.OrdinalIgnoreCase))
        {
            // Seed initial Default profile from user's existing mapping-arena.json if present
            string legacyArena = GetPath("arena");
            if (File.Exists(legacyArena))
            {
                targetPath = legacyArena;
            }
        }

        if (!File.Exists(targetPath))
        {
            return GameProfile.CreateDefault(descriptor.DefaultFps, descriptor.DisplayName);
        }

        var loaded = JsonSerializer.Deserialize<GameProfile>(File.ReadAllText(targetPath))
            ?? throw new IOException("配置文件为空。");
        loaded.Validate();
        loaded.DisplayName = targetPath == descriptor.FilePath
            ? (loaded.DisplayName ?? descriptor.DisplayName)
            : descriptor.DisplayName;
        return loaded;
    }

    public GameProfileDescriptor SaveAsDefault(GameProfile profile)
    {
        var copy = profile.Clone();
        string defaultPath = GetPath("default");
        string displayName = TryReadDisplayName(defaultPath) ?? "Default 默认";
        copy.DisplayName = displayName;

        var descriptor = new GameProfileDescriptor("default", displayName, defaultPath, copy.Fps);
        Save(descriptor, copy);
        return descriptor;
    }

    public void Save(GameProfileDescriptor descriptor, GameProfile profile)
    {
        profile.Validate();
        Directory.CreateDirectory(_dataDirectory);

        string temp = descriptor.FilePath + ".tmp";
        string json = JsonSerializer.Serialize(profile, JsonOptions);
        File.WriteAllText(temp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temp, descriptor.FilePath, overwrite: true);
    }

    public GameProfileDescriptor Create(string displayName, GameProfile? template = null)
    {
        string trimmed = displayName.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new IOException("方案名称不能为空。");
        }

        string id = CreateUniqueId(trimmed);
        string filePath = GetPath(id);
        var profile = template?.Clone() ?? GameProfile.CreateDefault(fps: true, displayName: trimmed);
        profile.DisplayName = trimmed;

        var descriptor = new GameProfileDescriptor(id, trimmed, filePath, profile.Fps);
        Save(descriptor, profile);
        return descriptor;
    }

    public GameProfileDescriptor Rename(GameProfileDescriptor descriptor, string newDisplayName, GameProfile currentProfile)
    {
        string trimmed = newDisplayName.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new IOException("方案名称不能为空。");
        }

        currentProfile.DisplayName = trimmed;
        var updated = descriptor with { DisplayName = trimmed };
        Save(updated, currentProfile);
        return updated;
    }

    public void Delete(GameProfileDescriptor descriptor)
    {
        if (IsBuiltIn(descriptor.Id))
        {
            throw new IOException("内置默认方案不支持删除，但可自由编辑保存或新建自定义方案。");
        }

        if (File.Exists(descriptor.FilePath))
        {
            File.Delete(descriptor.FilePath);
        }
    }

    public static bool IsBuiltIn(string id) =>
        BuiltInProfiles.Any(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    private string GetPath(string id) => Path.Combine(_dataDirectory, $"mapping-{id}.json");

    private string CreateUniqueId(string displayName)
    {
        var slug = new StringBuilder();
        foreach (char c in displayName)
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                slug.Append(char.ToLowerInvariant(c));
            }
            else if (c is ' ' or '-' or '_' && slug.Length > 0 && slug[^1] != '-')
            {
                slug.Append('-');
            }
        }

        string baseId = slug.ToString().Trim('-');
        if (baseId.Length == 0)
        {
            baseId = "custom";
        }

        if (!IsBuiltIn(baseId) && !File.Exists(GetPath(baseId)))
        {
            return baseId;
        }

        return $"{baseId}-{Guid.NewGuid().ToString("N")[..6]}";
    }

    private static string? TryReadDisplayName(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(filePath));
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("DisplayName", out var prop) &&
                prop.ValueKind == JsonValueKind.String)
            {
                string? name = prop.GetString()?.Trim();
                if (!string.IsNullOrEmpty(name))
                {
                    return name;
                }
            }
        }
        catch
        {
        }

        return null;
    }
}
