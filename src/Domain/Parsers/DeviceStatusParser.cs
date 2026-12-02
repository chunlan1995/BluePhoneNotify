using System.Globalization;
using System.Text.RegularExpressions;

namespace PhoneNotify.Domain.Parsers;

internal static partial class DeviceStatusParser
{
    [GeneratedRegex(@"Temperature\{mValue=(-?[\d.]+), mType=(\d+), mName=([^,}]+)")]
    private static partial Regex ThermalSensorRegex();

    [GeneratedRegex(@"^\S+\s+(\S+)\s+(\S+)\s+(\S+)\s+(\d+%)\s+(?:/storage|/data/media|/mnt/media_rw)", RegexOptions.Multiline)]
    private static partial Regex StorageRegex();

    [GeneratedRegex(@"Total RAM:\s*([\d,]+)\s*(?:K|kB)", RegexOptions.IgnoreCase)]
    private static partial Regex TotalRamRegex();

    [GeneratedRegex(@"Free RAM:\s*([\d,]+)\s*(?:K|kB)", RegexOptions.IgnoreCase)]
    private static partial Regex FreeRamRegex();

    public static DeviceStatusMetrics Parse(string battery, string thermal, string memory, string disk)
    {
        string level = ReadField(battery, "level");
        string tempRaw = ReadField(battery, "temperature");
        string voltageRaw = ReadField(battery, "voltage");

        var thermalMatches = ThermalSensorRegex().Matches(thermal);

        string MaxSensor(string sensorType)
        {
            var values = thermalMatches
                .Cast<Match>()
                .Where(m => m.Groups[2].Value == sensorType)
                .Select(m => double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
                    ? (double?)v
                    : null)
                .Where(v => v.HasValue && v.Value > -100 && v.Value < 200)
                .Select(v => v!.Value)
                .ToArray();

            return values.Length == 0
                ? "未提供"
                : values.Max().ToString("0.0", CultureInfo.InvariantCulture) + " °C";
        }

        string voltageSuffix = double.TryParse(voltageRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out double mv)
            ? " · " + (mv / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " V"
            : "";

        string chargeStatus = (ReadField(battery, "status") switch
        {
            "2" => "充电中",
            "5" => "已充满",
            "3" => "使用电池",
            "4" => "未充电",
            _ => "未提供"
        }) + voltageSuffix;

        string batteryTemp = double.TryParse(tempRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out double tenthC)
            ? (tenthC / 10.0).ToString("0.0", CultureInfo.InvariantCulture) + " °C"
            : "未提供";

        string thermalStatus = ReadField(thermal, "Thermal Status") switch
        {
            "0" => "正常",
            "1" => "轻度限温",
            "2" => "中度限温",
            "3" => "重度限温",
            "4" => "临界",
            "5" => "紧急",
            "6" => "即将关机",
            _ => "未提供"
        };

        var totalRam = TotalRamRegex().Match(memory);
        var freeRam = FreeRamRegex().Match(memory);
        string ramText = totalRam.Success && freeRam.Success &&
            long.TryParse(totalRam.Groups[1].Value.Replace(",", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out long totalKb) &&
            long.TryParse(freeRam.Groups[1].Value.Replace(",", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out long freeKb)
            ? $"可用 {freeKb / 1048576.0:0.0} / {totalKb / 1048576.0:0.0} GiB"
            : "未提供";

        var storage = StorageRegex().Match(disk);
        string storageText = storage.Success
            ? $"可用 {storage.Groups[3].Value} / {storage.Groups[1].Value}"
            : "未提供";

        var values = new Dictionary<string, string>
        {
            ["电量"] = string.IsNullOrWhiteSpace(level) ? "未提供" : level + "%",
            ["充电状态"] = chargeStatus,
            ["电池温度"] = batteryTemp,
            ["CPU 最高传感器"] = MaxSensor("0"),
            ["GPU 最高传感器"] = MaxSensor("1"),
            ["温控状态"] = thermalStatus,
            ["内存"] = ramText,
            ["共享存储"] = storageText
        };

        return new DeviceStatusMetrics(values);
    }

    private static string ReadField(string text, string name) =>
        Regex.Match(text, @"(?m)^\s*" + Regex.Escape(name) + @":\s*([^\r\n]+)").Groups[1].Value.Trim();
}
