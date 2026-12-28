using System.Runtime.InteropServices;

namespace PhoneNotify.Infrastructure.Native;

/// <summary>
/// Ultra-fast (< 0.5ms) native SetupAPI probe for active Android WinUSB ADB interfaces
/// ({F72FE0D4-CBCB-407D-8814-9ED673D0DD6B} — GUID_DEVINTERFACE_ANDROID_USB).
/// Detects when Windows kernel sees a live phone ADB USB interface even if a stale/libusb=1 adb daemon returns 0 devices.
/// </summary>
internal static class WindowsUsbProbe
{
    public static readonly Guid AndroidUsbClassGuid = new("F72FE0D4-CBCB-407D-8814-9ED673D0DD6B");

    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfDeviceInterface = 0x00000010;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public UIntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(
        ref Guid classGuid,
        string? enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(
        IntPtr deviceInfoSet,
        ref SpDeviceInterfaceData deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize,
        out uint requiredSize,
        IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    /// <summary>
    /// Returns masked VID/PID summaries (e.g. "VID_2717&amp;PID_FF48 (WinUSB ADB Interface)") for all currently plugged-in
    /// Android ADB USB interfaces without exposing raw device serial numbers.
    /// </summary>
    public static List<string> EnumeratePresentAdbInterfaces()
    {
        var results = new List<string>();
        Guid guid = AndroidUsbClassGuid;
        IntPtr infoSet = SetupDiGetClassDevsW(ref guid, null, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (infoSet == IntPtr.Zero || infoSet == InvalidHandleValue)
        {
            return results;
        }

        try
        {
            uint index = 0;
            while (index < 32)
            {
                var ifData = new SpDeviceInterfaceData
                {
                    cbSize = (uint)Marshal.SizeOf<SpDeviceInterfaceData>()
                };

                if (!SetupDiEnumDeviceInterfaces(infoSet, IntPtr.Zero, ref guid, index, ref ifData))
                {
                    break;
                }

                index++;
                _ = SetupDiGetDeviceInterfaceDetailW(infoSet, ref ifData, IntPtr.Zero, 0, out uint requiredSize, IntPtr.Zero);
                if (requiredSize is < 8 or > 4096)
                {
                    results.Add("Android WinUSB ADB Interface");
                    continue;
                }

                IntPtr buffer = Marshal.AllocHGlobal((int)requiredSize);
                try
                {
                    // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W is 8 on 64-bit Windows, 6 on 32-bit Windows
                    Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetailW(infoSet, ref ifData, buffer, requiredSize, out _, IntPtr.Zero))
                    {
                        string rawPath = Marshal.PtrToStringUni(buffer + 4) ?? "";
                        results.Add(SummarizeUsbDevicePath(rawPath));
                    }
                    else
                    {
                        results.Add("Android WinUSB ADB Interface");
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }
        catch
        {
        }
        finally
        {
            _ = SetupDiDestroyDeviceInfoList(infoSet);
        }

        return results;
    }

    public static int CountPresentAdbInterfaces() => EnumeratePresentAdbInterfaces().Count;

    private static string SummarizeUsbDevicePath(string devicePath)
    {
        // Example devicePath: \\?\usb#vid_0b05&pid_7773&mi_01#7&12345678&0&0001#{f72fe0d4-...}
        // Extract only VID/PID/MI tokens so personal hardware serials are never surfaced or logged.
        if (string.IsNullOrWhiteSpace(devicePath))
        {
            return "Android WinUSB ADB Interface";
        }

        string[] parts = devicePath.Split('#', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
        {
            string hwId = parts[1].ToUpperInvariant();
            string vendorLabel = hwId switch
            {
                var s when s.Contains("VID_2717") => "小米 Xiaomi",
                var s when s.Contains("VID_0B05") => "华硕 ASUS/ROG",
                var s when s.Contains("VID_18D1") => "Google / Android",
                var s when s.Contains("VID_22D9") => "OPPO / 一加 / Realme",
                var s when s.Contains("VID_2D95") => "vivo / iQOO",
                var s when s.Contains("VID_12D1") => "华为 / 荣耀",
                var s when s.Contains("VID_04E8") => "三星 Samsung",
                var s when s.Contains("VID_2A70") => "一加 OnePlus",
                _ => "Android USB"
            };
            return $"{vendorLabel} ({hwId}) · WinUSB ADB 接口就绪";
        }

        return "Android WinUSB ADB Interface";
    }
}
