namespace PhoneNotify.Infrastructure.Runtime;

internal sealed class AppPaths
{
    public string DataDirectory { get; }
    public string MessagesHistoryPath => Path.Combine(DataDirectory, "messages.jsonl");
    public string ScreenJournalPath => Path.Combine(DataDirectory, "screen-restore.json");
    public string EmulatorSettingsPath => Path.Combine(DataDirectory, "emulator-settings.json");
    public string PlatformToolsDirectory => Path.Combine(DataDirectory, "platform-tools");
    public string AdbExecutablePath => Path.Combine(PlatformToolsDirectory, "adb.exe");
    public string ScrcpyDirectory => Path.Combine(DataDirectory, "scrcpy-5.0.1");
    public string CapturesDirectory => Path.Combine(DataDirectory, "Captures");
    public string StreamLogPath => Path.Combine(DataDirectory, "stream-last.log");

    public AppPaths(string? dataDirectory = null)
    {
        DataDirectory = dataDirectory ?? Path.Combine(AppContext.BaseDirectory, "Data");
    }

    public string EnsureCapturesDirectory()
    {
        Directory.CreateDirectory(CapturesDirectory);
        return CapturesDirectory;
    }

    public string NewCaptureFile(string extension) =>
        Path.Combine(EnsureCapturesDirectory(), $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}{extension}");

    public string SmsExportPath(string serialHash12) =>
        Path.Combine(DataDirectory, $"全部短信-{serialHash12}.txt");

    public void MigrateLegacyDataIfPresent()
    {
        Directory.CreateDirectory(DataDirectory);
        string legacy = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PhoneNotify");

        if (!Directory.Exists(legacy))
        {
            return;
        }

        foreach (string file in Directory.GetFiles(legacy))
        {
            string name = Path.GetFileName(file);
            bool isTarget = name == "messages.jsonl" ||
                            (name.StartsWith("全部短信-", StringComparison.Ordinal) && Path.GetExtension(name) == ".txt");
            if (!isTarget)
            {
                continue;
            }

            string destination = Path.Combine(DataDirectory, name);
            if (!File.Exists(destination))
            {
                File.Copy(file, destination);
            }
        }
    }
}
