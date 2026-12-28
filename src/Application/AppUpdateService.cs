using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace PhoneNotify.Application;

internal sealed record ReleaseUpdateInfo(
    string TagName,
    Version ParsedVersion,
    string Title,
    string ReleaseNotes,
    string HtmlUrl,
    string? SetupExeDownloadUrl,
    string? SetupExeFileName,
    long SetupExeSizeBytes,
    string? SumsDownloadUrl,
    DateTimeOffset? PublishedAt);

internal sealed record UpdateCheckResult(
    Version CurrentVersion,
    bool HasNewVersion,
    ReleaseUpdateInfo? LatestRelease,
    string StatusMessage);

internal sealed class AppUpdateService
{
    public const string RepoOwner = "chunlan1995";
    public const string RepoName = "BluePhoneNotify";
    public const string LatestApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string LatestWebRedirectUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";

    private static readonly HttpClient SharedHttp = CreateHttpClient();
    private readonly HttpMessageHandler? _customHandler;

    public Version CurrentVersion { get; }

    public AppUpdateService(Version? currentVersionOverride = null, HttpMessageHandler? handlerOverride = null)
    {
        CurrentVersion = NormalizeThreePartVersion(
            currentVersionOverride ?? Assembly.GetExecutingAssembly().GetName().Version ?? new Version(2, 0, 4));
        _customHandler = handlerOverride;
    }

    public static Version NormalizeThreePartVersion(Version v) =>
        new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build));

    public static bool TryParseReleaseTag(string? rawTag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(rawTag))
        {
            return false;
        }

        string clean = rawTag.Trim().TrimStart('v', 'V');
        int dash = clean.IndexOf('-');
        if (dash > 0)
        {
            clean = clean[..dash];
        }

        if (!Version.TryParse(clean, out var parsed) || parsed == null)
        {
            return false;
        }

        version = NormalizeThreePartVersion(parsed);
        return true;
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        using var client = _customHandler != null ? CreateHttpClient(_customHandler, disposeHandler: false) : null;
        var http = client ?? SharedHttp;

        ReleaseUpdateInfo? release = null;
        string? apiError = null;

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
            using var resp = await http.GetAsync(LatestApiUrl, timeoutCts.Token).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                string json = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                release = ParseGitHubReleaseJson(json);
            }
            else
            {
                apiError = $"GitHub API 返回 HTTP {(int)resp.StatusCode}";
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            apiError = ex.Message;
        }

        // Fallback to github.com/releases/latest 302 Location redirect when api.github.com is rate-limited or blocked
        if (release == null && _customHandler == null)
        {
            release = await TryProbeWebRedirectFallbackAsync(ct).ConfigureAwait(false);
        }

        if (release == null)
        {
            return new UpdateCheckResult(
                CurrentVersion,
                HasNewVersion: false,
                LatestRelease: null,
                $"暂无法获取 GitHub 最新版本信息（{apiError ?? "网络不可达"}）。");
        }

        bool newer = release.ParsedVersion > CurrentVersion;
        string msg = newer
            ? $"发现新版本 v{release.ParsedVersion}（当前 v{CurrentVersion}），支持一键下载并原地覆盖升级！"
            : $"当前已是最新版本 (v{CurrentVersion})。";

        return new UpdateCheckResult(CurrentVersion, newer, release, msg);
    }

    public static ReleaseUpdateInfo? ParseGitHubReleaseJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("tag_name", out var tagProp))
        {
            return null;
        }

        string tag = tagProp.GetString() ?? "";
        if (!TryParseReleaseTag(tag, out var parsedVer))
        {
            return null;
        }

        string title = root.TryGetProperty("name", out var nameProp) && !string.IsNullOrWhiteSpace(nameProp.GetString())
            ? nameProp.GetString()!
            : $"BluePhoneNotify {tag}";
        string body = root.TryGetProperty("body", out var bodyProp) ? (bodyProp.GetString() ?? "") : "";
        string htmlUrl = root.TryGetProperty("html_url", out var urlProp) && !string.IsNullOrWhiteSpace(urlProp.GetString())
            ? urlProp.GetString()!
            : ReleasesPageUrl;

        DateTimeOffset? published = null;
        if (root.TryGetProperty("published_at", out var pubProp) &&
            DateTimeOffset.TryParse(pubProp.GetString(), out var dto))
        {
            published = dto;
        }

        string? setupUrl = null;
        string? setupName = null;
        long setupSize = 0;
        string? sumsUrl = null;

        if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsProp.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                string dl = asset.TryGetProperty("browser_download_url", out var u) ? (u.GetString() ?? "") : "";
                long sz = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out long parsedSz) ? parsedSz : 0;

                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dl))
                {
                    continue;
                }

                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    name.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                {
                    setupUrl = dl;
                    setupName = name;
                    setupSize = sz;
                }
                else if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    sumsUrl = dl;
                }
            }
        }

        return new ReleaseUpdateInfo(
            tag,
            parsedVer,
            title,
            body,
            htmlUrl,
            setupUrl,
            setupName,
            setupSize,
            sumsUrl,
            published);
    }

    public async Task<string> DownloadAndVerifyInstallerAsync(
        ReleaseUpdateInfo release,
        IProgress<(int Percent, string Status)>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(release.SetupExeDownloadUrl))
        {
            throw new IOException("该版本 Release 未包含自动升级安装包 (Setup.exe)，请打开 Release 页面手动下载。");
        }

        using var client = _customHandler != null ? CreateHttpClient(_customHandler, disposeHandler: false) : null;
        var http = client ?? SharedHttp;

        string updateDir = Path.Combine(Path.GetTempPath(), "BluePhoneNotify-Update");
        Directory.CreateDirectory(updateDir);

        string fileName = !string.IsNullOrWhiteSpace(release.SetupExeFileName)
            ? Path.GetFileName(release.SetupExeFileName)
            : $"BluePhoneNotify-Setup-v{release.ParsedVersion}-win-x64.exe";
        string finalPath = Path.Combine(updateDir, fileName);
        string partPath = finalPath + ".part";

        if (File.Exists(partPath))
        {
            File.Delete(partPath);
        }

        progress?.Report((2, $"正在连接 GitHub 下载 {fileName} …"));

        using (var resp = await http.GetAsync(release.SetupExeDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            resp.EnsureSuccessStatusCode();
            long totalBytes = resp.Content.Headers.ContentLength ?? release.SetupExeSizeBytes;

            await using (var netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var fileStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                byte[] buffer = new byte[65536];
                long downloaded = 0;
                int lastReportedPct = -1;

                while (true)
                {
                    int read = await netStream.ReadAsync(buffer, ct).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    downloaded += read;

                    int pct = totalBytes > 0
                        ? (int)Math.Clamp(downloaded * 90L / totalBytes, 3, 92)
                        : 50;
                    if (pct != lastReportedPct)
                    {
                        lastReportedPct = pct;
                        double mbDone = downloaded / (1024.0 * 1024.0);
                        string sizeText = totalBytes > 0
                            ? $"{mbDone:F1} / {totalBytes / (1024.0 * 1024.0):F1} MB"
                            : $"{mbDone:F1} MB";
                        progress?.Report((pct, $"正在下载更新包：{sizeText}"));
                    }
                }
            }
        }

        // 1. Validate PE executable header ('MZ') so truncated or captive-portal HTML responses are rejected
        progress?.Report((94, "正在校验安装包完整性与数字哈希…"));
        var fileInfo = new FileInfo(partPath);
        if (fileInfo.Length < 64 * 1024)
        {
            File.Delete(partPath);
            throw new IOException("下载的更新包体积异常，可能网络中断，请重试。");
        }

        byte[] header = new byte[2];
        await using (var check = new FileStream(partPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            _ = await check.ReadAsync(header, ct).ConfigureAwait(false);
        }

        if (header[0] != (byte)'M' || header[1] != (byte)'Z')
        {
            File.Delete(partPath);
            throw new IOException("下载的文件不是有效的 Windows 可执行安装程序。");
        }

        // 2. Verify SHA-256 against SHA256SUMS.txt when published alongside release
        if (!string.IsNullOrWhiteSpace(release.SumsDownloadUrl))
        {
            string? expectedSha = await TryFetchExpectedSha256Async(http, release.SumsDownloadUrl, fileName, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(expectedSha))
            {
                await using var hashStream = new FileStream(partPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                byte[] actualBytes = await SHA256.HashDataAsync(hashStream, ct).ConfigureAwait(false);
                string actualSha = Convert.ToHexString(actualBytes).ToLowerInvariant();
                if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                {
                    hashStream.Close();
                    File.Delete(partPath);
                    throw new IOException("安装包 SHA-256 校验不匹配，已拦截安装，请重试下载。");
                }
            }
        }

        File.Move(partPath, finalPath, overwrite: true);
        progress?.Report((100, "✓ 更新包校验通过，正在启动原地覆盖升级…"));
        return finalPath;
    }

    public static void LaunchInPlaceOverwriteInstaller(string installerExePath, string? targetDirectoryOverride = null)
    {
        string installDir = targetDirectoryOverride
            ?? Path.GetDirectoryName(Environment.ProcessPath)
            ?? AppContext.BaseDirectory;
        installDir = Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        var psi = new ProcessStartInfo(installerExePath)
        {
            WorkingDirectory = Path.GetTempPath(),
            UseShellExecute = false
        };
        psi.ArgumentList.Add("--silent");
        psi.ArgumentList.Add($"--dir={installDir}");
        psi.ArgumentList.Add($"--wait-pid={Environment.ProcessId}");
        psi.ArgumentList.Add("--preserve-shortcuts");

        _ = Process.Start(psi) ?? throw new IOException("无法启动升级安装程序。");
    }

    private static async Task<string?> TryFetchExpectedSha256Async(HttpClient http, string sumsUrl, string fileName, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            string sumsText = await http.GetStringAsync(sumsUrl, cts.Token).ConfigureAwait(false);
            return ParseExpectedSha256(sumsText, fileName);
        }
        catch
        {
            return null;
        }
    }

    public static string? ParseExpectedSha256(string sumsText, string targetFileName)
    {
        if (string.IsNullOrWhiteSpace(sumsText) || string.IsNullOrWhiteSpace(targetFileName))
        {
            return null;
        }

        foreach (string rawLine in sumsText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = rawLine.Trim().Split([' ', '\t', '*'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 &&
                parts[0].Length == 64 &&
                string.Equals(Path.GetFileName(parts[^1]), targetFileName, StringComparison.OrdinalIgnoreCase))
            {
                return parts[0].ToLowerInvariant();
            }
        }

        return null;
    }

    private static async Task<ReleaseUpdateInfo?> TryProbeWebRedirectFallbackAsync(CancellationToken ct)
    {
        try
        {
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var client = CreateHttpClient(handler, disposeHandler: true);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));

            using var req = new HttpRequestMessage(HttpMethod.Head, LatestWebRedirectUrl);
            using var resp = await client.SendAsync(req, cts.Token).ConfigureAwait(false);
            string? loc = resp.Headers.Location?.ToString();
            if (string.IsNullOrWhiteSpace(loc))
            {
                return null;
            }

            const string marker = "/releases/tag/";
            int idx = loc.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                return null;
            }

            string tag = Uri.UnescapeDataString(loc[(idx + marker.Length)..].Trim('/'));
            if (!TryParseReleaseTag(tag, out var ver))
            {
                return null;
            }

            string cleanVer = ver.ToString(3);
            string setupName = $"BluePhoneNotify-Setup-v{cleanVer}-win-x64.exe";
            string baseDownload = $"https://github.com/{RepoOwner}/{RepoName}/releases/download/{tag}";

            return new ReleaseUpdateInfo(
                tag,
                ver,
                $"BluePhoneNotify {tag}",
                "通过 GitHub Releases 直连通道检测到新版本，点击「立即下载并覆盖更新」即可原地升级并保留全部 Data 数据。",
                $"https://github.com/{RepoOwner}/{RepoName}/releases/tag/{tag}",
                $"{baseDownload}/{setupName}",
                setupName,
                0,
                $"{baseDownload}/SHA256SUMS.txt",
                null);
        }
        catch
        {
            return null;
        }
    }

    private static HttpClient CreateHttpClient(HttpMessageHandler? handler = null, bool disposeHandler = true)
    {
        var client = handler != null
            ? new HttpClient(handler, disposeHandler)
            : new HttpClient(new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                ConnectTimeout = TimeSpan.FromSeconds(8)
            });
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("BluePhoneNotify", "2.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }
}
