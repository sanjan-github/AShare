using System.Runtime.InteropServices;

namespace AShare.Windows;

/// <summary>
/// Translates normalized phone touch coordinates on the virtual display into Windows mouse input.
/// </summary>
internal static class WindowsInputInjector
{
    private const uint InputMouse = 0;
    private const uint MouseEventMove = 0x0001;
    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;
    private const uint MouseEventVirtualDesk = 0x4000;
    private const uint MouseEventAbsolute = 0x8000;

    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    public static void InjectTouch(DisplayBounds display, byte action, float normX, float normY)
    {
        if (!float.IsFinite(normX) || !float.IsFinite(normY))
        {
            return;
        }

        var vx = GetSystemMetrics(SmXVirtualScreen);
        var vy = GetSystemMetrics(SmYVirtualScreen);
        var vw = Math.Max(1, GetSystemMetrics(SmCxVirtualScreen));
        var vh = Math.Max(1, GetSystemMetrics(SmCyVirtualScreen));

        var clampedX = Math.Clamp(normX, 0f, 1f);
        var clampedY = Math.Clamp(normY, 0f, 1f);
        var pixelX = display.X + clampedX * (display.Width - 1);
        var pixelY = display.Y + clampedY * (display.Height - 1);

        var absX = (int)Math.Clamp(Math.Round((pixelX - vx) * 65535.0 / Math.Max(1, vw - 1)), 0, 65535);
        var absY = (int)Math.Clamp(Math.Round((pixelY - vy) * 65535.0 / Math.Max(1, vh - 1)), 0, 65535);

        var flags = MouseEventMove | MouseEventAbsolute | MouseEventVirtualDesk;
        if (action == 0)
        {
            flags |= MouseEventLeftDown;
        }
        else if (action == 2)
        {
            flags |= MouseEventLeftUp;
        }

        var input = new INPUT
        {
            type = InputMouse,
            mi = new MOUSEINPUT
            {
                dx = absX,
                dy = absY,
                dwFlags = flags
            }
        };

        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUT
    {
        [FieldOffset(0)]
        public uint type;
        [FieldOffset(8)]
        public MOUSEINPUT mi;
        [FieldOffset(8)]
        public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }
}
