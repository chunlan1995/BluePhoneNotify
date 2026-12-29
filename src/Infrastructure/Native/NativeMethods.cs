using System.Runtime.InteropServices;

namespace PhoneNotify.Infrastructure.Native;

internal static class NativeMethods
{
    public const int GwlExStyle = -20;
    public const int WsExAppWindow = 0x00040000;
    public const int WsExToolWindow = 0x00000080;
    public const int WsExNoActivate = 0x08000000;
    public const int WsExLayered = 0x00080000;
    public const int WsExTransparent = 0x00000020;

    public const uint SwpNoSize = 0x0001;
    public const uint SwpNoZOrder = 0x0004;
    public const uint SwpNoActivate = 0x0010;
    public const uint SwpFrameChanged = 0x0020;
    public const uint SwpShowWindow = 0x0040;
    public const uint SwpAsyncWindowPos = 0x4000;

    public const int WmMove = 0x0003;
    public const int WmSize = 0x0005;
    public const int WmActivate = 0x0006;
    public const int WmKillFocus = 0x0008;
    public const int WmCancelMode = 0x001F;
    public const int WmMouseActivate = 0x0021;
    public const int WmWindowPosChanged = 0x0047;
    public const int WmNcLButtonDown = 0x00A1;
    public const int WmInput = 0x00FF;
    public const int WmKeyDown = 0x0100;
    public const int WmImeStartComposition = 0x010D;
    public const int WmImeEndComposition = 0x010E;
    public const int WmImeComposition = 0x010F;
    public const int WmMouseMove = 0x0200;
    public const int WmLButtonUp = 0x0202;
    public const int WmMouseWheel = 0x020A;
    public const int WmCaptureChanged = 0x0215;
    public const int WmDeviceChange = 0x0219;
    public const int WmEnterSizeMove = 0x0231;
    public const int WmExitSizeMove = 0x0232;

    public const int WaInactive = 0;
    public const int MaNoActivate = 3;

    public const uint GcsCompStr = 0x0008;
    public const uint GcsResultStr = 0x0800;
    public const uint CfsPoint = 0x0002;
    public const uint CfsCandidatePos = 0x0040;

    public const int HtCaption = 2;
    public const int HtLeft = 10;
    public const int HtRight = 11;
    public const int HtTop = 12;
    public const int HtTopLeft = 13;
    public const int HtTopRight = 14;
    public const int HtBottom = 15;
    public const int HtBottomLeft = 16;
    public const int HtBottomRight = 17;

    public const int SmCxMaxTrack = 59;
    public const int SmCyMaxTrack = 60;

    public const int VkEscape = 27;

    public const uint RimTypeMouse = 0;
    public const uint RidInput = 0x10000003;
    public const ushort HidUsagePageGeneric = 0x01;
    public const ushort HidUsageGenericMouse = 0x02;
    public const uint RidevRemove = 0x00000001;
    public const ushort MouseMoveAbsolute = 0x01;
    public const ushort RiMouseWheel = 0x0400;

    public const int DwmwaTransitionsForceDisabled = 3;
    public const int DwmwaUseImmersiveDarkMode = 20;
    public const int DwmwaCaptionColor = 35;
    public const int DwmwaTextColor = 36;

    public const uint DwmTnpRectDestination = 0x00000001;
    public const uint DwmTnpRectSource = 0x00000002;
    public const uint DwmTnpOpacity = 0x00000004;
    public const uint DwmTnpVisible = 0x00000008;
    public const uint DwmTnpSourceClientAreaOnly = 0x00000010;
    public const uint DwmTnpAll = 0x0000001F;

    public const byte AcSrcOver = 0x00;
    public const byte AcSrcAlpha = 0x01;
    public const uint UlwAlpha = 0x00000002;
    public const uint LwaAlpha = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public NativeRect(Rectangle r)
        {
            Left = r.Left;
            Top = r.Top;
            Right = r.Right;
            Bottom = r.Bottom;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativePoint
    {
        public int X;
        public int Y;

        public NativePoint(int x, int y)
        {
            X = x;
            Y = y;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeSize
    {
        public int Cx;
        public int Cy;

        public NativeSize(int cx, int cy)
        {
            Cx = cx;
            Cy = cy;
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DwmThumbnailProperties
    {
        public uint Flags;
        public NativeRect Destination;
        public NativeRect Source;
        public byte Opacity;
        [MarshalAs(UnmanagedType.Bool)]
        public bool Visible;
        [MarshalAs(UnmanagedType.Bool)]
        public bool SourceClientAreaOnly;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public IntPtr Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RawInputHeader
    {
        public uint Type;
        public uint Size;
        public IntPtr Device;
        public IntPtr WParam;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct RawMouse
    {
        [FieldOffset(0)]
        public ushort Flags;

        [FieldOffset(4)]
        public ushort ButtonFlags;

        [FieldOffset(6)]
        public short ButtonData;

        [FieldOffset(8)]
        public uint RawButtons;

        [FieldOffset(12)]
        public int LastX;

        [FieldOffset(16)]
        public int LastY;

        [FieldOffset(20)]
        public uint ExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessPowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    public const int ProcessPowerThrottling = 4;
    public const uint ProcessPowerThrottlingExecutionSpeed = 0x1;
    public const uint ProcessPowerThrottlingIgnoreTimerResolution = 0x4;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool SetProcessInformation(
        IntPtr hProcess,
        int processInformationClass,
        ref ProcessPowerThrottlingState processInformation,
        uint processInformationSize);

    [DllImport("winmm.dll")]
    public static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    public static extern uint timeEndPeriod(uint uPeriod);

    private static int _highResTimerRefCount;

    public static void AcquireHighResolutionTimer()
    {
        if (Interlocked.Increment(ref _highResTimerRefCount) == 1)
        {
            try { _ = timeBeginPeriod(1); } catch { }
        }
    }

    public static void ReleaseHighResolutionTimer()
    {
        int next = Interlocked.Decrement(ref _highResTimerRefCount);
        if (next == 0)
        {
            try { _ = timeEndPeriod(1); } catch { }
        }
        else if (next < 0)
        {
            Interlocked.Exchange(ref _highResTimerRefCount, 0);
        }
    }

    /// <summary>
    /// Disables Windows 11 EcoQoS / background execution-speed & timer-resolution power throttling
    /// so offscreen scrcpy decoding and audio threads never get demoted to throttled E-cores.
    /// </summary>
    public static void DisableProcessPowerThrottling(IntPtr processHandle)
    {
        if (processHandle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var state = new ProcessPowerThrottlingState
            {
                Version = 1,
                ControlMask = ProcessPowerThrottlingExecutionSpeed | ProcessPowerThrottlingIgnoreTimerResolution,
                StateMask = 0
            };
            _ = SetProcessInformation(
                processHandle,
                ProcessPowerThrottling,
                ref state,
                (uint)Marshal.SizeOf<ProcessPowerThrottlingState>());
        }
        catch
        {
        }
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll")]
    public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool GetClientRect(IntPtr hWnd, out NativeRect lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool SetWindowText(IntPtr hWnd, string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool ClipCursor(ref NativeRect lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool ClipCursor(IntPtr lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterRawInputDevices(
        [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] RawInputDevice[] pRawInputDevices,
        uint uiNumDevices,
        uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetRawInputData(
        IntPtr hRawInput,
        uint uiCommand,
        IntPtr pData,
        ref uint pcbSize,
        uint cbSizeHeader);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UpdateLayeredWindow(
        IntPtr hWnd,
        IntPtr hdcDst,
        ref NativePoint pptDst,
        ref NativeSize psize,
        IntPtr hdcSrc,
        ref NativePoint pptSrc,
        uint crKey,
        ref BlendFunction pblend,
        uint dwFlags);

    [DllImport("user32.dll")]
    public static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDc);

    [StructLayout(LayoutKind.Sequential)]
    public struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BitmapInfoHeader pbmi,
        uint usage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint offset);

    [DllImport("gdi32.dll")]
    public static extern bool GdiFlush();

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleDC(IntPtr hDc);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteDC(IntPtr hDc);

    [DllImport("gdi32.dll")]
    public static extern IntPtr SelectObject(IntPtr hDc, IntPtr hObject);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int nIndex);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hWnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    public static extern int DwmRegisterThumbnail(IntPtr destination, IntPtr source, out IntPtr thumbnail);

    [DllImport("dwmapi.dll")]
    public static extern int DwmQueryThumbnailSourceSize(IntPtr hThumbnail, out NativeSize pSize);

    [DllImport("dwmapi.dll")]
    public static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref DwmThumbnailProperties properties);

    [DllImport("dwmapi.dll")]
    public static extern int DwmUnregisterThumbnail(IntPtr thumbnail);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    public static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string? pszSubIdList);

    [DllImport("user32.dll")]
    public static extern bool HideCaret(IntPtr hWnd);

    [StructLayout(LayoutKind.Sequential)]
    public struct CompositionForm
    {
        public uint dwStyle;
        public NativePoint ptCurrentPos;
        public NativeRect rcArea;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CandidateForm
    {
        public uint dwIndex;
        public uint dwStyle;
        public NativePoint ptCurrentPos;
        public NativeRect rcArea;
    }

    [DllImport("imm32.dll")]
    public static extern uint ImmGetVirtualKey(IntPtr hWnd);

    [DllImport("imm32.dll")]
    public static extern IntPtr ImmGetContext(IntPtr hWnd);

    [DllImport("imm32.dll")]
    public static extern bool ImmReleaseContext(IntPtr hWnd, IntPtr hImc);

    [DllImport("imm32.dll", CharSet = CharSet.Unicode)]
    public static extern int ImmGetCompositionStringW(IntPtr hImc, uint dwIndex, IntPtr lpBuf, uint dwBufLen);

    [DllImport("imm32.dll")]
    public static extern bool ImmSetCompositionWindow(IntPtr hImc, ref CompositionForm lpCompForm);

    [DllImport("imm32.dll")]
    public static extern bool ImmSetCandidateWindow(IntPtr hImc, ref CandidateForm lpCandidate);

    public static bool HasActiveImmComposition(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero)
        {
            return false;
        }

        IntPtr himc = ImmGetContext(hWnd);
        if (himc == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            return ImmGetCompositionStringW(himc, GcsCompStr, IntPtr.Zero, 0) > 0;
        }
        finally
        {
            ImmReleaseContext(hWnd, himc);
        }
    }

    public static void SetImeWindowPosition(IntPtr hWnd, int localX, int localY)
    {
        if (hWnd == IntPtr.Zero)
        {
            return;
        }

        IntPtr himc = ImmGetContext(hWnd);
        if (himc == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var comp = new CompositionForm
            {
                dwStyle = CfsPoint,
                ptCurrentPos = new NativePoint(localX, localY)
            };
            _ = ImmSetCompositionWindow(himc, ref comp);

            var cand = new CandidateForm
            {
                dwIndex = 0,
                dwStyle = CfsCandidatePos,
                ptCurrentPos = new NativePoint(localX, localY + 4)
            };
            _ = ImmSetCandidateWindow(himc, ref cand);
        }
        finally
        {
            ImmReleaseContext(hWnd, himc);
        }
    }

    public static bool IsKeyDown(Keys key)
    {
        int vk = (int)key;
        if (vk <= 0 || vk > 254)
        {
            return false;
        }

        // Handle swapped primary/secondary mouse buttons transparently if user enabled left-handed mouse.
        if (key == Keys.LButton && SystemInformation.MouseButtonsSwapped)
        {
            vk = (int)Keys.RButton;
        }
        else if (key == Keys.RButton && SystemInformation.MouseButtonsSwapped)
        {
            vk = (int)Keys.LButton;
        }

        return (GetAsyncKeyState(vk) & 0x8000) != 0;
    }
}
