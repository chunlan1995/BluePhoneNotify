using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace PhoneNotify.Domain.Parsers;

/// <summary>
/// Safely extracts pure PNG payloads from raw `adb exec-out screencap -p` streams.
/// Multi-display devices (such as Xiaomi 17 Pro Max with its front screen + rear secondary display, or foldables)
/// emit `[Warning] Multiple displays were found...` to stderr before `\x89PNG`, which `adb exec-out` merges into stdout
/// and would otherwise crash GDI+ `Image.FromStream` with `ArgumentException: Parameter is not valid.`.
/// </summary>
internal static class PngPayloadExtractor
{
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static ReadOnlySpan<byte> IhdrTag => [0x49, 0x48, 0x44, 0x52]; // "IHDR"
    private static ReadOnlySpan<byte> IendChunk => [0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82];

    public static bool TryExtract(
        ReadOnlySpan<byte> rawBuffer,
        out byte[] pngBytes,
        out Size dimensions,
        out string diagnosticMessage)
    {
        pngBytes = [];
        dimensions = Size.Empty;
        diagnosticMessage = "";

        if (rawBuffer.IsEmpty)
        {
            diagnosticMessage = "手机未返回画面数据（可能处于锁屏密码页或受隐私保护界面）";
            return false;
        }

        int start = rawBuffer.IndexOf(PngSignature);
        if (start < 0)
        {
            diagnosticMessage = ExtractReadableDiagnostic(rawBuffer);
            return false;
        }

        var slice = rawBuffer[start..];
        // Minimum valid PNG: 8-byte signature + 25-byte IHDR chunk + 12-byte IDAT + 12-byte IEND >= 57 bytes
        if (slice.Length < 33 || !slice.Slice(12, 4).SequenceEqual(IhdrTag))
        {
            diagnosticMessage = "手机返回的截图数据不完整";
            return false;
        }

        int width = BinaryPrimitives.ReadInt32BigEndian(slice.Slice(16, 4));
        int height = BinaryPrimitives.ReadInt32BigEndian(slice.Slice(20, 4));
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384)
        {
            diagnosticMessage = $"手机返回的图像尺寸无效 ({width}×{height})";
            return false;
        }

        int iendOffset = slice.LastIndexOf(IendChunk);
        if (iendOffset > 0)
        {
            slice = slice[..(iendOffset + IendChunk.Length)];
        }

        if (start > 0)
        {
            diagnosticMessage = ExtractReadableDiagnostic(rawBuffer[..start]);
        }

        dimensions = new Size(width, height);
        pngBytes = slice.ToArray();
        return true;
    }

    private static string ExtractReadableDiagnostic(ReadOnlySpan<byte> bytes)
    {
        int cap = Math.Min(bytes.Length, 320);
        string text = Encoding.UTF8.GetString(bytes[..cap]).Trim();
        var cleaned = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (!char.IsControl(c) || c is ' ' or '\n')
            {
                cleaned.Append(c == '\n' ? ' ' : c);
            }
        }

        string summary = cleaned.ToString().Trim();
        return summary.Length > 0
            ? summary
            : "手机当前界面不允许截图（可能处于锁屏或受隐私保护页面）";
    }
}

internal static partial class DisplaySizeParser
{
    [GeneratedRegex(@"Override size:\s*(\d{2,5})x(\d{2,5})", RegexOptions.IgnoreCase)]
    private static partial Regex OverrideSizeRegex();

    [GeneratedRegex(@"Physical size:\s*(\d{2,5})x(\d{2,5})", RegexOptions.IgnoreCase)]
    private static partial Regex PhysicalSizeRegex();

    [GeneratedRegex(@"(?:mCurrentOrientation|orientation)\s*=\s*([0-3]|ROTATION_(?:0|90|180|270))\b")]
    private static partial Regex OrientationRegex();

    public static bool TryParseWmSize(string? wmSizeOutput, out Size size)
    {
        size = Size.Empty;
        if (string.IsNullOrWhiteSpace(wmSizeOutput))
        {
            return false;
        }

        var match = OverrideSizeRegex().Match(wmSizeOutput);
        if (!match.Success)
        {
            match = PhysicalSizeRegex().Match(wmSizeOutput);
        }

        if (!match.Success ||
            !int.TryParse(match.Groups[1].Value, out int w) ||
            !int.TryParse(match.Groups[2].Value, out int h) ||
            w <= 0 || h <= 0 || w > 16384 || h > 16384)
        {
            return false;
        }

        size = new Size(w, h);
        return true;
    }

    public static Size ApplyDisplayRotation(Size portraitOrBaseSize, string? displayDump)
    {
        if (portraitOrBaseSize.IsEmpty || string.IsNullOrWhiteSpace(displayDump))
        {
            return portraitOrBaseSize;
        }

        var m = OrientationRegex().Match(displayDump);
        if (!m.Success)
        {
            return portraitOrBaseSize;
        }

        string token = m.Groups[1].Value;
        bool landscape = token is "1" or "3" or "ROTATION_90" or "ROTATION_270";
        int shortSide = Math.Min(portraitOrBaseSize.Width, portraitOrBaseSize.Height);
        int longSide = Math.Max(portraitOrBaseSize.Width, portraitOrBaseSize.Height);
        return landscape ? new Size(longSide, shortSide) : new Size(shortSide, longSide);
    }
}
