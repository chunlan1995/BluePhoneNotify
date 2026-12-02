using System.Text.RegularExpressions;

namespace PhoneNotify.Domain.Parsers;

internal static partial class SurfaceFlingerParser
{
    [GeneratedRegex(@"^Display \d+\r?\n(?<body>(?:[ \t]+[^\r\n]*(?:\r?\n|$))*)", RegexOptions.Multiline)]
    private static partial Regex DisplayBlockRegex();

    [GeneratedRegex(@"^[ \t]+powerMode=(\w+)", RegexOptions.Multiline)]
    private static partial Regex PowerModeRegex();

    [GeneratedRegex(@"mWakefulness=(\w+)")]
    private static partial Regex WakefulnessRegex();

    [GeneratedRegex(@"type INTERNAL,.*?\bstate ON\b", RegexOptions.Singleline)]
    private static partial Regex InternalDisplayOnRegex();

    public static PanelPowerState ParsePanelState(string dump)
    {
        var states = DisplayBlockRegex()
            .Matches(dump)
            .Select(m => PowerModeRegex().Match(m.Groups["body"].Value).Groups[1].Value)
            .ToArray();

        if (states.Length == 0 || states.Any(s => s is not ("On" or "Off" or "Doze" or "DozeSuspend")))
        {
            return PanelPowerState.Unknown;
        }

        if (states.Contains("On"))
        {
            return PanelPowerState.On;
        }

        return states.All(s => s == "Off")
            ? PanelPowerState.Off
            : PanelPowerState.Doze;
    }

    public static string ParseWakefulness(string powerDump) =>
        WakefulnessRegex().Match(powerDump).Groups[1].Value;

    public static string FormatWakefulness(string wakefulness) => wakefulness switch
    {
        "Awake" => "系统唤醒",
        "" => "唤醒未知",
        _ => wakefulness
    };

    public static bool IsSleepingWakefulness(string wakefulness) =>
        wakefulness is "Asleep" or "Dozing" or "Dreaming";

    public static bool IsInternalLogicalDisplayOn(string displayDump) =>
        InternalDisplayOnRegex().IsMatch(displayDump);
}
