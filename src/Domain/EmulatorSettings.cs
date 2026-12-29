namespace PhoneNotify.Domain;

internal sealed record EmulatorStreamOptions(
    bool AudioEnabled = true,
    string AudioCodec = "raw",
    int AudioBufferMs = 15,
    int MaxFps = 90,
    int MaxVideoSize = 0,
    int VideoBitrateMbps = 40,
    string VideoCodec = "h265",
    bool LowLatencyEncoder = false,
    int AdbServerPort = 5037,
    bool AdbUseLibUsb = false,
    string AdbServerHost = "127.0.0.1",
    bool UseAdbShim = false,
    bool ForceAdbForward = false,
    bool MipmapSharpRender = true)
{
    public static EmulatorStreamOptions Default { get; } = new();
}

internal sealed class EmulatorSettings
{
    public const int CurrentQualitySchemaVersion = 2;

    public static readonly int[] SupportedFps = [60, 90, 120];
    public static readonly int[] SupportedMaxSizes = [0, 1920, 1600, 1280];
    public static readonly int[] SupportedBitratesMbps = [16, 24, 36, 48, 64];
    public static readonly string[] SupportedCodecs = ["h265", "h264"];
    public static readonly string[] SupportedAudioCodecs = ["raw", "opus"];

    public int QualitySchemaVersion { get; set; } = CurrentQualitySchemaVersion;

    public bool AudioEnabled { get; set; } = true;
    public string AudioCodec { get; set; } = "raw";
    public int AudioBufferMs { get; set; } = 15;

    public int MaxFps { get; set; } = 90;
    public int MaxVideoSize { get; set; } = 0;
    public int VideoBitrateMbps { get; set; } = 40;
    public string VideoCodec { get; set; } = "h265";
    public bool LowLatencyEncoder { get; set; }
    public bool MipmapSharpRender { get; set; } = true;

    public bool AlwaysOnTop { get; set; }
    public bool AutoSnapAspectRatio { get; set; } = true;
    public bool ShowKeyHintsInPlay { get; set; } = true;
    public int KeyHintOpacityPercent { get; set; } = 38;

    public bool RightClickBackInBrowse { get; set; } = true;
    public bool SyncClipboardFromPhone { get; set; } = true;
    public bool TouchScrollFallback { get; set; }

    // Default to native Windows WinUSB backend (ADB_LIBUSB=0) and non-destructive sharing of any existing host ADB server / Universal ADB Service!
    public bool PreferSharedAdb { get; set; } = true;
    public bool AdbUseLibUsb { get; set; }
    public string AdbServerHost { get; set; } = "127.0.0.1";
    public int AdbServerPort { get; set; } = 5037;

    public EmulatorStreamOptions ToStreamOptions()
    {
        Normalize();
        return new EmulatorStreamOptions(
            AudioEnabled,
            AudioCodec,
            AudioBufferMs,
            MaxFps,
            MaxVideoSize,
            VideoBitrateMbps,
            VideoCodec,
            LowLatencyEncoder,
            AdbServerPort,
            AdbUseLibUsb,
            AdbServerHost,
            MipmapSharpRender: MipmapSharpRender);
    }

    public void Normalize()
    {
        string audioCodec = (AudioCodec ?? "raw").Trim().ToLowerInvariant();
        AudioCodec = SupportedAudioCodecs.Contains(audioCodec) ? audioCodec : "raw";
        AudioBufferMs = Math.Clamp(AudioBufferMs <= 0 ? 15 : AudioBufferMs, 10, 120);

        if (!SupportedFps.Contains(MaxFps))
        {
            MaxFps = Math.Clamp(MaxFps, 30, 240);
        }

        if (MaxVideoSize < 0)
        {
            MaxVideoSize = 1600;
        }
        else if (MaxVideoSize > 0 && MaxVideoSize < 640)
        {
            MaxVideoSize = 1280;
        }

        if (!SupportedBitratesMbps.Contains(VideoBitrateMbps))
        {
            VideoBitrateMbps = Math.Clamp(VideoBitrateMbps, 4, 96);
        }

        string codec = (VideoCodec ?? "h265").Trim().ToLowerInvariant();
        VideoCodec = SupportedCodecs.Contains(codec) ? codec : "h265";
        KeyHintOpacityPercent = Math.Clamp(KeyHintOpacityPercent, 15, 85);
        AdbServerHost = string.IsNullOrWhiteSpace(AdbServerHost) ? "127.0.0.1" : AdbServerHost.Trim();
        AdbServerPort = AdbServerPort is >= 1 and <= 65535 ? AdbServerPort : 5037;
    }

    public EmulatorSettings Clone() => new()
    {
        QualitySchemaVersion = QualitySchemaVersion,
        AudioEnabled = AudioEnabled,
        AudioCodec = AudioCodec,
        AudioBufferMs = AudioBufferMs,
        MaxFps = MaxFps,
        MaxVideoSize = MaxVideoSize,
        VideoBitrateMbps = VideoBitrateMbps,
        VideoCodec = VideoCodec,
        LowLatencyEncoder = LowLatencyEncoder,
        MipmapSharpRender = MipmapSharpRender,
        AlwaysOnTop = AlwaysOnTop,
        AutoSnapAspectRatio = AutoSnapAspectRatio,
        ShowKeyHintsInPlay = ShowKeyHintsInPlay,
        KeyHintOpacityPercent = KeyHintOpacityPercent,
        RightClickBackInBrowse = RightClickBackInBrowse,
        SyncClipboardFromPhone = SyncClipboardFromPhone,
        TouchScrollFallback = TouchScrollFallback,
        PreferSharedAdb = PreferSharedAdb,
        AdbUseLibUsb = AdbUseLibUsb,
        AdbServerHost = AdbServerHost,
        AdbServerPort = AdbServerPort
    };
}
