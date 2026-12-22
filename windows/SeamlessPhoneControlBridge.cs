using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace AShare.Windows;

internal enum PhoneScreenEdge
{
    Right,
    Left
}

/// <summary>
/// Seamless screen-edge cursor and keyboard handoff for Control Phone (Mouse &amp; Keyboard only).
/// Connects directly to scrcpy-server's control socket via ADB and emulates UHID mouse + keyboard
/// without capturing or locking the cursor behind an Alt hotkey.
/// </summary>
internal sealed class SeamlessPhoneControlBridge
{
    private const byte MsgTypeUhidCreate = 12;
    private const byte MsgTypeUhidInput = 13;
    private const ushort KeyboardUhidId = 1;
    private const ushort MouseUhidId = 2;

    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonDown = 0x0204;
    private const int WmRButtonUp = 0x0205;
    private const int WmMButtonDown = 0x0207;
    private const int WmMButtonUp = 0x0208;
    private const int WmMouseWheel = 0x020A;
    private const int WmXButtonDown = 0x020B;
    private const int WmXButtonUp = 0x020C;
    private const int WmMouseHWheel = 0x020E;

    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    // Standard 8-byte USB HID Boot Keyboard report descriptor
    private static readonly byte[] KeyboardReportDesc =
    [
        0x05, 0x01,       // Usage Page (Generic Desktop)
        0x09, 0x06,       // Usage (Keyboard)
        0xA1, 0x01,       // Collection (Application)
        0x05, 0x07,       //   Usage Page (Keyboard/Keypad)
        0x19, 0xE0,       //   Usage Minimum (Left Control)
        0x29, 0xE7,       //   Usage Maximum (Right GUI)
        0x15, 0x00,       //   Logical Minimum (0)
        0x25, 0x01,       //   Logical Maximum (1)
        0x75, 0x01,       //   Report Size (1)
        0x95, 0x08,       //   Report Count (8)
        0x81, 0x02,       //   Input (Data, Variable, Absolute)
        0x95, 0x01,       //   Report Count (1)
        0x75, 0x08,       //   Report Size (8)
        0x81, 0x01,       //   Input (Constant)
        0x95, 0x06,       //   Report Count (6)
        0x75, 0x08,       //   Report Size (8)
        0x15, 0x00,       //   Logical Minimum (0)
        0x26, 0xFF, 0x00, //   Logical Maximum (255)
        0x19, 0x00,       //   Usage Minimum (0)
        0x2A, 0xFF, 0x00, //   Usage Maximum (255)
        0x81, 0x00,       //   Input (Data, Array)
        0xC0              // End Collection
    ];

    // Standard 5-button mouse with 16-bit relative X/Y and vertical + horizontal wheel (7-byte report)
    private static readonly byte[] MouseReportDesc =
    [
        0x05, 0x01,       // Usage Page (Generic Desktop)
        0x09, 0x02,       // Usage (Mouse)
        0xA1, 0x01,       // Collection (Application)
        0x09, 0x01,       //   Usage (Pointer)
        0xA1, 0x00,       //   Collection (Physical)
        0x05, 0x09,       //     Usage Page (Button)
        0x19, 0x01,       //     Usage Minimum (Button 1)
        0x29, 0x05,       //     Usage Maximum (Button 5)
        0x15, 0x00,       //     Logical Minimum (0)
        0x25, 0x01,       //     Logical Maximum (1)
        0x95, 0x05,       //     Report Count (5)
        0x75, 0x01,       //     Report Size (1)
        0x81, 0x02,       //     Input (Data, Variable, Absolute)
        0x95, 0x01,       //     Report Count (1)
        0x75, 0x03,       //     Report Size (3)
        0x81, 0x01,       //     Input (Constant)
        0x05, 0x01,       //     Usage Page (Generic Desktop)
        0x09, 0x30,       //     Usage (X)
        0x09, 0x31,       //     Usage (Y)
        0x16, 0x01, 0x80, //     Logical Minimum (-32767)
        0x26, 0xFF, 0x7F, //     Logical Maximum (32767)
        0x75, 0x10,       //     Report Size (16)
        0x95, 0x02,       //     Report Count (2)
        0x81, 0x06,       //     Input (Data, Variable, Relative)
        0x09, 0x38,       //     Usage (Wheel)
        0x15, 0x81,       //     Logical Minimum (-127)
        0x25, 0x7F,       //     Logical Maximum (127)
        0x75, 0x08,       //     Report Size (8)
        0x95, 0x01,       //     Report Count (1)
        0x81, 0x06,       //     Input (Data, Variable, Relative)
        0x05, 0x0C,       //     Usage Page (Consumer)
        0x0A, 0x38, 0x02, //     Usage (AC Pan)
        0x15, 0x81,       //     Logical Minimum (-127)
        0x25, 0x7F,       //     Logical Maximum (127)
        0x75, 0x08,       //     Report Size (8)
        0x95, 0x01,       //     Report Count (1)
        0x81, 0x06,       //     Input (Data, Variable, Relative)
        0xC0,             //   End Collection (Physical)
        0xC0              // End Collection (Application)
    ];

    private readonly SemaphoreSlim lifecycleLock = new(1, 1);
    private Process? serverProcess;
    private TcpClient? controlClient;
    private NetworkStream? controlStream;
    private CancellationTokenSource? sessionCts;
    private Channel<BridgeEvent>? sendChannel;
    private Task? writerTask;
    private Task? readerTask;
    private string? forwardedPortSpec;
    private string? activeSerial;

    private PhoneScreenEdge activeEdge = PhoneScreenEdge.Right;
    private int phoneWidth = 1080;
    private int phoneHeight = 2400;

    private IntPtr mouseHook = IntPtr.Zero;
    private IntPtr keyboardHook = IntPtr.Zero;
    private LowLevelHookProc? mouseHookDelegate;
    private LowLevelHookProc? keyboardHookDelegate;

    private Window? cursorHideWindow;
    private IntPtr cursorHideHwnd = IntPtr.Zero;
    private Window? edgeBadgeWindow;
    private TextBlock? edgeBadgeText;

    private bool isControllingPhone;
    private bool awaitingAnchorLock;
    private long anchorLockDeadlineTickMs;
    private bool stopRequested;
    private int anchorX;
    private int anchorY;
    private int virtualPhoneX;
    private int virtualPhoneY;
    private byte mouseButtons;
    private byte keyModifiers;
    private readonly List<byte> pressedKeys = new(6);
    private long cooldownUntilTickMs;
    private bool settingCursorProgrammatically;

    private enum BridgeEventKind : byte
    {
        MouseMove,
        MouseReport,
        KeyboardReport,
        RawPacket
    }

    private readonly struct BridgeEvent
    {
        public BridgeEventKind Kind { get; init; }
        public byte Buttons { get; init; }
        public short Dx { get; init; }
        public short Dy { get; init; }
        public sbyte VWheel { get; init; }
        public sbyte HWheel { get; init; }
        public byte[]? Payload { get; init; }
    }

    public bool IsRunning => controlClient is { Connected: true } && serverProcess is { HasExited: false };
    public bool IsControllingPhone => isControllingPhone;

    public event Action<string?>? SessionEnded;
    public event Action<bool>? PhoneFocusChanged;

    public void SetEdge(PhoneScreenEdge edge)
    {
        activeEdge = edge;
        UpdateEdgeBadgeLabel();
    }

    public async Task StartAsync(string scrcpyExePath, string serial, PhoneScreenEdge edge)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            throw new ArgumentException("Select a phone before starting Control Phone mode.", nameof(serial));
        }

        var scrcpyDir = Path.GetDirectoryName(scrcpyExePath)
            ?? throw new IOException("Invalid phone control tool directory.");
        var serverJarPath = Path.Combine(scrcpyDir, "scrcpy-server");
        if (!File.Exists(serverJarPath))
        {
            throw new FileNotFoundException("Phone control server (scrcpy-server) was not found.", serverJarPath);
        }

        await lifecycleLock.WaitAsync();
        try
        {
            if (IsRunning)
            {
                throw new InvalidOperationException("Phone control is already running.");
            }

            stopRequested = false;
            activeEdge = edge;
            activeSerial = serial;

            (phoneWidth, phoneHeight) = await QueryPhoneScreenSizeAsync(serial);

            await AdbClient.RunAdbAsync("-s", serial, "push", serverJarPath, "/data/local/tmp/scrcpy-server.jar");

            var localPort = AllocateLoopbackPort();
            var scid = Random.Shared.Next(1, 0x7FFFFFFF);
            var scidHex = scid.ToString("x8");
            forwardedPortSpec = $"tcp:{localPort}";
            await AdbClient.RunAdbAsync("-s", serial, "forward", forwardedPortSpec, $"localabstract:scrcpy_{scidHex}");

            var adbPath = AdbClient.GetBundledAdbPath();
            var startInfo = new ProcessStartInfo(adbPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            startInfo.ArgumentList.Add("-s");
            startInfo.ArgumentList.Add(serial);
            startInfo.ArgumentList.Add("shell");
            startInfo.ArgumentList.Add("CLASSPATH=/data/local/tmp/scrcpy-server.jar");
            startInfo.ArgumentList.Add("app_process");
            startInfo.ArgumentList.Add("/");
            startInfo.ArgumentList.Add("com.genymobile.scrcpy.Server");
            startInfo.ArgumentList.Add("5.1");
            startInfo.ArgumentList.Add($"scid={scidHex}");
            startInfo.ArgumentList.Add("tunnel_forward=true");
            startInfo.ArgumentList.Add("video=false");
            startInfo.ArgumentList.Add("audio=false");
            startInfo.ArgumentList.Add("control=true");
            startInfo.ArgumentList.Add("send_device_meta=false");
            startInfo.ArgumentList.Add("send_dummy_byte=true");
            startInfo.ArgumentList.Add("cleanup=false");
            startInfo.ArgumentList.Add("clipboard_autosync=false");

            var stdoutBuilder = new StringBuilder();
            var stderrBuilder = new StringBuilder();
            var outputLock = new object();

            var proc = new Process
            {
                StartInfo = startInfo,
                EnableRaisingEvents = true
            };
            proc.OutputDataReceived += (_, args) =>
            {
                if (args.Data is not null) lock (outputLock) stdoutBuilder.AppendLine(args.Data);
            };
            proc.ErrorDataReceived += (_, args) =>
            {
                if (args.Data is not null) lock (outputLock) stderrBuilder.AppendLine(args.Data);
            };

            if (!proc.Start())
            {
                proc.Dispose();
                throw new IOException("Windows could not start the phone control bridge.");
            }
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            serverProcess = proc;

            var client = await ConnectAndReadDummyByteAsync(localPort, proc, stdoutBuilder, stderrBuilder, outputLock);
            controlClient = client;
            var stream = client.GetStream();
            controlStream = stream;

            // Register UHID keyboard (id=1) and UHID relative mouse (id=2)
            await stream.WriteAsync(BuildUhidCreateMessage(KeyboardUhidId, 0x18D1, 0x4EE1, "AShare Keyboard", KeyboardReportDesc));
            await stream.WriteAsync(BuildUhidCreateMessage(MouseUhidId, 0x18D1, 0x4EE2, "AShare Mouse", MouseReportDesc));
            await stream.FlushAsync();

            var cts = new CancellationTokenSource();
            sessionCts = cts;
            sendChannel = Channel.CreateUnbounded<BridgeEvent>(new UnboundedChannelOptions { SingleReader = true });
            writerTask = Task.Run(() => RunWriterLoopAsync(stream, sendChannel.Reader, cts.Token));
            readerTask = Task.Run(() => RunReaderLoopAsync(stream, proc, stdoutBuilder, stderrBuilder, outputLock, cts.Token));

            InstallHooksOnUiThread();
        }
        catch
        {
            await CleanupInternalAsync();
            throw;
        }
        finally
        {
            lifecycleLock.Release();
        }
    }

    public async Task StopAsync()
    {
        await lifecycleLock.WaitAsync();
        try
        {
            stopRequested = true;
            await CleanupInternalAsync();
        }
        finally
        {
            lifecycleLock.Release();
        }
    }

    private static async Task<(int Width, int Height)> QueryPhoneScreenSizeAsync(string serial)
    {
        try
        {
            var output = await AdbClient.RunAdbAsync("-s", serial, "shell", "wm", "size");
            var matches = Regex.Matches(output, @"(\d{3,5})x(\d{3,5})");
            if (matches.Count > 0)
            {
                var last = matches[^1]; // Prefer Override size if listed after Physical size
                if (int.TryParse(last.Groups[1].Value, out var w) &&
                    int.TryParse(last.Groups[2].Value, out var h) &&
                    w >= 200 && h >= 200)
                {
                    return (w, h);
                }
            }
        }
        catch (Exception)
        {
            // Fall back to 1080x2400 when wm size is unavailable.
        }
        return (1080, 2400);
    }

    private static int AllocateLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<TcpClient> ConnectAndReadDummyByteAsync(
        int port,
        Process proc,
        StringBuilder stdoutBuilder,
        StringBuilder stderrBuilder,
        object outputLock)
    {
        var deadline = Environment.TickCount64 + 4500;
        while (Environment.TickCount64 < deadline)
        {
            if (proc.HasExited)
            {
                string stdoutText, stderrText;
                lock (outputLock)
                {
                    stdoutText = stdoutBuilder.ToString();
                    stderrText = stderrBuilder.ToString();
                }
                throw new IOException(ScrcpyController.TranslateScrcpyError(stderrText, stdoutText, proc.ExitCode));
            }

            var client = new TcpClient { NoDelay = true };
            try
            {
                await client.ConnectAsync(IPAddress.Loopback, port);
                var stream = client.GetStream();
                using var readTimeout = new CancellationTokenSource(3000);
                var buf = new byte[1];
                var n = await stream.ReadAsync(buf, readTimeout.Token);
                if (n == 1)
                {
                    return client;
                }
                client.Dispose();
            }
            catch (Exception)
            {
                client.Dispose();
            }

            await Task.Delay(50);
        }

        string outText, errText;
        lock (outputLock)
        {
            outText = stdoutBuilder.ToString();
            errText = stderrBuilder.ToString();
        }
        if (!string.IsNullOrWhiteSpace(errText) || !string.IsNullOrWhiteSpace(outText))
        {
            throw new IOException(ScrcpyController.TranslateScrcpyError(errText, outText, 1));
        }
        throw new TimeoutException("Timed out waiting for phone control service to respond over ADB.");
    }

    private async Task RunWriterLoopAsync(NetworkStream stream, ChannelReader<BridgeEvent> reader, CancellationToken token)
    {
        var batchBuffer = new MemoryStream(512);
        try
        {
            while (await reader.WaitToReadAsync(token))
            {
                batchBuffer.SetLength(0);
                var hasPendingMove = false;
                byte pendingButtons = 0;
                int accumDx = 0;
                int accumDy = 0;

                void FlushPendingMove()
                {
                    if (!hasPendingMove)
                    {
                        return;
                    }
                    hasPendingMove = false;
                    while (accumDx != 0 || accumDy != 0)
                    {
                        var stepX = (short)Math.Clamp(accumDx, -32767, 32767);
                        var stepY = (short)Math.Clamp(accumDy, -32767, 32767);
                        WriteMousePacket(batchBuffer, pendingButtons, stepX, stepY, 0, 0);
                        accumDx -= stepX;
                        accumDy -= stepY;
                    }
                }

                while (reader.TryRead(out var ev))
                {
                    switch (ev.Kind)
                    {
                        case BridgeEventKind.MouseMove:
                            if (hasPendingMove && pendingButtons != ev.Buttons)
                            {
                                FlushPendingMove();
                            }
                            hasPendingMove = true;
                            pendingButtons = ev.Buttons;
                            accumDx += ev.Dx;
                            accumDy += ev.Dy;
                            break;
                        case BridgeEventKind.MouseReport:
                            FlushPendingMove();
                            WriteMousePacket(batchBuffer, ev.Buttons, ev.Dx, ev.Dy, ev.VWheel, ev.HWheel);
                            break;
                        case BridgeEventKind.KeyboardReport:
                        case BridgeEventKind.RawPacket:
                            FlushPendingMove();
                            if (ev.Payload is not null)
                            {
                                batchBuffer.Write(ev.Payload, 0, ev.Payload.Length);
                            }
                            break;
                    }
                }

                FlushPendingMove();

                if (batchBuffer.Length > 0)
                {
                    await stream.WriteAsync(batchBuffer.GetBuffer().AsMemory(0, (int)batchBuffer.Length), token);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (IOException)
        {
            // Connection closed.
        }
        catch (ObjectDisposedException)
        {
            // Disposed during teardown.
        }
    }

    private static void WriteMousePacket(MemoryStream destination, byte buttons, short dx, short dy, sbyte vWheel, sbyte hWheel)
    {
        Span<byte> report = stackalloc byte[7];
        report[0] = buttons;
        BinaryPrimitives.WriteInt16LittleEndian(report.Slice(1, 2), dx);
        BinaryPrimitives.WriteInt16LittleEndian(report.Slice(3, 2), dy);
        report[5] = unchecked((byte)vWheel);
        report[6] = unchecked((byte)hWheel);
        var packet = BuildUhidInputMessage(MouseUhidId, report);
        destination.Write(packet, 0, packet.Length);
    }

    private async Task RunReaderLoopAsync(
        NetworkStream stream,
        Process proc,
        StringBuilder stdoutBuilder,
        StringBuilder stderrBuilder,
        object outputLock,
        CancellationToken token)
    {
        var buffer = new byte[1024];
        try
        {
            while (!token.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(buffer, token);
                if (read <= 0)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (IOException)
        {
            // Socket disconnected.
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        if (stopRequested || token.IsCancellationRequested)
        {
            return;
        }

        string stdoutText, stderrText;
        lock (outputLock)
        {
            stdoutText = stdoutBuilder.ToString();
            stderrText = stderrBuilder.ToString();
        }
        var exitCode = proc.HasExited ? proc.ExitCode : 1;
        var errorMessage = (!string.IsNullOrWhiteSpace(stderrText) || !string.IsNullOrWhiteSpace(stdoutText))
            ? ScrcpyController.TranslateScrcpyError(stderrText, stdoutText, exitCode)
            : "Phone control connection ended.";

        await Application.Current.Dispatcher.InvokeAsync(async () =>
        {
            await CleanupInternalAsync();
            SessionEnded?.Invoke(errorMessage);
        });
    }

    private void InstallHooksOnUiThread()
    {
        var dispatcher = Application.Current.Dispatcher;
        if (!dispatcher.CheckAccess())
        {
            dispatcher.Invoke(InstallHooksOnUiThread);
            return;
        }

        EnsureOverlayWindows();
        mouseHookDelegate = MouseHookCallback;
        keyboardHookDelegate = KeyboardHookCallback;

        var moduleHandle = GetModuleHandle(null);
        mouseHook = SetWindowsHookEx(WhMouseLl, mouseHookDelegate, moduleHandle, 0);
        keyboardHook = SetWindowsHookEx(WhKeyboardLl, keyboardHookDelegate, moduleHandle, 0);
        if (mouseHook == IntPtr.Zero || keyboardHook == IntPtr.Zero)
        {
            UninstallHooksOnUiThread();
            throw new IOException("Windows blocked global mouse/keyboard hook registration.");
        }
    }

    private void UninstallHooksOnUiThread()
    {
        var dispatcher = Application.Current.Dispatcher;
        if (!dispatcher.CheckAccess())
        {
            dispatcher.Invoke(UninstallHooksOnUiThread);
            return;
        }

        if (isControllingPhone)
        {
            ExitPhoneControl(0.5);
        }

        if (mouseHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(mouseHook);
            mouseHook = IntPtr.Zero;
        }
        if (keyboardHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(keyboardHook);
            keyboardHook = IntPtr.Zero;
        }
        mouseHookDelegate = null;
        keyboardHookDelegate = null;

        cursorHideWindow?.Close();
        cursorHideWindow = null;
        cursorHideHwnd = IntPtr.Zero;
        edgeBadgeWindow?.Close();
        edgeBadgeWindow = null;
        edgeBadgeText = null;
    }

    private void EnsureOverlayWindows()
    {
        if (cursorHideWindow is null)
        {
            cursorHideWindow = new Window
            {
                Width = 64,
                Height = 64,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true,
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                ShowInTaskbar = false,
                Topmost = true,
                ShowActivated = false,
                Cursor = Cursors.None
            };
            cursorHideWindow.SourceInitialized += (_, _) =>
            {
                cursorHideHwnd = new WindowInteropHelper(cursorHideWindow).Handle;
                var exStyle = GetWindowLong(cursorHideHwnd, GwlExStyle);
                SetWindowLong(cursorHideHwnd, GwlExStyle, exStyle | WsExToolWindow | WsExNoActivate);
            };
            cursorHideWindow.Left = -32000;
            cursorHideWindow.Top = -32000;
            cursorHideWindow.Show();
            cursorHideHwnd = new WindowInteropHelper(cursorHideWindow).Handle;
        }

        if (edgeBadgeWindow is null)
        {
            edgeBadgeText = new TextBlock
            {
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            };
            var border = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(235, 13, 122, 117)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 6, 12, 6),
                Child = edgeBadgeText
            };
            edgeBadgeWindow = new Window
            {
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                Topmost = true,
                ShowActivated = false,
                Content = border
            };
            edgeBadgeWindow.SourceInitialized += (_, _) =>
            {
                var hwnd = new WindowInteropHelper(edgeBadgeWindow).Handle;
                var exStyle = GetWindowLong(hwnd, GwlExStyle);
                SetWindowLong(hwnd, GwlExStyle, exStyle | WsExToolWindow | WsExNoActivate | WsExTransparent);
            };
            UpdateEdgeBadgeLabel();
            edgeBadgeWindow.Left = -32000;
            edgeBadgeWindow.Top = -32000;
            edgeBadgeWindow.Show();
            edgeBadgeWindow.Hide();
        }
    }

    private void UpdateEdgeBadgeLabel()
    {
        if (edgeBadgeText is null)
        {
            return;
        }
        edgeBadgeText.Text = activeEdge == PhoneScreenEdge.Right
            ? "Controlling phone — move mouse left to return"
            : "Controlling phone — move mouse right to return";
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
        {
            return CallNextHookEx(mouseHook, nCode, wParam, lParam);
        }

        var hookStruct = Marshal.PtrToStructure<MsLlHookStruct>(lParam);
        var msg = wParam.ToInt32();

        var vsLeft = GetSystemMetrics(SmXVirtualScreen);
        var vsTop = GetSystemMetrics(SmYVirtualScreen);
        var vsWidth = Math.Max(1, GetSystemMetrics(SmCxVirtualScreen));
        var vsHeight = Math.Max(1, GetSystemMetrics(SmCyVirtualScreen));
        var vsRight = vsLeft + vsWidth - 1;

        if (!isControllingPhone)
        {
            if (msg == WmMouseMove &&
                !settingCursorProgrammatically &&
                Environment.TickCount64 >= cooldownUntilTickMs)
            {
                var hitRight = activeEdge == PhoneScreenEdge.Right && hookStruct.pt.x >= vsRight;
                var hitLeft = activeEdge == PhoneScreenEdge.Left && hookStruct.pt.x <= vsLeft;
                if (hitRight || hitLeft)
                {
                    EnterPhoneControl(hookStruct.pt.y, vsLeft, vsTop, vsWidth, vsHeight);
                    return (IntPtr)1;
                }
            }
            return CallNextHookEx(mouseHook, nCode, wParam, lParam);
        }

        if (settingCursorProgrammatically)
        {
            return CallNextHookEx(mouseHook, nCode, wParam, lParam);
        }

        switch (msg)
        {
            case WmMouseMove:
            {
                if (awaitingAnchorLock)
                {
                    var landed = Math.Abs(hookStruct.pt.x - anchorX) <= 3 && Math.Abs(hookStruct.pt.y - anchorY) <= 3;
                    if (landed || Environment.TickCount64 >= anchorLockDeadlineTickMs)
                    {
                        awaitingAnchorLock = false;
                    }
                    return (IntPtr)1;
                }

                var dx = hookStruct.pt.x - anchorX;
                var dy = hookStruct.pt.y - anchorY;
                if (dx == 0 && dy == 0)
                {
                    return (IntPtr)1;
                }

                virtualPhoneY = Math.Clamp(virtualPhoneY + dy, 0, phoneHeight - 1);
                virtualPhoneX += dx;

                if (activeEdge == PhoneScreenEdge.Right && virtualPhoneX < -10)
                {
                    ExitPhoneControl(virtualPhoneY / (double)Math.Max(1, phoneHeight - 1));
                    return (IntPtr)1;
                }
                if (activeEdge == PhoneScreenEdge.Left && virtualPhoneX > phoneWidth + 10)
                {
                    ExitPhoneControl(virtualPhoneY / (double)Math.Max(1, phoneHeight - 1));
                    return (IntPtr)1;
                }

                if (activeEdge == PhoneScreenEdge.Right && virtualPhoneX >= phoneWidth)
                {
                    virtualPhoneX = phoneWidth - 1;
                }
                else if (activeEdge == PhoneScreenEdge.Left && virtualPhoneX < 0)
                {
                    virtualPhoneX = 0;
                }

                sendChannel?.Writer.TryWrite(new BridgeEvent
                {
                    Kind = BridgeEventKind.MouseMove,
                    Buttons = mouseButtons,
                    Dx = (short)Math.Clamp(dx, -32767, 32767),
                    Dy = (short)Math.Clamp(dy, -32767, 32767)
                });
                return (IntPtr)1;
            }
            case WmLButtonDown:
                mouseButtons |= 0x01;
                EnqueueMouseReport(mouseButtons, 0, 0, 0, 0);
                return (IntPtr)1;
            case WmLButtonUp:
                mouseButtons &= unchecked((byte)~0x01);
                EnqueueMouseReport(mouseButtons, 0, 0, 0, 0);
                return (IntPtr)1;
            case WmRButtonDown:
                mouseButtons |= 0x02;
                EnqueueMouseReport(mouseButtons, 0, 0, 0, 0);
                return (IntPtr)1;
            case WmRButtonUp:
                mouseButtons &= unchecked((byte)~0x02);
                EnqueueMouseReport(mouseButtons, 0, 0, 0, 0);
                return (IntPtr)1;
            case WmMButtonDown:
                mouseButtons |= 0x04;
                EnqueueMouseReport(mouseButtons, 0, 0, 0, 0);
                return (IntPtr)1;
            case WmMButtonUp:
                mouseButtons &= unchecked((byte)~0x04);
                EnqueueMouseReport(mouseButtons, 0, 0, 0, 0);
                return (IntPtr)1;
            case WmXButtonDown:
            {
                var xBtn = (int)((hookStruct.mouseData >> 16) & 0xFFFF);
                if (xBtn == 1) mouseButtons |= 0x08;
                else if (xBtn == 2) mouseButtons |= 0x10;
                EnqueueMouseReport(mouseButtons, 0, 0, 0, 0);
                return (IntPtr)1;
            }
            case WmXButtonUp:
            {
                var xBtn = (int)((hookStruct.mouseData >> 16) & 0xFFFF);
                if (xBtn == 1) mouseButtons &= unchecked((byte)~0x08);
                else if (xBtn == 2) mouseButtons &= unchecked((byte)~0x10);
                EnqueueMouseReport(mouseButtons, 0, 0, 0, 0);
                return (IntPtr)1;
            }
            case WmMouseWheel:
            {
                var delta = unchecked((short)((hookStruct.mouseData >> 16) & 0xFFFF));
                var notches = (sbyte)Math.Clamp((int)Math.Round(delta / 120.0), -127, 127);
                if (notches != 0)
                {
                    EnqueueMouseReport(mouseButtons, 0, 0, notches, 0);
                }
                return (IntPtr)1;
            }
            case WmMouseHWheel:
            {
                var delta = unchecked((short)((hookStruct.mouseData >> 16) & 0xFFFF));
                var notches = (sbyte)Math.Clamp((int)Math.Round(delta / 120.0), -127, 127);
                if (notches != 0)
                {
                    EnqueueMouseReport(mouseButtons, 0, 0, 0, notches);
                }
                return (IntPtr)1;
            }
            default:
                return (IntPtr)1;
        }
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0 || !isControllingPhone)
        {
            return CallNextHookEx(keyboardHook, nCode, wParam, lParam);
        }

        var kb = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
        var msg = wParam.ToInt32();
        var isDown = msg == WmKeyDown || msg == WmSysKeyDown;
        var isUp = msg == WmKeyUp || msg == WmSysKeyUp;
        if (!isDown && !isUp)
        {
            return CallNextHookEx(keyboardHook, nCode, wParam, lParam);
        }

        var vk = (int)kb.vkCode;
        var isExtended = (kb.flags & 0x01) != 0;

        // Emergency escape (Ctrl + Alt + Esc) if user ever wants to jump back without sliding mouse
        if (isDown && vk == 0x1B && (keyModifiers & 0x11) != 0 && (keyModifiers & 0x44) != 0)
        {
            ExitPhoneControl(virtualPhoneY / (double)Math.Max(1, phoneHeight - 1));
            return (IntPtr)1;
        }

        if (TryMapModifierBit(vk, isExtended, out var modBit))
        {
            if (isDown) keyModifiers |= modBit;
            else keyModifiers &= unchecked((byte)~modBit);
            EnqueueKeyboardReport();
            return (IntPtr)1;
        }

        if (TryMapHidUsage(vk, isExtended, out var hidUsage))
        {
            if (isDown)
            {
                if (!pressedKeys.Contains(hidUsage) && pressedKeys.Count < 6)
                {
                    pressedKeys.Add(hidUsage);
                }
            }
            else
            {
                pressedKeys.Remove(hidUsage);
            }
            EnqueueKeyboardReport();
        }

        return (IntPtr)1;
    }

    private void EnterPhoneControl(int entryWinY, int vsLeft, int vsTop, int vsWidth, int vsHeight)
    {
        isControllingPhone = true;
        awaitingAnchorLock = true;
        anchorLockDeadlineTickMs = Environment.TickCount64 + 80;
        mouseButtons = 0;
        keyModifiers = 0;
        pressedKeys.Clear();

        var yNorm = Math.Clamp((entryWinY - vsTop) / (double)Math.Max(1, vsHeight - 1), 0.0, 1.0);
        virtualPhoneY = (int)Math.Round(yNorm * (phoneHeight - 1));
        virtualPhoneX = activeEdge == PhoneScreenEdge.Right ? 24 : (phoneWidth - 25);

        anchorX = vsLeft + vsWidth / 2;
        anchorY = vsTop + vsHeight / 2;

        if (cursorHideHwnd != IntPtr.Zero)
        {
            SetWindowPos(cursorHideHwnd, new IntPtr(-1), anchorX - 32, anchorY - 32, 64, 64, 0x0010 | 0x0040);
        }

        _ = Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (edgeBadgeWindow is not null && isControllingPhone)
            {
                UpdateEdgeBadgeLabel();
                edgeBadgeWindow.Top = 16.0;
                edgeBadgeWindow.Left = activeEdge == PhoneScreenEdge.Right
                    ? Math.Max(16.0, SystemParameters.WorkArea.Right - 310)
                    : SystemParameters.WorkArea.Left + 16;
                edgeBadgeWindow.Show();
            }
            PhoneFocusChanged?.Invoke(true);
        });

        settingCursorProgrammatically = true;
        try
        {
            SetCursorPos(anchorX, anchorY);
        }
        finally
        {
            settingCursorProgrammatically = false;
        }

        // Home Android's pointer cleanly in one batched write using modest Y steps to avoid acceleration overshoot
        using var homing = new MemoryStream(256);
        if (activeEdge == PhoneScreenEdge.Right)
        {
            WriteMousePacket(homing, 0, -4000, -4000, 0, 0);
            WriteMousePacket(homing, 0, 12, 0, 0, 0);
        }
        else
        {
            WriteMousePacket(homing, 0, 4000, -4000, 0, 0);
            WriteMousePacket(homing, 0, -12, 0, 0, 0);
        }
        var remainingY = virtualPhoneY;
        while (remainingY > 0)
        {
            var step = (short)Math.Min(24, remainingY);
            WriteMousePacket(homing, 0, 0, step, 0, 0);
            remainingY -= step;
        }
        sendChannel?.Writer.TryWrite(new BridgeEvent
        {
            Kind = BridgeEventKind.RawPacket,
            Payload = homing.ToArray()
        });
    }

    private void ExitPhoneControl(double yNorm)
    {
        isControllingPhone = false;
        awaitingAnchorLock = false;
        cooldownUntilTickMs = Environment.TickCount64 + 200;

        if (mouseButtons != 0)
        {
            mouseButtons = 0;
            EnqueueMouseReport(0, 0, 0, 0, 0);
        }
        if (keyModifiers != 0 || pressedKeys.Count > 0)
        {
            keyModifiers = 0;
            pressedKeys.Clear();
            EnqueueKeyboardReport();
        }

        if (cursorHideHwnd != IntPtr.Zero)
        {
            SetWindowPos(cursorHideHwnd, new IntPtr(-1), -32000, -32000, 64, 64, 0x0010);
        }
        _ = Application.Current.Dispatcher.BeginInvoke(() =>
        {
            edgeBadgeWindow?.Hide();
            PhoneFocusChanged?.Invoke(false);
        });

        var vsLeft = GetSystemMetrics(SmXVirtualScreen);
        var vsTop = GetSystemMetrics(SmYVirtualScreen);
        var vsWidth = Math.Max(1, GetSystemMetrics(SmCxVirtualScreen));
        var vsHeight = Math.Max(1, GetSystemMetrics(SmCyVirtualScreen));
        var vsRight = vsLeft + vsWidth - 1;

        var returnX = activeEdge == PhoneScreenEdge.Right ? vsRight - 14 : vsLeft + 14;
        var returnY = vsTop + (int)Math.Round(Math.Clamp(yNorm, 0.0, 1.0) * Math.Max(1, vsHeight - 1));

        settingCursorProgrammatically = true;
        try
        {
            SetCursorPos(returnX, returnY);
        }
        finally
        {
            settingCursorProgrammatically = false;
        }
    }

    private void EnqueueMouseReport(byte buttons, short dx, short dy, sbyte vWheel, sbyte hWheel)
    {
        sendChannel?.Writer.TryWrite(new BridgeEvent
        {
            Kind = BridgeEventKind.MouseReport,
            Buttons = buttons,
            Dx = dx,
            Dy = dy,
            VWheel = vWheel,
            HWheel = hWheel
        });
    }

    private void EnqueueKeyboardReport()
    {
        var report = new byte[8];
        report[0] = keyModifiers;
        for (var i = 0; i < pressedKeys.Count && i < 6; i++)
        {
            report[2 + i] = pressedKeys[i];
        }
        sendChannel?.Writer.TryWrite(new BridgeEvent
        {
            Kind = BridgeEventKind.KeyboardReport,
            Payload = BuildUhidInputMessage(KeyboardUhidId, report)
        });
    }

    private static byte[] BuildUhidCreateMessage(ushort id, ushort vendorId, ushort productId, string name, byte[] reportDesc)
    {
        var nameBytes = Encoding.UTF8.GetBytes(name);
        var nameLen = Math.Min(255, nameBytes.Length);
        var buf = new byte[1 + 2 + 2 + 2 + 1 + nameLen + 2 + reportDesc.Length];
        var offset = 0;
        buf[offset++] = MsgTypeUhidCreate;
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(offset, 2), id); offset += 2;
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(offset, 2), vendorId); offset += 2;
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(offset, 2), productId); offset += 2;
        buf[offset++] = (byte)nameLen;
        Buffer.BlockCopy(nameBytes, 0, buf, offset, nameLen); offset += nameLen;
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(offset, 2), (ushort)reportDesc.Length); offset += 2;
        Buffer.BlockCopy(reportDesc, 0, buf, offset, reportDesc.Length);
        return buf;
    }

    private static byte[] BuildUhidInputMessage(ushort id, ReadOnlySpan<byte> report)
    {
        var buf = new byte[1 + 2 + 2 + report.Length];
        buf[0] = MsgTypeUhidInput;
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(1, 2), id);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(3, 2), (ushort)report.Length);
        report.CopyTo(buf.AsSpan(5));
        return buf;
    }

    private async Task CleanupInternalAsync()
    {
        UninstallHooksOnUiThread();

        try { sessionCts?.Cancel(); } catch (ObjectDisposedException) { }
        sendChannel?.Writer.TryComplete();

        try { controlStream?.Dispose(); } catch (IOException) { }
        try { controlClient?.Dispose(); } catch (IOException) { }
        controlStream = null;
        controlClient = null;

        if (writerTask is not null)
        {
            try { await writerTask; } catch (Exception) { }
            writerTask = null;
        }
        if (readerTask is not null)
        {
            try { await readerTask; } catch (Exception) { }
            readerTask = null;
        }

        if (serverProcess is not null)
        {
            try
            {
                if (!serverProcess.HasExited)
                {
                    serverProcess.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException) { }
            serverProcess.Dispose();
            serverProcess = null;
        }

        if (forwardedPortSpec is not null && activeSerial is not null)
        {
            try
            {
                await AdbClient.RunAdbAsync("-s", activeSerial, "forward", "--remove", forwardedPortSpec);
            }
            catch (Exception)
            {
                // Ignore if device already disconnected.
            }
        }

        forwardedPortSpec = null;
        activeSerial = null;
        sessionCts?.Dispose();
        sessionCts = null;
        sendChannel = null;
    }

    private static bool TryMapModifierBit(int vk, bool isExtended, out byte bit)
    {
        switch (vk)
        {
            case 0xA2: bit = 0x01; return true; // LControl
            case 0xA0: bit = 0x02; return true; // LShift
            case 0xA4: bit = 0x04; return true; // LAlt
            case 0x5B: bit = 0x08; return true; // LWin
            case 0xA3: bit = 0x10; return true; // RControl
            case 0xA1: bit = 0x20; return true; // RShift
            case 0xA5: bit = 0x40; return true; // RAlt
            case 0x5C: bit = 0x80; return true; // RWin
            case 0x11: bit = (byte)(isExtended ? 0x10 : 0x01); return true; // Generic Ctrl
            case 0x10: bit = 0x02; return true; // Generic Shift
            case 0x12: bit = (byte)(isExtended ? 0x40 : 0x04); return true; // Generic Alt
            default: bit = 0; return false;
        }
    }

    private static bool TryMapHidUsage(int vk, bool isExtended, out byte usage)
    {
        if (vk is >= 0x41 and <= 0x5A) // A..Z
        {
            usage = (byte)(0x04 + (vk - 0x41));
            return true;
        }
        if (vk is >= 0x31 and <= 0x39) // 1..9
        {
            usage = (byte)(0x1E + (vk - 0x31));
            return true;
        }
        if (vk is >= 0x70 and <= 0x7B) // F1..F12
        {
            usage = (byte)(0x3A + (vk - 0x70));
            return true;
        }
        if (vk is >= 0x61 and <= 0x69) // Numpad 1..9
        {
            usage = (byte)(0x59 + (vk - 0x61));
            return true;
        }

        usage = vk switch
        {
            0x30 => 0x27, // 0
            0x0D => (byte)(isExtended ? 0x58 : 0x28), // Enter / Numpad Enter
            0x1B => 0x29, // Escape (Android Back)
            0x08 => 0x2A, // Backspace
            0x09 => 0x2B, // Tab
            0x20 => 0x2C, // Space
            0xBD => 0x2D, // -
            0xBB => 0x2E, // =
            0xDB => 0x2F, // [
            0xDD => 0x30, // ]
            0xDC => 0x31, // \
            0xBA => 0x33, // ;
            0xDE => 0x34, // '
            0xC0 => 0x35, // `
            0xBC => 0x36, // ,
            0xBE => 0x37, // .
            0xBF => 0x38, // /
            0x14 => 0x39, // Caps Lock
            0x2C => 0x46, // PrintScreen
            0x91 => 0x47, // ScrollLock
            0x13 => 0x48, // Pause
            0x2D => 0x49, // Insert
            0x24 => 0x4A, // Home
            0x21 => 0x4B, // PageUp
            0x2E => 0x4C, // Delete
            0x23 => 0x4D, // End
            0x22 => 0x4E, // PageDown
            0x27 => 0x4F, // Right
            0x25 => 0x50, // Left
            0x28 => 0x51, // Down
            0x26 => 0x52, // Up
            0x90 => 0x53, // NumLock
            0x6F => 0x54, // Numpad /
            0x6A => 0x55, // Numpad *
            0x6D => 0x56, // Numpad -
            0x6B => 0x57, // Numpad +
            0x60 => 0x62, // Numpad 0
            0x6E => 0x63, // Numpad .
            0x5D => 0x65, // Application / Menu
            _ => 0
        };
        return usage != 0;
    }

    private delegate IntPtr LowLevelHookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsLlHookStruct
    {
        public PointStruct pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelHookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
}
