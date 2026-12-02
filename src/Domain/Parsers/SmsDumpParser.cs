using System.Text.RegularExpressions;

namespace PhoneNotify.Domain.Parsers;

internal static partial class SmsDumpParser
{
    [GeneratedRegex(
        @"^Row: \d+ _id=(\d+), address=(.*?), date=(\d+), (?:type=(\d+), )?body=(.*?)(?=^Row: \d+ |\z)",
        RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex RowRegex();

    [GeneratedRegex(@"^Row: \d+ ", RegexOptions.Multiline)]
    private static partial Regex RowHeaderRegex();

    public static List<PhoneMessage> Parse(string serial, string dump)
    {
        var result = new List<PhoneMessage>();
        foreach (Match row in RowRegex().Matches(dump))
        {
            if (!long.TryParse(row.Groups[3].Value, out long dateMs))
            {
                continue;
            }

            string kind = row.Groups[4].Value switch
            {
                "2" => "短信 / 已发送",
                "3" => "短信 / 草稿",
                "4" => "短信 / 发件箱",
                "5" => "短信 / 发送失败",
                "6" => "短信 / 待发送",
                _ => "短信"
            };

            string id = PhoneMessage.ComputeHash(serial + "sms" + row.Groups[1].Value);
            string address = row.Groups[2].Value;
            string body = row.Groups[5].Value.TrimEnd('\r', '\n');
            var time = DateTimeOffset.FromUnixTimeMilliseconds(dateMs);

            result.Add(new PhoneMessage(id, serial, kind, address, body, time));
        }

        return result;
    }

    public static bool IsCompleteFullDump(string dump, int parsedCount)
    {
        int rawRows = RowHeaderRegex().Count(dump);
        if (rawRows != parsedCount)
        {
            return false;
        }

        return parsedCount > 0 || dump.Contains("No result found.", StringComparison.Ordinal);
    }
}
