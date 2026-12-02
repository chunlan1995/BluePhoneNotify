using System.Text;
using PhoneNotify.Domain;
using PhoneNotify.Infrastructure.Runtime;

namespace PhoneNotify.Infrastructure.Storage;

internal sealed class SmsTextExporter
{
    private readonly AppPaths _paths;

    public SmsTextExporter(AppPaths paths)
    {
        _paths = paths;
    }

    public async Task<string> ExportAsync(string serial, IReadOnlyList<PhoneMessage> items, CancellationToken ct = default)
    {
        string path = _paths.SmsExportPath(PhoneMessage.ComputeHash(serial)[..12]);
        string text = BuildExportText(serial, items);

        await Task.Run(() =>
        {
            Directory.CreateDirectory(_paths.DataDirectory);
            string temp = path + ".tmp";
            File.WriteAllText(temp, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temp, path, overwrite: true);
        }, ct).ConfigureAwait(false);

        return text;
    }

    public static string BuildExportText(string serial, IReadOnlyList<PhoneMessage> items) =>
        $"设备：{serial}\r\n读取时间：{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}\r\n共 {items.Count} 条短信\r\n\r\n" +
        string.Concat(items.OrderBy(m => m.Time).Select(m => m.FormatForExport()));
}
