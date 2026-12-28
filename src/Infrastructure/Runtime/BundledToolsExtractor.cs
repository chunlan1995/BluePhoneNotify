using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace PhoneNotify.Infrastructure.Runtime;

internal sealed class BundledToolsExtractor
{
    private static readonly string[] AdbResources = ["adb.exe", "AdbWinApi.dll", "AdbWinUsbApi.dll"];

    private readonly AppPaths _paths;
    private readonly Assembly _assembly;
    private readonly object _scrcpyLock = new();
    private string? _cachedScrcpyPath;

    public BundledToolsExtractor(AppPaths paths, Assembly? assembly = null)
    {
        _paths = paths;
        _assembly = assembly ?? typeof(BundledToolsExtractor).Assembly;
    }

    public string EnsureAdb()
    {
        Directory.CreateDirectory(_paths.PlatformToolsDirectory);

        foreach (string name in AdbResources)
        {
            string destination = Path.Combine(_paths.PlatformToolsDirectory, name);
            using var resourceStream = _assembly.GetManifestResourceStream("PhoneNotify." + name)
                ?? throw new IOException($"缺少内置组件资源：{name}");

            if (File.Exists(destination) && MatchesResource(destination, resourceStream))
            {
                continue;
            }

            resourceStream.Position = 0;
            try
            {
                string temp = destination + ".tmp";
                using (var output = File.Create(temp))
                {
                    resourceStream.CopyTo(output);
                }

                File.Move(temp, destination, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && File.Exists(destination))
            {
                // adb.exe may already be running as a resident daemon; keep existing binary if present.
            }
        }

        return _paths.AdbExecutablePath;
    }

    public string EnsureScrcpy()
    {
        return EnsureScrcpyCore(overwriteExisting: false);
    }

    public void ForceRepairAll()
    {
        Directory.CreateDirectory(_paths.PlatformToolsDirectory);
        foreach (string name in AdbResources)
        {
            string destination = Path.Combine(_paths.PlatformToolsDirectory, name);
            using var resourceStream = _assembly.GetManifestResourceStream("PhoneNotify." + name)
                ?? throw new IOException($"缺少内置组件资源：{name}");

            // Skip overwriting if existing file already matches SHA-256 100% (avoids Win32 file-lock Access Denied!)
            try
            {
                if (File.Exists(destination) && MatchesResource(destination, resourceStream))
                {
                    continue;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (File.Exists(destination))
                {
                    continue;
                }
            }

            resourceStream.Position = 0;
            string temp = destination + ".tmp";
            try
            {
                using (var output = File.Create(temp))
                {
                    resourceStream.CopyTo(output);
                }

                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        File.Move(temp, destination, overwrite: true);
                        break;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 6)
                    {
                        Thread.Sleep(200);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && File.Exists(destination))
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        _ = EnsureScrcpyCore(overwriteExisting: false);
    }

    private string EnsureScrcpyCore(bool overwriteExisting)
    {
        lock (_scrcpyLock)
        {
            if (!overwriteExisting && _cachedScrcpyPath != null && File.Exists(_cachedScrcpyPath))
            {
                return _cachedScrcpyPath;
            }

            using var stream = _assembly.GetManifestResourceStream("PhoneNotify.scrcpy.zip")
                ?? throw new IOException("缺少内置投屏组件资源：scrcpy.zip");
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            ExtractMissing(zip, _paths.ScrcpyDirectory, overwriteExisting);

            _cachedScrcpyPath = Directory
                .GetFiles(_paths.ScrcpyDirectory, "scrcpy.exe", SearchOption.AllDirectories)
                .Single();
            return _cachedScrcpyPath;
        }
    }

    public static void ExtractMissing(ZipArchive zip, string directory, bool overwriteExisting = false)
    {
        string root = Path.GetFullPath(directory);
        if (!root.EndsWith(Path.DirectorySeparatorChar))
        {
            root += Path.DirectorySeparatorChar;
        }

        Directory.CreateDirectory(root);
        foreach (var entry in zip.Entries)
        {
            string fullPath = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("投屏组件包含无效路径");
            }

            if (entry.Name.Length == 0)
            {
                Directory.CreateDirectory(fullPath);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            if (overwriteExisting || !File.Exists(fullPath))
            {
                try
                {
                    entry.ExtractToFile(fullPath, overwrite: overwriteExisting);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && File.Exists(fullPath))
                {
                }
            }
        }
    }

    private static bool MatchesResource(string filePath, Stream resourceStream)
    {
        var fileInfo = new FileInfo(filePath);
        if (fileInfo.Length != resourceStream.Length)
        {
            return false;
        }

        resourceStream.Position = 0;
        byte[] expectedHash = SHA256.HashData(resourceStream);
        using var existing = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        byte[] actualHash = SHA256.HashData(existing);
        return expectedHash.SequenceEqual(actualHash);
    }
}
