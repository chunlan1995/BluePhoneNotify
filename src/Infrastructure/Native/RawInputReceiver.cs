using System.Runtime.InteropServices;

namespace PhoneNotify.Infrastructure.Native;

/// <summary>
/// Captures unaccelerated hardware WM_INPUT mouse relative deltas and wheel detents
/// scoped strictly to the foreground target window (no global RIDEV_INPUTSINK hook).
/// Falls back cleanly when absolute pointer devices (e.g. RDP / tablet) are active.
/// </summary>
internal sealed class RawInputReceiver : IDisposable
{
    private static readonly uint HeaderSize = (uint)Marshal.SizeOf<NativeMethods.RawInputHeader>();
    private static readonly int HeaderBytes = (int)HeaderSize;
    private static readonly int MouseBytes = Marshal.SizeOf<NativeMethods.RawMouse>();

    private IntPtr _registeredHwnd;
    private IntPtr _buffer;
    private uint _bufferCapacity;

    private int _accumDeltaX;
    private int _accumDeltaY;
    private int _wheelDeltaAccum;
    private bool _sawRelativePacket;

    public bool IsRegistered => _registeredHwnd != IntPtr.Zero;
    public bool HasRelativeSamples => _sawRelativePacket;

    public event Action? InputArrived;

    public bool Register(IntPtr targetWindow)
    {
        if (targetWindow == IntPtr.Zero)
        {
            return false;
        }

        if (_registeredHwnd == targetWindow)
        {
            return true;
        }

        Unregister();

        var devices = new[]
        {
            new NativeMethods.RawInputDevice
            {
                UsagePage = NativeMethods.HidUsagePageGeneric,
                Usage = NativeMethods.HidUsageGenericMouse,
                Flags = 0, // Foreground-scoped only: stops automatically on focus loss
                Target = targetWindow
            }
        };

        bool ok = NativeMethods.RegisterRawInputDevices(
            devices,
            1,
            (uint)Marshal.SizeOf<NativeMethods.RawInputDevice>());

        if (ok)
        {
            _registeredHwnd = targetWindow;
            ResetAccumulators();
        }

        return ok;
    }

    public void Unregister()
    {
        if (_registeredHwnd == IntPtr.Zero)
        {
            return;
        }

        var devices = new[]
        {
            new NativeMethods.RawInputDevice
            {
                UsagePage = NativeMethods.HidUsagePageGeneric,
                Usage = NativeMethods.HidUsageGenericMouse,
                Flags = NativeMethods.RidevRemove,
                Target = IntPtr.Zero
            }
        };

        try
        {
            NativeMethods.RegisterRawInputDevices(
                devices,
                1,
                (uint)Marshal.SizeOf<NativeMethods.RawInputDevice>());
        }
        catch
        {
        }

        _registeredHwnd = IntPtr.Zero;
        ResetAccumulators();
    }

    public void ResetAccumulators()
    {
        _accumDeltaX = 0;
        _accumDeltaY = 0;
        _wheelDeltaAccum = 0;
        _sawRelativePacket = false;
    }

    public void AddWheelDelta(int delta)
    {
        _wheelDeltaAccum += delta;
    }

    public bool ProcessMessage(ref Message m)
    {
        if (m.Msg != NativeMethods.WmInput || m.LParam == IntPtr.Zero)
        {
            return false;
        }

        uint size = 0;
        if (NativeMethods.GetRawInputData(m.LParam, NativeMethods.RidInput, IntPtr.Zero, ref size, HeaderSize) != 0 ||
            size < HeaderBytes + MouseBytes ||
            size > 4096)
        {
            return false;
        }

        EnsureBuffer(size);
        uint read = NativeMethods.GetRawInputData(m.LParam, NativeMethods.RidInput, _buffer, ref size, HeaderSize);
        if (read == unchecked((uint)-1) || read < HeaderBytes + MouseBytes)
        {
            return false;
        }

        var header = Marshal.PtrToStructure<NativeMethods.RawInputHeader>(_buffer);
        if (header.Type != NativeMethods.RimTypeMouse)
        {
            return false;
        }

        var mouse = Marshal.PtrToStructure<NativeMethods.RawMouse>(IntPtr.Add(_buffer, HeaderBytes));
        bool anyChange = false;

        if ((mouse.Flags & NativeMethods.MouseMoveAbsolute) == 0)
        {
            if (mouse.LastX != 0 || mouse.LastY != 0)
            {
                _accumDeltaX += mouse.LastX;
                _accumDeltaY += mouse.LastY;
                _sawRelativePacket = true;
                anyChange = true;
            }
        }

        if ((mouse.ButtonFlags & NativeMethods.RiMouseWheel) != 0 && mouse.ButtonData != 0)
        {
            _wheelDeltaAccum += mouse.ButtonData;
            anyChange = true;
        }

        if (anyChange)
        {
            InputArrived?.Invoke();
        }

        return true;
    }

    public Point ConsumeDelta()
    {
        var delta = new Point(_accumDeltaX, _accumDeltaY);
        _accumDeltaX = 0;
        _accumDeltaY = 0;
        return delta;
    }

    public int ConsumeWheelSteps()
    {
        int steps = _wheelDeltaAccum / 120;
        _wheelDeltaAccum %= 120;
        return steps;
    }

    private void EnsureBuffer(uint required)
    {
        if (_buffer != IntPtr.Zero && _bufferCapacity >= required)
        {
            return;
        }

        if (_buffer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_buffer);
        }

        _bufferCapacity = Math.Max(required, 128u);
        _buffer = Marshal.AllocHGlobal((int)_bufferCapacity);
    }

    public void Dispose()
    {
        Unregister();
        if (_buffer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_buffer);
            _buffer = IntPtr.Zero;
            _bufferCapacity = 0;
        }
    }
}
