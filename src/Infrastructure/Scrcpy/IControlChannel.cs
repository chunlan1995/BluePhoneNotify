using System.Buffers.Binary;
using System.Text;
using PhoneNotify.Domain;

namespace PhoneNotify.Infrastructure.Scrcpy;

internal enum ScrcpyChannelRole
{
    PhysicalScreen,
    Workbench
}

internal enum ScrcpyCopyKey : byte
{
    None = 0,
    Copy = 1,
    Cut = 2
}

internal static class ScrcpyPacketEncoder
{
    public const byte TypeInjectKeycode = 0;
    public const byte TypeInjectText = 1;
    public const byte TypeInjectTouchEvent = 2;
    public const byte TypeInjectScrollEvent = 3;
    public const byte TypeBackOrScreenOn = 4;
    public const byte TypeExpandNotificationPanel = 5;
    public const byte TypeExpandSettingsPanel = 6;
    public const byte TypeCollapsePanels = 7;
    public const byte TypeGetClipboard = 8;
    public const byte TypeSetClipboard = 9;
    public const byte TypeSetDisplayPower = 10;
    public const byte TypeRotateDevice = 11;
    public const byte TypeResetVideo = 17;

    public const byte DeviceMsgClipboard = 0;
    public const byte DeviceMsgAckClipboard = 1;
    public const byte DeviceMsgUhidOutput = 2;

    public const int MaxInjectTextUtf8Bytes = 300;
    public const int MaxClipboardUtf8Bytes = 262130;

    public static byte[] Keycode(TouchAction action, int keycode, int repeat = 0, int metaState = 0)
    {
        var buffer = new byte[14];
        buffer[0] = TypeInjectKeycode;
        buffer[1] = action == TouchAction.Up ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(2), keycode);
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(6), repeat);
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(10), metaState);
        return buffer;
    }

    public static IReadOnlyList<byte[]> TextChunks(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var chunks = new List<byte[]>();
        var current = new StringBuilder();
        int currentBytes = 0;

        foreach (Rune rune in text.EnumerateRunes())
        {
            string s = rune.ToString();
            int runeBytes = Encoding.UTF8.GetByteCount(s);
            if (currentBytes + runeBytes > MaxInjectTextUtf8Bytes && current.Length > 0)
            {
                chunks.Add(EncodeSingleTextPacket(current.ToString()));
                current.Clear();
                currentBytes = 0;
            }

            current.Append(s);
            currentBytes += runeBytes;
        }

        if (current.Length > 0)
        {
            chunks.Add(EncodeSingleTextPacket(current.ToString()));
        }

        return chunks;
    }

    private static byte[] EncodeSingleTextPacket(string chunk)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(chunk);
        var buffer = new byte[5 + utf8.Length];
        buffer[0] = TypeInjectText;
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(1), utf8.Length);
        utf8.CopyTo(buffer.AsSpan(5));
        return buffer;
    }

    public static byte[] Touch(long pointerId, TouchAction action, int x, int y, int width, int height)
    {
        var buffer = new byte[32];
        buffer[0] = TypeInjectTouchEvent;
        buffer[1] = (byte)action;
        BinaryPrimitives.WriteInt64BigEndian(buffer.AsSpan(2), pointerId);
        WritePosition(buffer.AsSpan(10), x, y, width, height);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(22), action == TouchAction.Up ? (ushort)0 : ushort.MaxValue);
        return buffer;
    }

    public static byte[] Scroll(int x, int y, int width, int height, float hScroll, float vScroll, int buttons = 0)
    {
        var buffer = new byte[21];
        buffer[0] = TypeInjectScrollEvent;
        WritePosition(buffer.AsSpan(1), x, y, width, height);
        BinaryPrimitives.WriteInt16BigEndian(buffer.AsSpan(13), FloatToI16FixedPoint(hScroll));
        BinaryPrimitives.WriteInt16BigEndian(buffer.AsSpan(15), FloatToI16FixedPoint(vScroll));
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(17), buttons);
        return buffer;
    }

    public static byte[] BackOrScreenOn(TouchAction action) =>
        [TypeBackOrScreenOn, action == TouchAction.Up ? (byte)1 : (byte)0];

    public static byte[] ExpandNotificationPanel() => [TypeExpandNotificationPanel];

    public static byte[] ExpandSettingsPanel() => [TypeExpandSettingsPanel];

    public static byte[] CollapsePanels() => [TypeCollapsePanels];

    public static byte[] GetClipboard(ScrcpyCopyKey copyKey = ScrcpyCopyKey.None) =>
        [TypeGetClipboard, (byte)copyKey];

    public static byte[] SetClipboard(string text, bool paste, long sequence = 0)
    {
        string safe = TruncateUtf8OnRuneBoundary(text ?? "", MaxClipboardUtf8Bytes);
        byte[] utf8 = Encoding.UTF8.GetBytes(safe);
        var buffer = new byte[14 + utf8.Length];
        buffer[0] = TypeSetClipboard;
        BinaryPrimitives.WriteInt64BigEndian(buffer.AsSpan(1), sequence);
        buffer[9] = paste ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(10), utf8.Length);
        utf8.CopyTo(buffer.AsSpan(14));
        return buffer;
    }

    public static byte[] DisplayPower(bool on) => [TypeSetDisplayPower, on ? (byte)1 : (byte)0];

    public static byte[] RotateDevice() => [TypeRotateDevice];

    public static byte[] ResetVideo() => [TypeResetVideo];

    public static short FloatToI16FixedPoint(float value)
    {
        float clamped = Math.Clamp(value, -1f, 1f);
        if (clamped >= 1f)
        {
            return short.MaxValue;
        }

        if (clamped <= -1f)
        {
            return short.MinValue;
        }

        return (short)Math.Clamp((int)MathF.Round(clamped * 32768f), short.MinValue, short.MaxValue);
    }

    private static void WritePosition(Span<byte> target, int x, int y, int width, int height)
    {
        BinaryPrimitives.WriteInt32BigEndian(target, Math.Clamp(x, 0, Math.Max(0, width - 1)));
        BinaryPrimitives.WriteInt32BigEndian(target[4..], Math.Clamp(y, 0, Math.Max(0, height - 1)));
        BinaryPrimitives.WriteUInt16BigEndian(target[8..], (ushort)Math.Clamp(width, 0, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16BigEndian(target[10..], (ushort)Math.Clamp(height, 0, ushort.MaxValue));
    }

    private static string TruncateUtf8OnRuneBoundary(string input, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(input) <= maxBytes)
        {
            return input;
        }

        var sb = new StringBuilder();
        int used = 0;
        foreach (Rune rune in input.EnumerateRunes())
        {
            string s = rune.ToString();
            int len = Encoding.UTF8.GetByteCount(s);
            if (used + len > maxBytes)
            {
                break;
            }

            sb.Append(s);
            used += len;
        }

        return sb.ToString();
    }
}

internal interface IControlChannel : IAsyncDisposable, IDisposable
{
    string Serial { get; }
    bool Connected { get; }
    event Action<string>? Disconnected;
    event Action<string>? ClipboardReceived;

    void SendTouch(long pointerId, TouchAction action, Point point, Size screenSize);
    void SendKeycode(int keycode, TouchAction action, int metaState = 0, int repeat = 0);
    void SendKeyTap(int keycode, int metaState = 0);
    void SendText(string text);
    void SendScroll(Point point, Size screenSize, float hScroll, float vScroll);
    void SendBackOrScreenOn();
    void ExpandNotifications();
    void ExpandQuickSettings();
    void CollapsePanels();
    void RequestClipboard(ScrcpyCopyKey copyKey = ScrcpyCopyKey.None);
    void SetClipboard(string text, bool paste);
    void RotateDevice();
    void ResetVideo();
    Task SetDisplayPowerAsync(bool on, CancellationToken ct = default);
}

internal interface IControlChannelFactory
{
    Task<IControlChannel> OpenAsync(string serial, bool stayAwake, CancellationToken ct = default);
}
