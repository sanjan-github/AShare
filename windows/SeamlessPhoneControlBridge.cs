using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace AShare.Windows;

internal enum PhoneScreenEdge
{
    Right,
    Left
}

/// <summary>
/// Seamless screen-edge cursor and keyboard handoff for Control Phone (Mouse &amp; Keyboard only).
/// Zero-allocation unsafe WH_MOUSE_LL / WM_INPUT (Raw Input) on a dedicated AboveNormal Win32 thread,
/// 125 Hz (8 ms) paced 5-byte scrcpy UHID mouse reports, no live ADB polling, and Esc = universal Android Back.
/// </summary>
internal sealed class SeamlessPhoneControlBridge
{
    private const byte MsgTypeSetClipboard = 9;
    private const byte MsgTypeUhidCreate = 12;
    private const byte MsgTypeUhidInput = 13;
    private const byte MsgTypeBackOrScreenOn = 4;
    private const byte DeviceMsgTypeClipboard = 0;
    private const byte DeviceMsgTypeAckClipboard = 1;
    private const byte DeviceMsgTypeUhidOutput = 2;
    private const int MaxClipboardUtf8Bytes = 262130;
    private const int VkLButton = 0x01;
    private const ushort KeyboardUhidId = 1;
    private const ushort MouseUhidId = 2;

    private const int ExitEdgeMarginPx = 240;
    private const int EntryOffsetPx = 80;
    private const int WriterPaceMs = 8;

    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;
    private const int WmDestroy = 0x0002;
    private const int WmDisplayChange = 0x007E;
    private const int WmInput = 0x00FF;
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
    private const int WmWtsSessionChange = 0x02B1;
    private const int WmQuit = 0x0012;

    private const int SmCxCursor = 13;
    private const int SmCyCursor = 14;
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    private const uint MonitorDefaultToPrimary = 1;
    private const uint WsPopup = 0x80000000;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExTopmost = 0x00000008;
    private const uint WsExLayered = 0x00080000;
    private const uint WsExTransparent = 0x00000020;
    private const uint WsExNoActivate = 0x08000000;
    private const uint LwaAlpha = 0x00000002;
    private const int SwShowNoActivate = 4;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpHideWindow = 0x0080;

    private const uint RidInput = 0x10000003;
    private const uint RimTypeMouse = 0;
    private const uint RidevInputSink = 0x00000100;
    private const ushort MouseMoveAbsolute = 0x0001;
    private const uint NotifyForThisSession = 0;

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
        0x09, 0x38,       //     Usage (Wheel)
        0x15, 0x81,       //     Logical Minimum (-127)
        0x25, 0x7F,       //     Logical Maximum (127)
        0x75, 0x08,       //     Report Size (8)
        0x95, 0x03,       //     Report Count (3)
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
    private readonly ConcurrentQueue<byte[]> immediatePackets = new();
    private readonly AutoResetEvent writerWakeEvent = new(false);

    private Process? serverProcess;
    private TcpClient? controlClient;
    private NetworkStream? controlStream;
    private CancellationTokenSource? sessionCts;
    private Thread? writerThread;
    private Task? readerTask;
    private string? forwardedPortSpec;
    private string? activeSerial;

    private int activeEdgeValue = (int)PhoneScreenEdge.Right;
    private double speedMultiplier = 0.5;
    private int phoneWidth = 1080;
    private int phoneHeight = 2400;

    private int cachedVsLeft;
    private int cachedVsTop;
    private int cachedVsRight = 1919;
    private int cachedVsHeight = 1080;

    private Thread? inputThread;
    private uint inputThreadId;
    private IntPtr nativeHwnd = IntPtr.Zero;
    private IntPtr blankCursor = IntPtr.Zero;
    private IntPtr mouseHook = IntPtr.Zero;
    private IntPtr keyboardHook = IntPtr.Zero;
    private WndProcDelegate? wndProcDelegate;
    private LowLevelHookProc? mouseHookDelegate;
    private LowLevelHookProc? keyboardHookDelegate;

    private Window? edgeBadgeWindow;
    private TextBlock? edgeBadgeText;
    private volatile Window? edgeDropWindow;
    private Border? edgeDropBorder;
    private TextBlock? edgeDropText;
    private volatile bool edgeDropActive;
    private long lastEdgeDropTriggerMs;
    private long clipboardSequence = 1;

    private volatile bool isControllingPhone;
    private volatile bool stopRequested;
    private int anchorX;
    private int anchorY;
    private int virtualPhoneX;
    private int virtualPhoneY;
    private double carryDx;
    private double carryDy;
    private int pendingDx;
    private int pendingDy;
    private int sharedButtons;
    private byte keyModifiers;
    private readonly List<byte> pressedKeys = new(6);
    private bool escConsumedDown;
    private long cooldownUntilTickMs;
    private bool crashGuardsRegistered;

    public bool IsRunning => controlClient is { Connected: true } && serverProcess is { HasExited: false };
    public bool IsControllingPhone => isControllingPhone;

    public event Action<string?>? SessionEnded;
    public event Action<bool>? PhoneFocusChanged;
    public event Action<string>? ClipboardTextReceived;
    public event Action<IReadOnlyList<string>>? FilesDroppedOnEdge;

    public void SendClipboardText(string text)
    {
        if (!IsRunning || string.IsNullOrEmpty(text))
        {
            return;
        }

        var utf8 = Encoding.UTF8.GetBytes(text);
        var byteLen = utf8.Length;
        if (byteLen > MaxClipboardUtf8Bytes)
        {
            byteLen = MaxClipboardUtf8Bytes;
            while (byteLen > 0 && (utf8[byteLen] & 0xC0) == 0x80)
            {
                byteLen--;
            }
        }

        var seq = Interlocked.Increment(ref clipboardSequence);
        var packet = new byte[14 + byteLen];
        packet[0] = MsgTypeSetClipboard;
        BinaryPrimitives.WriteInt64BigEndian(packet.AsSpan(1, 8), seq);
        packet[9] = 0; // paste = false (set device clipboard silently for Ctrl+V)
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(10, 4), byteLen);
        Buffer.BlockCopy(utf8, 0, packet, 14, byteLen);

        immediatePackets.Enqueue(packet);
        writerWakeEvent.Set();
    }

    public void SetEdge(PhoneScreenEdge edge)
    {
        Volatile.Write(ref activeEdgeValue, (int)edge);
        _ = Application.Current?.Dispatcher.BeginInvoke(UpdateEdgeBadgeLabel);
    }

    public void SetSpeedMultiplier(double multiplier)
    {
        Volatile.Write(ref speedMultiplier, Math.Clamp(multiplier, 0.2, 4.0));
    }

    public async Task StartAsync(string scrcpyExePath, string serial, PhoneScreenEdge edge, double initialSpeedMultiplier = 0.5)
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
            Volatile.Write(ref activeEdgeValue, (int)edge);
            Volatile.Write(ref speedMultiplier, Math.Clamp(initialSpeedMultiplier, 0.2, 4.0));
            activeSerial = serial;
            Interlocked.Exchange(ref pendingDx, 0);
            Interlocked.Exchange(ref pendingDy, 0);
            Interlocked.Exchange(ref sharedButtons, 0);
            while (immediatePackets.TryDequeue(out _)) { }

            // Query current orientation/size once at session start; do not poll ADB while mouse input is active.
            var (w, h) = await QueryPhoneScreenSizeAsync(serial);
            Volatile.Write(ref phoneWidth, w);
            Volatile.Write(ref phoneHeight, h);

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
            startInfo.ArgumentList.Add("clipboard_autosync=true");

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
                if (args.Data is not null)
                {
                    lock (outputLock)
                    {
                        if (stdoutBuilder.Length < 32768) stdoutBuilder.AppendLine(args.Data);
                    }
                }
            };
            proc.ErrorDataReceived += (_, args) =>
            {
                if (args.Data is not null)
                {
                    lock (outputLock)
                    {
                        if (stderrBuilder.Length < 32768) stderrBuilder.AppendLine(args.Data);
                    }
                }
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

            await stream.WriteAsync(BuildUhidCreateMessage(KeyboardUhidId, 0x18D1, 0x4EE1, "AShare Keyboard", KeyboardReportDesc));
            await stream.WriteAsync(BuildUhidCreateMessage(MouseUhidId, 0x18D1, 0x4EE2, "AShare Mouse", MouseReportDesc));
            await stream.FlushAsync();

            var cts = new CancellationTokenSource();
            sessionCts = cts;

            RegisterCrashSafetyGuards();
            PrepareEdgeBadgeOnUiThread();
            StartWriterThread(stream, cts.Token);
            readerTask = Task.Run(() => RunReaderLoopAsync(stream, proc, stdoutBuilder, stderrBuilder, outputLock, cts.Token));
            StartDedicatedInputThread();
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
            var displayOutput = await AdbClient.RunAdbAsync("-s", serial, "shell", "dumpsys", "window", "displays");
            var curMatch = Regex.Match(displayOutput, @"cur=(\d{3,5})x(\d{3,5})");
            if (curMatch.Success &&
                int.TryParse(curMatch.Groups[1].Value, CultureInfo.InvariantCulture, out var cw) &&
                int.TryParse(curMatch.Groups[2].Value, CultureInfo.InvariantCulture, out var ch) &&
                cw >= 200 && ch >= 200)
            {
                return (cw, ch);
            }
        }
        catch (Exception)
        {
            // Fall back to wm size.
        }

        try
        {
            var output = await AdbClient.RunAdbAsync("-s", serial, "shell", "wm", "size");
            var matches = Regex.Matches(output, @"(\d{3,5})x(\d{3,5})");
            if (matches.Count > 0)
            {
                var last = matches[^1];
                if (int.TryParse(last.Groups[1].Value, CultureInfo.InvariantCulture, out var w) &&
                    int.TryParse(last.Groups[2].Value, CultureInfo.InvariantCulture, out var h) &&
                    w >= 200 && h >= 200)
                {
                    return (w, h);
                }
            }
        }
        catch (Exception)
        {
            // Default portrait bounds.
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

    private void StartWriterThread(NetworkStream stream, CancellationToken token)
    {
        writerThread = new Thread(() => RunWriterThreadProc(stream, token))
        {
            Name = "ASharePhoneControlWriter",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal
        };
        writerThread.Start();
    }

    private void RunWriterThreadProc(NetworkStream stream, CancellationToken token)
    {
        var timerPeriodEnabled = TimeBeginPeriod(1) == 0;
        using var batchBuffer = new MemoryStream(512);
        try
        {
            while (!token.IsCancellationRequested)
            {
                writerWakeEvent.WaitOne(WriterPaceMs);
                if (token.IsCancellationRequested)
                {
                    break;
                }

                batchBuffer.SetLength(0);

                var dx = Interlocked.Exchange(ref pendingDx, 0);
                var dy = Interlocked.Exchange(ref pendingDy, 0);
                var buttons = (byte)Volatile.Read(ref sharedButtons);
                while (dx != 0 || dy != 0)
                {
                    var stepX = (sbyte)Math.Clamp(dx, -127, 127);
                    var stepY = (sbyte)Math.Clamp(dy, -127, 127);
                    WriteMousePacket(batchBuffer, buttons, stepX, stepY, 0, 0);
                    dx -= stepX;
                    dy -= stepY;
                }

                while (immediatePackets.TryDequeue(out var packet))
                {
                    batchBuffer.Write(packet, 0, packet.Length);
                }

                if (batchBuffer.Length > 0)
                {
                    stream.Write(batchBuffer.GetBuffer(), 0, (int)batchBuffer.Length);
                }
            }
        }
        catch (IOException)
        {
            // Socket closed.
        }
        catch (ObjectDisposedException)
        {
            // Disposed during teardown.
        }
        finally
        {
            if (timerPeriodEnabled)
            {
                _ = TimeEndPeriod(1);
            }
        }
    }

    private async Task RunReaderLoopAsync(
        NetworkStream stream,
        Process proc,
        StringBuilder stdoutBuilder,
        StringBuilder stderrBuilder,
        object outputLock,
        CancellationToken token)
    {
        var typeBuf = new byte[1];
        var lenBuf = new byte[4];
        var ackBuf = new byte[8];
        try
        {
            while (!token.IsCancellationRequested)
            {
                await stream.ReadExactlyAsync(typeBuf, token);
                switch (typeBuf[0])
                {
                    case DeviceMsgTypeClipboard:
                    {
                        await stream.ReadExactlyAsync(lenBuf, token);
                        var len = BinaryPrimitives.ReadInt32BigEndian(lenBuf);
                        if (len < 0 || len > 1024 * 1024)
                        {
                            return;
                        }
                        if (len > 0)
                        {
                            var payload = new byte[len];
                            await stream.ReadExactlyAsync(payload, token);
                            var text = Encoding.UTF8.GetString(payload);
                            ClipboardTextReceived?.Invoke(text);
                        }
                        break;
                    }
                    case DeviceMsgTypeAckClipboard:
                    {
                        await stream.ReadExactlyAsync(ackBuf, token);
                        break;
                    }
                    case DeviceMsgTypeUhidOutput:
                    {
                        await stream.ReadExactlyAsync(lenBuf, token);
                        var size = BinaryPrimitives.ReadUInt16BigEndian(lenBuf.AsSpan(2, 2));
                        if (size > 0)
                        {
                            var skip = new byte[size];
                            await stream.ReadExactlyAsync(skip, token);
                        }
                        break;
                    }
                    default:
                        return;
                }
            }
        }
        catch (EndOfStreamException)
        {
            // Socket closed cleanly.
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

        await lifecycleLock.WaitAsync();
        try
        {
            if (stopRequested)
            {
                return;
            }
            await CleanupInternalAsync(fromReaderTask: true);
        }
        finally
        {
            lifecycleLock.Release();
        }
        _ = Application.Current?.Dispatcher.BeginInvoke(() => SessionEnded?.Invoke(errorMessage));
    }

    private void UpdateCachedScreenBounds()
    {
        cachedVsLeft = GetSystemMetrics(SmXVirtualScreen);
        cachedVsTop = GetSystemMetrics(SmYVirtualScreen);
        var vsWidth = Math.Max(1, GetSystemMetrics(SmCxVirtualScreen));
        cachedVsHeight = Math.Max(1, GetSystemMetrics(SmCyVirtualScreen));
        cachedVsRight = cachedVsLeft + vsWidth - 1;
    }

    private void StartDedicatedInputThread()
    {
        using var ready = new ManualResetEventSlim(false);
        Exception? startupError = null;

        inputThread = new Thread(() =>
        {
            inputThreadId = GetCurrentThreadId();
            var hInstance = GetModuleHandle(null);
            var className = $"AShareRawInput_{Guid.NewGuid():N}";
            IntPtr atom = IntPtr.Zero;

            try
            {
                UpdateCachedScreenBounds();

                var cxCursor = Math.Max(16, GetSystemMetrics(SmCxCursor));
                var cyCursor = Math.Max(16, GetSystemMetrics(SmCyCursor));
                var planeBytes = ((cxCursor + 7) / 8) * cyCursor;
                var andPlane = new byte[planeBytes];
                Array.Fill(andPlane, (byte)0xFF);
                var xorPlane = new byte[planeBytes];
                blankCursor = CreateCursor(hInstance, 0, 0, cxCursor, cyCursor, andPlane, xorPlane);

                wndProcDelegate = NativeWndProc;
                var wndClass = new WndClassEx
                {
                    cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProcDelegate),
                    hInstance = hInstance,
                    hCursor = blankCursor,
                    lpszClassName = className
                };
                atom = RegisterClassExW(ref wndClass);
                if (atom == IntPtr.Zero)
                {
                    throw new IOException("Windows could not register the input bridge window class.");
                }

                nativeHwnd = CreateWindowExW(
                    WsExTopmost | WsExToolWindow | WsExNoActivate | WsExLayered,
                    className,
                    "AShareInputAnchor",
                    WsPopup,
                    -32000, -32000, 64, 64,
                    IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
                if (nativeHwnd == IntPtr.Zero)
                {
                    throw new IOException("Windows could not create the input bridge window.");
                }

                _ = SetLayeredWindowAttributes(nativeHwnd, 0, 1, LwaAlpha);
                _ = ShowWindow(nativeHwnd, SwShowNoActivate);

                var rawDevice = new RawInputDevice
                {
                    usUsagePage = 0x01,
                    usUsage = 0x02,
                    dwFlags = RidevInputSink,
                    hwndTarget = nativeHwnd
                };
                if (!RegisterRawInputDevices([rawDevice], 1, (uint)Marshal.SizeOf<RawInputDevice>()))
                {
                    throw new IOException("Windows could not register raw mouse input.");
                }

                _ = WTSRegisterSessionNotification(nativeHwnd, NotifyForThisSession);

                mouseHookDelegate = MouseHookCallback;
                keyboardHookDelegate = KeyboardHookCallback;
                mouseHook = SetWindowsHookEx(WhMouseLl, mouseHookDelegate, hInstance, 0);
                keyboardHook = SetWindowsHookEx(WhKeyboardLl, keyboardHookDelegate, hInstance, 0);
                if (mouseHook == IntPtr.Zero || keyboardHook == IntPtr.Zero)
                {
                    throw new IOException("Windows blocked global mouse/keyboard hook registration.");
                }
            }
            catch (Exception ex)
            {
                startupError = ex;
                ready.Set();
                CleanupNativeThreadResources(className, hInstance, atom != IntPtr.Zero);
                return;
            }

            ready.Set();

            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                _ = TranslateMessage(ref msg);
                _ = DispatchMessageW(ref msg);
            }

            CleanupNativeThreadResources(className, hInstance, atom != IntPtr.Zero);
        })
        {
            Name = "AShareRawInputLoop",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal
        };
        inputThread.SetApartmentState(ApartmentState.STA);
        inputThread.Start();

        ready.Wait();
        if (startupError is not null)
        {
            throw startupError;
        }
    }

    private void CleanupNativeThreadResources(string className, IntPtr hInstance, bool unregisterClass)
    {
        if (isControllingPhone)
        {
            ExitPhoneControl(0.5);
        }
        else
        {
            _ = ClipCursor(IntPtr.Zero);
        }

        if (mouseHook != IntPtr.Zero)
        {
            _ = UnhookWindowsHookEx(mouseHook);
            mouseHook = IntPtr.Zero;
        }
        if (keyboardHook != IntPtr.Zero)
        {
            _ = UnhookWindowsHookEx(keyboardHook);
            keyboardHook = IntPtr.Zero;
        }
        if (nativeHwnd != IntPtr.Zero)
        {
            _ = WTSUnRegisterSessionNotification(nativeHwnd);
            _ = DestroyWindow(nativeHwnd);
            nativeHwnd = IntPtr.Zero;
        }
        if (unregisterClass)
        {
            _ = UnregisterClassW(className, hInstance);
        }
        if (blankCursor != IntPtr.Zero)
        {
            _ = DestroyCursor(blankCursor);
            blankCursor = IntPtr.Zero;
        }

        mouseHookDelegate = null;
        keyboardHookDelegate = null;
        wndProcDelegate = null;
        inputThreadId = 0;
    }

    private void StopDedicatedInputThread()
    {
        var thread = inputThread;
        var tid = inputThreadId;
        if (thread is null)
        {
            return;
        }

        if (tid != 0)
        {
            _ = PostThreadMessageW(tid, WmQuit, IntPtr.Zero, IntPtr.Zero);
        }
        if (Thread.CurrentThread != thread)
        {
            _ = thread.Join(1500);
        }
        inputThread = null;
        _ = ClipCursor(IntPtr.Zero);
    }

    private IntPtr NativeWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WmInput:
                if (isControllingPhone)
                {
                    ProcessRawInputMessage(lParam);
                }
                return DefWindowProcW(hwnd, msg, wParam, lParam);
            case WmDisplayChange:
                UpdateCachedScreenBounds();
                if (isControllingPhone)
                {
                    ExitPhoneControl(0.5);
                }
                return IntPtr.Zero;
            case WmWtsSessionChange:
                if (isControllingPhone)
                {
                    ExitPhoneControl(0.5);
                }
                return IntPtr.Zero;
            case WmDestroy:
                return IntPtr.Zero;
            default:
                return DefWindowProcW(hwnd, msg, wParam, lParam);
        }
    }

    private unsafe void ProcessRawInputMessage(IntPtr hRawInput)
    {
        // Fast single-call stackalloc read (zero heap allocations, zero GCHandle)
        byte* buf = stackalloc byte[64];
        uint dataSize = 64;
        var headerSize = (uint)sizeof(RawInputHeader);
        var copied = GetRawInputDataPtr(hRawInput, RidInput, (IntPtr)buf, ref dataSize, headerSize);
        if (copied == uint.MaxValue || copied < (uint)sizeof(RawInputMousePacket))
        {
            return;
        }

        RawInputMousePacket* packet = (RawInputMousePacket*)buf;
        if (packet->header.dwType != RimTypeMouse)
        {
            return;
        }

        if ((packet->mouse.usFlags & MouseMoveAbsolute) != 0)
        {
            return;
        }

        var rawDx = packet->mouse.lLastX;
        var rawDy = packet->mouse.lLastY;
        if (rawDx == 0 && rawDy == 0)
        {
            return;
        }

        var scale = Volatile.Read(ref speedMultiplier);
        var sx = rawDx * scale + carryDx;
        var sy = rawDy * scale + carryDy;
        var moveX = (int)Math.Truncate(sx);
        var moveY = (int)Math.Truncate(sy);
        carryDx = sx - moveX;
        carryDy = sy - moveY;

        if (moveX == 0 && moveY == 0)
        {
            return;
        }

        var pw = Volatile.Read(ref phoneWidth);
        var ph = Volatile.Read(ref phoneHeight);
        var edge = (PhoneScreenEdge)Volatile.Read(ref activeEdgeValue);

        virtualPhoneY = Math.Clamp(virtualPhoneY + moveY, 0, ph - 1);
        virtualPhoneX += moveX;

        if (edge == PhoneScreenEdge.Right && virtualPhoneX < -ExitEdgeMarginPx)
        {
            ExitPhoneControl(virtualPhoneY / (double)Math.Max(1, ph - 1));
            return;
        }
        if (edge == PhoneScreenEdge.Left && virtualPhoneX > pw + ExitEdgeMarginPx)
        {
            ExitPhoneControl(virtualPhoneY / (double)Math.Max(1, ph - 1));
            return;
        }

        if (edge == PhoneScreenEdge.Right && virtualPhoneX >= pw)
        {
            virtualPhoneX = pw - 1;
        }
        else if (edge == PhoneScreenEdge.Left && virtualPhoneX < 0)
        {
            virtualPhoneX = 0;
        }

        Interlocked.Add(ref pendingDx, moveX);
        Interlocked.Add(ref pendingDy, moveY);
    }

    private unsafe IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
        {
            return CallNextHookEx(mouseHook, nCode, wParam, lParam);
        }

        MsLlHookStruct* hookStruct = (MsLlHookStruct*)lParam;
        var msg = (int)wParam;

        if (!isControllingPhone)
        {
            if (msg == WmLButtonUp)
            {
                if (edgeDropWindow is not null && !edgeDropActive)
                {
                    _ = Application.Current?.Dispatcher.BeginInvoke(HideEdgeDropWindow);
                }
                return CallNextHookEx(mouseHook, nCode, wParam, lParam);
            }

            if (msg == WmMouseMove && Environment.TickCount64 >= Volatile.Read(ref cooldownUntilTickMs))
            {
                var edge = (PhoneScreenEdge)Volatile.Read(ref activeEdgeValue);
                var leftDown = (GetAsyncKeyState(VkLButton) & 0x8000) != 0;
                if (leftDown)
                {
                    var nearRight = edge == PhoneScreenEdge.Right && hookStruct->pt.x >= cachedVsRight - 20;
                    var nearLeft = edge == PhoneScreenEdge.Left && hookStruct->pt.x <= cachedVsLeft + 20;
                    if (nearRight || nearLeft)
                    {
                        var nowMs = Environment.TickCount64;
                        if (nowMs - Volatile.Read(ref lastEdgeDropTriggerMs) > 250)
                        {
                            Volatile.Write(ref lastEdgeDropTriggerMs, nowMs);
                            var cursorY = hookStruct->pt.y;
                            _ = Application.Current?.Dispatcher.BeginInvoke(() => ShowEdgeDropZoneTemporarily(edge, cursorY));
                        }
                    }
                    else if (!edgeDropActive)
                    {
                        _ = Application.Current?.Dispatcher.BeginInvoke(HideEdgeDropWindow);
                    }
                    return CallNextHookEx(mouseHook, nCode, wParam, lParam);
                }

                var hitRight = edge == PhoneScreenEdge.Right && hookStruct->pt.x >= cachedVsRight;
                var hitLeft = edge == PhoneScreenEdge.Left && hookStruct->pt.x <= cachedVsLeft;
                if (hitRight || hitLeft)
                {
                    _ = Application.Current?.Dispatcher.BeginInvoke(HideEdgeDropWindow);
                    EnterPhoneControl(hookStruct->pt.y);
                    return (IntPtr)1;
                }
            }
            return CallNextHookEx(mouseHook, nCode, wParam, lParam);
        }

        switch (msg)
        {
            case WmMouseMove:
                return (IntPtr)1;
            case WmLButtonDown:
                SetButtonMask(0x01, down: true);
                return (IntPtr)1;
            case WmLButtonUp:
                SetButtonMask(0x01, down: false);
                return (IntPtr)1;
            case WmRButtonDown:
                SetButtonMask(0x02, down: true);
                return (IntPtr)1;
            case WmRButtonUp:
                SetButtonMask(0x02, down: false);
                return (IntPtr)1;
            case WmMButtonDown:
                SetButtonMask(0x04, down: true);
                return (IntPtr)1;
            case WmMButtonUp:
                SetButtonMask(0x04, down: false);
                return (IntPtr)1;
            case WmXButtonDown:
            {
                var xBtn = (int)((hookStruct->mouseData >> 16) & 0xFFFF);
                if (xBtn == 1) SetButtonMask(0x08, down: true);
                else if (xBtn == 2) SetButtonMask(0x10, down: true);
                return (IntPtr)1;
            }
            case WmXButtonUp:
            {
                var xBtn = (int)((hookStruct->mouseData >> 16) & 0xFFFF);
                if (xBtn == 1) SetButtonMask(0x08, down: false);
                else if (xBtn == 2) SetButtonMask(0x10, down: false);
                return (IntPtr)1;
            }
            case WmMouseWheel:
            {
                var delta = unchecked((short)((hookStruct->mouseData >> 16) & 0xFFFF));
                var notches = (sbyte)Math.Clamp((int)Math.Round(delta / 120.0), -127, 127);
                if (notches != 0)
                {
                    EnqueueImmediateMouseReport((byte)Volatile.Read(ref sharedButtons), 0, 0, notches, 0);
                }
                return (IntPtr)1;
            }
            case WmMouseHWheel:
            {
                var delta = unchecked((short)((hookStruct->mouseData >> 16) & 0xFFFF));
                var notches = (sbyte)Math.Clamp((int)Math.Round(delta / 120.0), -127, 127);
                if (notches != 0)
                {
                    EnqueueImmediateMouseReport((byte)Volatile.Read(ref sharedButtons), 0, 0, 0, notches);
                }
                return (IntPtr)1;
            }
            default:
                return (IntPtr)1;
        }
    }

    private void SetButtonMask(byte bit, bool down)
    {
        var current = (byte)Volatile.Read(ref sharedButtons);
        var updated = down ? (byte)(current | bit) : (byte)(current & ~bit);
        Volatile.Write(ref sharedButtons, updated);
        EnqueueImmediateMouseReport(updated, 0, 0, 0, 0);
    }

    private unsafe IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0 || !isControllingPhone)
        {
            return CallNextHookEx(keyboardHook, nCode, wParam, lParam);
        }

        KbdLlHookStruct* kb = (KbdLlHookStruct*)lParam;
        var msg = (int)wParam;
        var isDown = msg == WmKeyDown || msg == WmSysKeyDown;
        var isUp = msg == WmKeyUp || msg == WmSysKeyUp;
        if (!isDown && !isUp)
        {
            return CallNextHookEx(keyboardHook, nCode, wParam, lParam);
        }

        var vk = (int)kb->vkCode;
        var isExtended = (kb->flags & 0x01) != 0;

        if (isDown && vk == 0x1B && (keyModifiers & 0x11) != 0 && (keyModifiers & 0x44) != 0)
        {
            var ph = Math.Max(1, Volatile.Read(ref phoneHeight) - 1);
            ExitPhoneControl(virtualPhoneY / (double)ph);
            return (IntPtr)1;
        }

        if (vk == 0x1B)
        {
            if (isDown)
            {
                escConsumedDown = true;
                immediatePackets.Enqueue([MsgTypeBackOrScreenOn, 0]);
                writerWakeEvent.Set();
            }
            else if (escConsumedDown)
            {
                escConsumedDown = false;
                immediatePackets.Enqueue([MsgTypeBackOrScreenOn, 1]);
                writerWakeEvent.Set();
            }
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

    private unsafe void EnterPhoneControl(int entryWinY)
    {
        var pw = Volatile.Read(ref phoneWidth);
        var ph = Volatile.Read(ref phoneHeight);
        var edge = (PhoneScreenEdge)Volatile.Read(ref activeEdgeValue);

        var yNorm = Math.Clamp((entryWinY - cachedVsTop) / (double)Math.Max(1, cachedVsHeight - 1), 0.0, 1.0);
        virtualPhoneY = (int)Math.Round(yNorm * (ph - 1));
        virtualPhoneX = edge == PhoneScreenEdge.Right ? EntryOffsetPx : (pw - 1 - EntryOffsetPx);
        carryDx = 0;
        carryDy = 0;
        Interlocked.Exchange(ref pendingDx, 0);
        Interlocked.Exchange(ref pendingDy, 0);
        Volatile.Write(ref sharedButtons, 0);
        keyModifiers = 0;
        pressedKeys.Clear();
        escConsumedDown = false;

        var primaryMon = MonitorFromPoint(new PointStruct { x = 0, y = 0 }, MonitorDefaultToPrimary);
        var monInfo = new MonitorInfo { cbSize = (uint)sizeof(MonitorInfo) };
        if (GetMonitorInfoW(primaryMon, ref monInfo))
        {
            anchorX = (monInfo.rcMonitor.left + monInfo.rcMonitor.right) / 2;
            anchorY = (monInfo.rcMonitor.top + monInfo.rcMonitor.bottom) / 2;
        }
        else
        {
            anchorX = (cachedVsLeft + cachedVsRight) / 2;
            anchorY = cachedVsTop + cachedVsHeight / 2;
        }

        isControllingPhone = true;

        if (nativeHwnd != IntPtr.Zero)
        {
            _ = SetWindowPos(nativeHwnd, new IntPtr(-1), anchorX - 32, anchorY - 32, 64, 64, SwpNoActivate | SwpShowWindow);
        }

        var clip = new RectStruct { left = anchorX, top = anchorY, right = anchorX + 1, bottom = anchorY + 1 };
        _ = ClipCursor(ref clip);
        _ = SetCursorPos(anchorX, anchorY);

        // Compact homing sweep (~12 packets total so /dev/uhid drains immediately without stutter)
        using var homing = new MemoryStream(160);
        var cornerDx = (sbyte)(edge == PhoneScreenEdge.Right ? -127 : 127);
        for (var i = 0; i < 8; i++)
        {
            WriteMousePacket(homing, 0, cornerDx, -127, 0, 0);
        }
        WriteMousePacket(homing, 0, (sbyte)(edge == PhoneScreenEdge.Right ? 24 : -24), 0, 0, 0);
        var scaledTargetY = (int)Math.Round(virtualPhoneY * 0.65);
        var remainingY = scaledTargetY;
        while (remainingY > 0)
        {
            var step = (sbyte)Math.Min(120, remainingY);
            WriteMousePacket(homing, 0, 0, step, 0, 0);
            remainingY -= step;
        }
        immediatePackets.Enqueue(homing.ToArray());
        writerWakeEvent.Set();

        _ = Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (edgeBadgeWindow is not null && isControllingPhone)
            {
                UpdateEdgeBadgeLabel();
                edgeBadgeWindow.Top = 16.0;
                edgeBadgeWindow.Left = edge == PhoneScreenEdge.Right
                    ? Math.Max(16.0, SystemParameters.WorkArea.Right - 360)
                    : SystemParameters.WorkArea.Left + 16;
                edgeBadgeWindow.Show();
            }
            PhoneFocusChanged?.Invoke(true);
        });
    }

    private void ExitPhoneControl(double yNorm)
    {
        isControllingPhone = false;
        Volatile.Write(ref cooldownUntilTickMs, Environment.TickCount64 + 260);
        carryDx = 0;
        carryDy = 0;
        Interlocked.Exchange(ref pendingDx, 0);
        Interlocked.Exchange(ref pendingDy, 0);

        if (Volatile.Read(ref sharedButtons) != 0)
        {
            Volatile.Write(ref sharedButtons, 0);
            EnqueueImmediateMouseReport(0, 0, 0, 0, 0);
        }
        if (keyModifiers != 0 || pressedKeys.Count > 0)
        {
            keyModifiers = 0;
            pressedKeys.Clear();
            EnqueueKeyboardReport();
        }
        if (escConsumedDown)
        {
            escConsumedDown = false;
            immediatePackets.Enqueue([MsgTypeBackOrScreenOn, 1]);
            writerWakeEvent.Set();
        }

        _ = ClipCursor(IntPtr.Zero);

        if (nativeHwnd != IntPtr.Zero)
        {
            _ = SetWindowPos(nativeHwnd, new IntPtr(-1), -32000, -32000, 64, 64, SwpNoActivate | SwpHideWindow);
        }

        var edge = (PhoneScreenEdge)Volatile.Read(ref activeEdgeValue);
        var returnX = edge == PhoneScreenEdge.Right ? cachedVsRight - 24 : cachedVsLeft + 24;
        var returnY = cachedVsTop + (int)Math.Round(Math.Clamp(yNorm, 0.0, 1.0) * Math.Max(1, cachedVsHeight - 1));
        _ = SetCursorPos(returnX, returnY);

        _ = Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            edgeBadgeWindow?.Hide();
            PhoneFocusChanged?.Invoke(false);
        });
    }

    private void PrepareEdgeBadgeOnUiThread()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }
        if (!dispatcher.CheckAccess())
        {
            dispatcher.Invoke(PrepareEdgeBadgeOnUiThread);
            return;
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
                var hwnd = new System.Windows.Interop.WindowInteropHelper(edgeBadgeWindow).Handle;
                var exStyle = GetWindowLong(hwnd, -20);
                _ = SetWindowLong(hwnd, -20, exStyle | (int)(WsExToolWindow | WsExNoActivate | WsExTransparent));
            };
            UpdateEdgeBadgeLabel();
            edgeBadgeWindow.Left = -32000;
            edgeBadgeWindow.Top = -32000;
            edgeBadgeWindow.Show();
            edgeBadgeWindow.Hide();
        }

        if (edgeDropWindow is null)
        {
            edgeDropText = new TextBlock
            {
                Text = "Drop\n→ Phone",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            edgeDropBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(225, 13, 122, 117)),
                BorderBrush = Brushes.White,
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(8, 12, 8, 12),
                Child = edgeDropText
            };
            edgeDropWindow = new Window
            {
                Width = 76,
                Height = 220,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                Topmost = true,
                ShowActivated = false,
                AllowDrop = true,
                Content = edgeDropBorder
            };
            edgeDropWindow.DragEnter += (_, args) =>
            {
                if (!args.Data.GetDataPresent("AShare.InternalFileDrop") &&
                    args.Data.GetDataPresent(DataFormats.FileDrop) &&
                    args.Data.GetData(DataFormats.FileDrop) is string[] files &&
                    files.Any(File.Exists))
                {
                    edgeDropActive = true;
                    args.Effects = DragDropEffects.Copy;
                    edgeDropWindow.Width = 112;
                    if (edgeDropText is not null)
                    {
                        edgeDropText.Text = "Drop to send\n→ Phone";
                    }
                    if (edgeDropBorder is not null)
                    {
                        edgeDropBorder.Background = new SolidColorBrush(Color.FromArgb(245, 13, 122, 117));
                    }
                    var edge = (PhoneScreenEdge)Volatile.Read(ref activeEdgeValue);
                    if (edge == PhoneScreenEdge.Right)
                    {
                        edgeDropWindow.Left = SystemParameters.WorkArea.Right - edgeDropWindow.Width;
                    }
                }
                else
                {
                    args.Effects = DragDropEffects.None;
                    HideEdgeDropWindow();
                }
                args.Handled = true;
            };
            edgeDropWindow.DragLeave += (_, _) => HideEdgeDropWindow();
            edgeDropWindow.Drop += (_, args) =>
            {
                var dropped = !args.Data.GetDataPresent("AShare.InternalFileDrop")
                    ? (args.Data.GetData(DataFormats.FileDrop) as string[])?.Where(File.Exists).ToArray() ?? []
                    : [];
                HideEdgeDropWindow();
                args.Handled = true;
                if (dropped.Length > 0)
                {
                    FilesDroppedOnEdge?.Invoke(dropped);
                }
            };
            edgeDropWindow.Left = -32000;
            edgeDropWindow.Top = -32000;
            edgeDropWindow.Show();
            edgeDropWindow.Hide();
        }
    }

    private void ShowEdgeDropZoneTemporarily(PhoneScreenEdge edge, int physicalCursorY)
    {
        if (edgeDropWindow is null || isControllingPhone)
        {
            return;
        }

        edgeDropActive = false;
        edgeDropWindow.Width = 56;
        if (edgeDropText is not null)
        {
            edgeDropText.Text = "Send\n→";
        }

        var scaleY = 1.0;
        var source = PresentationSource.FromVisual(edgeDropWindow);
        if (source?.CompositionTarget is not null)
        {
            scaleY = source.CompositionTarget.TransformFromDevice.M22;
        }
        var dipY = physicalCursorY * scaleY;
        var area = SystemParameters.WorkArea;
        edgeDropWindow.Left = edge == PhoneScreenEdge.Right ? area.Right - edgeDropWindow.Width : area.Left;
        edgeDropWindow.Top = Math.Clamp(dipY - (edgeDropWindow.Height / 2.0), area.Top + 8, Math.Max(area.Top + 8, area.Bottom - edgeDropWindow.Height - 8));
        edgeDropWindow.Show();

        var capturedTrigger = Volatile.Read(ref lastEdgeDropTriggerMs);
        _ = Task.Delay(350).ContinueWith(_ => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (!edgeDropActive && Volatile.Read(ref lastEdgeDropTriggerMs) == capturedTrigger &&
                (GetAsyncKeyState(VkLButton) & 0x8000) == 0)
            {
                HideEdgeDropWindow();
            }
        }));
    }

    private void HideEdgeDropWindow()
    {
        edgeDropActive = false;
        if (edgeDropWindow is not null && edgeDropWindow.IsVisible)
        {
            edgeDropWindow.Hide();
        }
    }

    private void UpdateEdgeBadgeLabel()
    {
        if (edgeBadgeText is null)
        {
            return;
        }
        var edge = (PhoneScreenEdge)Volatile.Read(ref activeEdgeValue);
        edgeBadgeText.Text = edge == PhoneScreenEdge.Right
            ? "Phone active (Esc=Back • Win=Home) — push left to return"
            : "Phone active (Esc=Back • Win=Home) — push right to return";
    }

    private void EnqueueImmediateMouseReport(byte buttons, sbyte dx, sbyte dy, sbyte vWheel, sbyte hWheel)
    {
        Span<byte> report = stackalloc byte[5];
        report[0] = buttons;
        report[1] = unchecked((byte)dx);
        report[2] = unchecked((byte)dy);
        report[3] = unchecked((byte)vWheel);
        report[4] = unchecked((byte)hWheel);
        immediatePackets.Enqueue(BuildUhidInputMessage(MouseUhidId, report));
        writerWakeEvent.Set();
    }

    private void EnqueueKeyboardReport()
    {
        Span<byte> report = stackalloc byte[8];
        report[0] = keyModifiers;
        for (var i = 0; i < pressedKeys.Count && i < 6; i++)
        {
            report[2 + i] = pressedKeys[i];
        }
        immediatePackets.Enqueue(BuildUhidInputMessage(KeyboardUhidId, report));
        writerWakeEvent.Set();
    }

    private static void WriteMousePacket(MemoryStream destination, byte buttons, sbyte dx, sbyte dy, sbyte vWheel, sbyte hWheel)
    {
        Span<byte> report = stackalloc byte[5];
        report[0] = buttons;
        report[1] = unchecked((byte)dx);
        report[2] = unchecked((byte)dy);
        report[3] = unchecked((byte)vWheel);
        report[4] = unchecked((byte)hWheel);
        var packet = BuildUhidInputMessage(MouseUhidId, report);
        destination.Write(packet, 0, packet.Length);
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

    private void RegisterCrashSafetyGuards()
    {
        if (crashGuardsRegistered)
        {
            return;
        }
        crashGuardsRegistered = true;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledSafetyCleanup;
        AppDomain.CurrentDomain.ProcessExit += OnUnhandledSafetyCleanup;
        if (Application.Current is not null)
        {
            Application.Current.DispatcherUnhandledException += OnDispatcherUnhandledExceptionCleanup;
        }
    }

    private void UnregisterCrashSafetyGuards()
    {
        if (!crashGuardsRegistered)
        {
            return;
        }
        crashGuardsRegistered = false;
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledSafetyCleanup;
        AppDomain.CurrentDomain.ProcessExit -= OnUnhandledSafetyCleanup;
        if (Application.Current is not null)
        {
            Application.Current.DispatcherUnhandledException -= OnDispatcherUnhandledExceptionCleanup;
        }
    }

    private static void OnUnhandledSafetyCleanup(object? sender, EventArgs e) => _ = ClipCursor(IntPtr.Zero);

    private static void OnDispatcherUnhandledExceptionCleanup(object sender, DispatcherUnhandledExceptionEventArgs e) => _ = ClipCursor(IntPtr.Zero);

    private async Task CleanupInternalAsync(bool fromReaderTask = false)
    {
        StopDedicatedInputThread();
        UnregisterCrashSafetyGuards();
        _ = ClipCursor(IntPtr.Zero);

        _ = Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            edgeBadgeWindow?.Close();
            edgeBadgeWindow = null;
            edgeBadgeText = null;
            edgeDropWindow?.Close();
            edgeDropWindow = null;
            edgeDropBorder = null;
            edgeDropText = null;
            edgeDropActive = false;
        });

        try { sessionCts?.Cancel(); } catch (ObjectDisposedException) { }
        writerWakeEvent.Set();

        try { controlStream?.Dispose(); } catch (IOException) { }
        try { controlClient?.Dispose(); } catch (IOException) { }
        controlStream = null;
        controlClient = null;

        if (writerThread is not null)
        {
            if (Thread.CurrentThread != writerThread)
            {
                _ = writerThread.Join(1500);
            }
            writerThread = null;
        }

        if (!fromReaderTask && readerTask is not null)
        {
            try { await readerTask; } catch (Exception) { }
            readerTask = null;
        }
        else if (fromReaderTask)
        {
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
    }

    private static bool TryMapModifierBit(int vk, bool isExtended, out byte bit)
    {
        switch (vk)
        {
            case 0xA2: bit = 0x01; return true;
            case 0xA0: bit = 0x02; return true;
            case 0xA4: bit = 0x04; return true;
            case 0x5B: bit = 0x08; return true;
            case 0xA3: bit = 0x10; return true;
            case 0xA1: bit = 0x20; return true;
            case 0xA5: bit = 0x40; return true;
            case 0x5C: bit = 0x80; return true;
            case 0x11: bit = (byte)(isExtended ? 0x10 : 0x01); return true;
            case 0x10: bit = 0x02; return true;
            case 0x12: bit = (byte)(isExtended ? 0x40 : 0x04); return true;
            default: bit = 0; return false;
        }
    }

    private static bool TryMapHidUsage(int vk, bool isExtended, out byte usage)
    {
        if (vk is >= 0x41 and <= 0x5A)
        {
            usage = (byte)(0x04 + (vk - 0x41));
            return true;
        }
        if (vk is >= 0x31 and <= 0x39)
        {
            usage = (byte)(0x1E + (vk - 0x31));
            return true;
        }
        if (vk is >= 0x70 and <= 0x7B)
        {
            usage = (byte)(0x3A + (vk - 0x70));
            return true;
        }
        if (vk is >= 0x61 and <= 0x69)
        {
            usage = (byte)(0x59 + (vk - 0x61));
            return true;
        }

        usage = vk switch
        {
            0x30 => 0x27,
            0x0D => (byte)(isExtended ? 0x58 : 0x28),
            0x1B => 0x29,
            0x08 => 0x2A,
            0x09 => 0x2B,
            0x20 => 0x2C,
            0xBD => 0x2D,
            0xBB => 0x2E,
            0xDB => 0x2F,
            0xDD => 0x30,
            0xDC => 0x31,
            0xBA => 0x33,
            0xDE => 0x34,
            0xC0 => 0x35,
            0xBC => 0x36,
            0xBE => 0x37,
            0xBF => 0x38,
            0x14 => 0x39,
            0x2C => 0x46,
            0x91 => 0x47,
            0x13 => 0x48,
            0x2D => 0x49,
            0x24 => 0x4A,
            0x21 => 0x4B,
            0x2E => 0x4C,
            0x23 => 0x4D,
            0x22 => 0x4E,
            0x27 => 0x4F,
            0x25 => 0x50,
            0x28 => 0x51,
            0x26 => 0x52,
            0x90 => 0x53,
            0x6F => 0x54,
            0x6A => 0x55,
            0x6D => 0x56,
            0x6B => 0x57,
            0x60 => 0x62,
            0x6E => 0x63,
            0x5D => 0x65,
            _ => 0
        };
        return usage != 0;
    }

    private delegate IntPtr LowLevelHookProc(int nCode, IntPtr wParam, IntPtr lParam);
    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct { public int x; public int y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectStruct { public int left; public int top; public int right; public int bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public uint cbSize; public RectStruct rcMonitor; public RectStruct rcWork; public uint dwFlags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsLlHookStruct { public PointStruct pt; public uint mouseData; public uint flags; public uint time; public UIntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct { public uint vkCode; public uint scanCode; public uint flags; public uint time; public UIntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsgStruct { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public PointStruct pt; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice { public ushort usUsagePage; public ushort usUsage; public uint dwFlags; public IntPtr hwndTarget; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader { public uint dwType; public uint dwSize; public IntPtr hDevice; public IntPtr wParam; }

    [StructLayout(LayoutKind.Explicit)]
    private struct RawMouse
    {
        [FieldOffset(0)] public ushort usFlags;
        [FieldOffset(4)] public ushort usButtonFlags;
        [FieldOffset(6)] public ushort usButtonData;
        [FieldOffset(8)] public uint ulRawButtons;
        [FieldOffset(12)] public int lLastX;
        [FieldOffset(16)] public int lLastY;
        [FieldOffset(20)] public uint ulExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputMousePacket { public RawInputHeader header; public RawMouse mouse; }

    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? lpModuleName);
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint uPeriod);
    private static uint TimeBeginPeriod(uint period) => timeBeginPeriod(period);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint uPeriod);
    private static uint TimeEndPeriod(uint period) => timeEndPeriod(period);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelHookProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(PointStruct pt, uint dwFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MonitorInfo lpmi);
    [DllImport("user32.dll")] private static extern bool ClipCursor(ref RectStruct lpRect);
    [DllImport("user32.dll")] private static extern bool ClipCursor(IntPtr lpRect);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr CreateCursor(IntPtr hInst, int xHotSpot, int yHotSpot, int nWidth, int nHeight, byte[] pvAndPlane, byte[] pvXorPlane);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool DestroyCursor(IntPtr hCursor);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr RegisterClassExW(ref WndClassEx lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetMessageW(out MsgStruct lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MsgStruct lpMsg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DispatchMessageW(ref MsgStruct lpMsg);
    [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RawInputDevice[] pRawInputDevices, uint uiNumDevices, uint cbSize);
    [DllImport("user32.dll", EntryPoint = "GetRawInputData", SetLastError = true)]
    private static extern uint GetRawInputDataPtr(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSRegisterSessionNotification(IntPtr hWnd, uint dwFlags);
    [DllImport("wtsapi32.dll")] private static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);
}
