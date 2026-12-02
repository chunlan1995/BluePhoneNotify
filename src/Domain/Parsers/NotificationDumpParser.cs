using System.Text.RegularExpressions;

namespace PhoneNotify.Domain.Parsers;

internal static partial class NotificationDumpParser
{
    [GeneratedRegex(@"^  Notification List:\r?\n(?<list>.*?)(?=^  \S|\z)", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex ActiveSectionRegex();

    [GeneratedRegex(@"^    NotificationRecord\(.*?(?=^    NotificationRecord\(|\z)", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex RecordRegex();

    [GeneratedRegex(@"pkg=(\S+)")]
    private static partial Regex PackageRegex();

    [GeneratedRegex(@"^\s+key=(.+)$", RegexOptions.Multiline)]
    private static partial Regex KeyRegex();

    [GeneratedRegex(@"^\s+android\.title=\w+ \((.*?)\)\r?$", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"^\s+android\.bigText=\w+ \((.*?)\)\r?$", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex BigTextRegex();

    [GeneratedRegex(@"^\s+android\.text=\w+ \((.*?)\)\r?$", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex TextRegex();

    public static bool HasNotificationSection(string dump) =>
        dump.Contains("Notification List:", StringComparison.Ordinal);

    public static List<PhoneMessage> Parse(string serial, string dump, DateTimeOffset? now = null)
    {
        var result = new List<PhoneMessage>();
        string active = ActiveSectionRegex().Match(dump).Groups["list"].Value;
        var timestamp = now ?? DateTimeOffset.Now;

        foreach (Match record in RecordRegex().Matches(active))
        {
            string block = record.Value;
            string pkg = PackageRegex().Match(block).Groups[1].Value;
            if (pkg == "android" || block.Contains("GROUP_SUMMARY", StringComparison.Ordinal))
            {
                continue;
            }

            string title = TitleRegex().Match(block).Groups[1].Value;
            string body = BigTextRegex().Match(block).Groups[1].Value;
            if (body.Length == 0)
            {
                body = TextRegex().Match(block).Groups[1].Value;
            }

            if (title.Length + body.Length == 0)
            {
                continue;
            }

            string key = KeyRegex().Match(block).Groups[1].Value.Trim();
            string id = PhoneMessage.ComputeHash(serial + key + title + body);
            result.Add(new PhoneMessage(id, serial, "通知 / " + pkg, title, body, timestamp));
        }

        return result;
    }
}
