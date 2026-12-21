using System.Runtime.InteropServices;
using System.Windows;

namespace AShare.Windows;

public partial class App : Application
{
    private static readonly IntPtr DpiAwarenessContextPerMonitorAwareV2 = new(-4);

    protected override void OnStartup(StartupEventArgs e)
    {
        SetProcessDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
        base.OnStartup(e);
    }

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
}
