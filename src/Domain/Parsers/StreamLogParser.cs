using System.Text.RegularExpressions;

namespace PhoneNotify.Domain.Parsers;

internal static partial class StreamLogParser
{
    [GeneratedRegex(@"\bINFO:\s+Texture(?: \([^)]*\))?:\s*(\d{1,5})x(\d{1,5})\s*$")]
    private static partial Regex TextureSizeRegex();

    /// <summary>
    /// Returns 1 for landscape, 0 for portrait, or -1 if the line does not report a valid non-square texture size.
    /// </summary>
    public static int ParseOrientation(string line)
    {
        var match = TextureSizeRegex().Match(line);
        if (!match.Success ||
            !int.TryParse(match.Groups[1].Value, out int width) ||
            !int.TryParse(match.Groups[2].Value, out int height) ||
            width <= 0 || height <= 0 ||
            width > ushort.MaxValue || height > ushort.MaxValue ||
            width == height)
        {
            return -1;
        }

        return width > height ? 1 : 0;
    }
}

internal static class MessageQuery
{
    public static List<PhoneMessage> Filter(
        IEnumerable<PhoneMessage> source,
        string? query,
        MessageCategory category = MessageCategory.All)
    {
        string trimmed = query?.Trim() ?? "";

        return source
            .Where(m => category switch
            {
                MessageCategory.Sms => m.IsSms,
                MessageCategory.Notification => m.IsNotification,
                _ => true
            })
            .Where(m => trimmed.Length == 0 ||
                        m.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                        m.Body.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                        m.Kind.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                        m.Device.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.Time)
            .ThenBy(m => m.Id, StringComparer.Ordinal)
            .ToList();
    }
}

internal static class AndroidPathRules
{
    public static string QuoteShell(string value) =>
        "'" + value.Replace("'", "'\"'\"'") + "'";

    public static string ValidateSharedPath(string path)
    {
        string normalized = path.Trim().TrimEnd('/');
        if (normalized != "/sdcard" && !normalized.StartsWith("/sdcard/", StringComparison.Ordinal))
        {
            throw new IOException("请使用 /sdcard 下的共享存储路径。");
        }

        if (normalized.Split('/').Any(segment => segment is "." or "..") ||
            normalized.Any(c => c is '\0' or '\r' or '\n'))
        {
            throw new IOException("无效的手机路径。");
        }

        return normalized;
    }
}
