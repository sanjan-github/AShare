using System.Runtime.InteropServices;

namespace AShare.Windows;

internal readonly record struct DisplayBounds(
    string DeviceName,
    int X,
    int Y,
    int Width,
    int Height,
    int RefreshRate);

internal static class VirtualDisplayLocator
{
    private const uint DisplayDeviceAttachedToDesktop = 0x00000001;
    private const uint DisplayDevicePrimaryDevice = 0x00000004;
    private const int EnumCurrentSettings = -1;
    private const uint DmPelsWidth = 0x00080000;
    private const uint DmPelsHeight = 0x00100000;
    private const uint DmDisplayFrequency = 0x00400000;
    private const int DispChangeSuccessful = 0;
    private const uint SdcTopologyInternal = 0x00000001;
    private const uint SdcTopologyExtend = 0x00000004;
    private const uint SdcApply = 0x00000080;

    /// <summary>
    /// Finds the active virtual display's physical bounds, or another non-primary display if present.
    /// </summary>
    public static DisplayBounds? FindVirtualDisplay()
    {
        DisplayBounds? fallbackSecondary = null;

        for (uint index = 0; ; index++)
        {
            var device = DISPLAY_DEVICE.Create();
            if (!EnumDisplayDevices(null, index, ref device, 0))
            {
                break;
            }

            if ((device.StateFlags & DisplayDeviceAttachedToDesktop) == 0)
            {
                continue;
            }

            var mode = DEVMODE.Create();
            if (!EnumDisplaySettingsEx(device.DeviceName, EnumCurrentSettings, ref mode, 0))
            {
                continue;
            }

            var width = mode.dmPelsWidth & ~1;
            var height = mode.dmPelsHeight & ~1;
            if (width <= 0 || height <= 0)
            {
                continue;
            }

            var fps = mode.dmDisplayFrequency is >= 15 and <= 120 ? mode.dmDisplayFrequency : 30;
            var bounds = new DisplayBounds(
                device.DeviceName,
                mode.dmPositionX,
                mode.dmPositionY,
                width,
                height,
                fps);

            if (device.DeviceString.Contains("Virtual Display", StringComparison.OrdinalIgnoreCase) ||
                device.DeviceString.Contains("MttVDD", StringComparison.OrdinalIgnoreCase))
            {
                return bounds;
            }

            if ((device.StateFlags & DisplayDevicePrimaryDevice) == 0 && fallbackSecondary is null)
            {
                fallbackSecondary = bounds;
            }
        }

        return fallbackSecondary;
    }

    /// <summary>
    /// Returns the virtual display when extended or second-screen-only, or the primary display when mirrored (Duplicate).
    /// </summary>
    public static DisplayBounds? FindVirtualOrMirroredDisplay()
    {
        var virtualDisplay = FindVirtualDisplay();
        if (virtualDisplay is not null || !HasVirtualDisplayAdapterOutput())
        {
            return virtualDisplay;
        }

        for (uint index = 0; ; index++)
        {
            var device = DISPLAY_DEVICE.Create();
            if (!EnumDisplayDevices(null, index, ref device, 0))
            {
                break;
            }

            if ((device.StateFlags & DisplayDeviceAttachedToDesktop) == 0)
            {
                continue;
            }

            var mode = DEVMODE.Create();
            if (!EnumDisplaySettingsEx(device.DeviceName, EnumCurrentSettings, ref mode, 0))
            {
                continue;
            }

            var width = mode.dmPelsWidth & ~1;
            var height = mode.dmPelsHeight & ~1;
            if (width <= 0 || height <= 0) continue;
            var fps = mode.dmDisplayFrequency is >= 15 and <= 120 ? mode.dmDisplayFrequency : 60;
            return new DisplayBounds(device.DeviceName, mode.dmPositionX, mode.dmPositionY, width, height, fps);
        }

        return null;
    }

    /// <summary>
    /// Checks whether the virtual display adapter exists even if Windows has not extended onto it yet.
    /// </summary>
    public static bool HasVirtualDisplayAdapterOutput()
    {
        for (uint index = 0; ; index++)
        {
            var device = DISPLAY_DEVICE.Create();
            if (!EnumDisplayDevices(null, index, ref device, 0))
            {
                return false;
            }

            if (device.DeviceString.Contains("Virtual Display", StringComparison.OrdinalIgnoreCase) ||
                device.DeviceString.Contains("MttVDD", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
    }

    /// <summary>
    /// Checks whether the virtual display adapter or any attached virtual monitor (including duplicated modes) is present.
    /// </summary>
    public static bool HasActiveVirtualMonitor()
    {
        if (FindVirtualDisplay() is not null || HasVirtualDisplayAdapterOutput())
        {
            return true;
        }

        for (uint index = 0; ; index++)
        {
            var adapter = DISPLAY_DEVICE.Create();
            if (!EnumDisplayDevices(null, index, ref adapter, 0))
            {
                return false;
            }

            for (uint monIndex = 0; ; monIndex++)
            {
                var monitor = DISPLAY_DEVICE.Create();
                if (!EnumDisplayDevices(adapter.DeviceName, monIndex, ref monitor, 0))
                {
                    break;
                }

                if ((monitor.StateFlags & DisplayDeviceAttachedToDesktop) != 0 &&
                    (monitor.DeviceID.Contains("MTT1337", StringComparison.OrdinalIgnoreCase) ||
                     monitor.DeviceString.Contains("VDD by MTT", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
        }
    }

    /// <summary>
    /// Asks Windows to extend the desktop onto connected displays without restarting the virtual monitor driver.
    /// </summary>
    public static bool TryExtendDesktop()
    {
        return SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, SdcApply | SdcTopologyExtend) == 0;
    }

    /// <summary>
    /// Switches Windows back to the primary display only so windows do not stay off-screen.
    /// </summary>
    public static bool TryRevertToInternalDisplay()
    {
        return SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, SdcApply | SdcTopologyInternal) == 0;
    }

    /// <summary>
    /// Switches the virtual display to a supported target resolution and refresh rate.
    /// </summary>
    public static DisplayBounds TrySetPreferredMode(
        DisplayBounds current,
        int targetWidth,
        int targetHeight,
        int targetRefreshRate)
    {
        if (current.Width == targetWidth && current.Height == targetHeight && current.RefreshRate == targetRefreshRate)
        {
            return current;
        }

        for (int index = 0; ; index++)
        {
            var candidate = DEVMODE.Create();
            if (!EnumDisplaySettingsEx(current.DeviceName, index, ref candidate, 0))
            {
                break;
            }

            if (candidate.dmPelsWidth == targetWidth &&
                candidate.dmPelsHeight == targetHeight &&
                candidate.dmDisplayFrequency == targetRefreshRate)
            {
                candidate.dmFields |= DmPelsWidth | DmPelsHeight | DmDisplayFrequency;
                var result = ChangeDisplaySettingsEx(
                    current.DeviceName,
                    ref candidate,
                    IntPtr.Zero,
                    0,
                    IntPtr.Zero);

                if (result == DispChangeSuccessful)
                {
                    return FindVirtualDisplay() ?? current;
                }

                break;
            }
        }

        return current;
    }

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(
        uint numPathArrayElements,
        IntPtr pathArray,
        uint numModeInfoArrayElements,
        IntPtr modeInfoArray,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(
        string lpszDeviceName,
        ref DEVMODE lpDevMode,
        IntPtr hwnd,
        uint dwflags,
        IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(
        string? lpDevice,
        uint iDevNum,
        ref DISPLAY_DEVICE lpDisplayDevice,
        uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsEx(
        string lpszDeviceName,
        int iModeNum,
        ref DEVMODE lpDevMode,
        uint dwFlags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;

        public static DISPLAY_DEVICE Create() => new()
        {
            cb = Marshal.SizeOf<DISPLAY_DEVICE>(),
            DeviceName = string.Empty,
            DeviceString = string.Empty,
            DeviceID = string.Empty,
            DeviceKey = string.Empty
        };
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        private const int CchDeviceName = 32;
        private const int CchFormName = 32;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchDeviceName)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchFormName)]
        public string dmFormName;
        public ushort dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public uint dmDisplayFlags;
        public int dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;

        public static DEVMODE Create() => new()
        {
            dmDeviceName = string.Empty,
            dmFormName = string.Empty,
            dmSize = (ushort)Marshal.SizeOf<DEVMODE>()
        };
    }
}
