using System.Buffers.Binary;
using PhoneNotify.Domain;

namespace PhoneNotify.Infrastructure.Scrcpy;

internal enum ScrcpyChannelRole
{
    PhysicalScreen,
    Workbench
}

internal static class ScrcpyPacketEncoder
{
    public static byte[] Touch(long pointerId, TouchAction action, int x, int y, int width, int height)
    {
        var buffer = new byte[32];
        buffer[0] = 2;
        buffer[1] = (byte)action;
        BinaryPrimitives.WriteInt64BigEndian(buffer.AsSpan(2), pointerId);
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(10), Math.Clamp(x, 0, Math.Max(0, width - 1)));
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(14), Math.Clamp(y, 0, Math.Max(0, height - 1)));
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(18), (ushort)Math.Clamp(width, 0, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(20), (ushort)Math.Clamp(height, 0, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(22), action == TouchAction.Up ? (ushort)0 : ushort.MaxValue);
        return buffer;
    }

    public static byte[] DisplayPower(bool on) => [10, on ? (byte)1 : (byte)0];
}

internal interface IControlChannel : IAsyncDisposable, IDisposable
{
    string Serial { get; }
    bool Connected { get; }
    event Action<string>? Disconnected;

    void SendTouch(long pointerId, TouchAction action, Point point, Size screenSize);
    Task SetDisplayPowerAsync(bool on, CancellationToken ct = default);
}

internal interface IControlChannelFactory
{
    Task<IControlChannel> OpenAsync(string serial, bool stayAwake, CancellationToken ct = default);
}
