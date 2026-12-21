using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace AShare.Windows;

/// <summary>
/// Captures the virtual display and streams H.264 Annex-B frames via Media Foundation.
/// </summary>
internal sealed class H264ScreenStreamer : IDisposable
{
    private const uint SrcCopy = 0x00CC0020;
    private const uint CaptureBlt = 0x40000000;
    private const uint DibRgbColors = 0;

    private static readonly IntPtr DpiAwarenessContextPerMonitorAwareV2 = new(-4);

    private DisplayBounds display;
    private readonly Func<byte, byte[], CancellationToken, Task> sendFrameAsync;
    private readonly Action<DisplayBounds>? onModeChanged;
    private readonly CancellationTokenSource stopSource = new();
    private Task? streamTask;

    public H264ScreenStreamer(
        DisplayBounds display,
        Func<byte, byte[], CancellationToken, Task> sendFrameAsync,
        Action<DisplayBounds>? onModeChanged = null)
    {
        this.display = display;
        this.sendFrameAsync = sendFrameAsync;
        this.onModeChanged = onModeChanged;
    }

    public void Start(Action<string> reportError)
    {
        streamTask = Task.Run(() => RunLoopAsync(reportError), stopSource.Token);
    }

    public async Task StopAsync()
    {
        stopSource.Cancel();
        if (streamTask is not null)
        {
            try
            {
                await streamTask;
            }
            catch (OperationCanceledException)
            {
                // Expected on shutdown.
            }
        }
    }

    public void Dispose()
    {
        stopSource.Cancel();
        stopSource.Dispose();
    }

    private async Task RunLoopAsync(Action<string> reportError)
    {
        SetThreadDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
        var token = stopSource.Token;

        try
        {
            while (!token.IsCancellationRequested)
            {
                var restartForModeChange = await StreamCurrentModeAsync(token);
                if (!restartForModeChange)
                {
                    break;
                }

                var updated = VirtualDisplayLocator.FindVirtualDisplay();
                if (updated is null)
                {
                    break;
                }

                display = updated.Value;
                onModeChanged?.Invoke(display);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Normal stop.
        }
        catch (Exception exception) when (exception is IOException or COMException or InvalidOperationException)
        {
            reportError(exception.Message);
        }
    }

    private async Task<bool> StreamCurrentModeAsync(CancellationToken token)
    {
        var width = display.Width;
        var height = display.Height;
        var fps = Math.Clamp(display.RefreshRate, 15, 120);
        var frameIntervalTicks = TimeSpan.TicksPerSecond / fps;

        var configPayload = new byte[12];
        BinaryPrimitives.WriteInt32BigEndian(configPayload.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(configPayload.AsSpan(4, 4), height);
        BinaryPrimitives.WriteInt32BigEndian(configPayload.AsSpan(8, 4), fps);
        await sendFrameAsync(UsbPhoneConnection.FrameTypeVideoConfig, configPayload, token);

        using var encoder = new MediaFoundationH264Encoder(width, height, fps);
        var nv12Bytes = new byte[width * height * 3 / 2];

        var desktopDc = GetDC(IntPtr.Zero);
        if (desktopDc == IntPtr.Zero)
        {
            throw new IOException("Windows could not open the desktop display context.");
        }

        var memoryDc = CreateCompatibleDC(desktopDc);
        var bitmapInfo = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height, // Top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            }
        };

        var dib = CreateDIBSection(memoryDc, ref bitmapInfo, DibRgbColors, out var pixelBuffer, IntPtr.Zero, 0);
        if (dib == IntPtr.Zero || pixelBuffer == IntPtr.Zero)
        {
            DeleteDC(memoryDc);
            ReleaseDC(IntPtr.Zero, desktopDc);
            throw new IOException("Windows could not allocate the screen capture buffer.");
        }

        var oldObject = SelectObject(memoryDc, dib);
        var clock = Stopwatch.StartNew();
        long frameIndex = 0;

        try
        {
            while (!token.IsCancellationRequested)
            {
                var frameStartTicks = clock.ElapsedTicks;

                if (frameIndex > 0 && frameIndex % fps == 0)
                {
                    var latest = VirtualDisplayLocator.FindVirtualDisplay();
                    if (latest is null)
                    {
                        return false;
                    }

                    if (latest.Value.Width != display.Width ||
                        latest.Value.Height != display.Height ||
                        latest.Value.RefreshRate != display.RefreshRate ||
                        latest.Value.X != display.X ||
                        latest.Value.Y != display.Y)
                    {
                        return true;
                    }
                }

                SetThreadDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
                if (!BitBlt(
                        memoryDc,
                        0,
                        0,
                        width,
                        height,
                        desktopDc,
                        display.X,
                        display.Y,
                        SrcCopy | CaptureBlt))
                {
                    throw new IOException("Windows screen capture failed.");
                }

                DrawCursorIfVisible(memoryDc, display);
                ConvertBgraToNv12(pixelBuffer, nv12Bytes, width, height);

                var timestamp100Ns = frameIndex * 10_000_000L / fps;
                var duration100Ns = 10_000_000L / fps;
                var encoded = encoder.EncodeFrame(nv12Bytes, timestamp100Ns, duration100Ns);
                if (encoded is { Length: > 0 })
                {
                    await sendFrameAsync(UsbPhoneConnection.FrameTypeVideoFrame, encoded, token);
                }

                frameIndex++;
                var elapsedTicks = clock.ElapsedTicks - frameStartTicks;
                var remainingTicks = frameIntervalTicks - elapsedTicks;
                if (remainingTicks > TimeSpan.TicksPerMillisecond)
                {
                    await Task.Delay(TimeSpan.FromTicks(remainingTicks), token);
                }
            }
        }
        finally
        {
            SelectObject(memoryDc, oldObject);
            DeleteObject(dib);
            DeleteDC(memoryDc);
            ReleaseDC(IntPtr.Zero, desktopDc);
        }

        return false;
    }

    private static unsafe void ConvertBgraToNv12(IntPtr bgraPtr, byte[] nv12, int width, int height)
    {
        var ySize = width * height;
        var stride = width * 4;
        var srcBase = (byte*)bgraPtr;

        fixed (byte* dstBase = nv12)
        {
            var dst = dstBase;
            Parallel.For(0, height, y =>
            {
                var rowPtr = srcBase + y * stride;
                var yRowPtr = dst + y * width;
                var uvRowPtr = dst + ySize + (y >> 1) * width;
                var writeUv = (y & 1) == 0;

                for (var x = 0; x < width; x++)
                {
                    var p = rowPtr + x * 4;
                    var b = p[0];
                    var g = p[1];
                    var r = p[2];

                    var yVal = ((66 * r + 129 * g + 25 * b + 128) >> 8) + 16;
                    yRowPtr[x] = (byte)(yVal < 0 ? 0 : yVal > 255 ? 255 : yVal);

                    if (writeUv && (x & 1) == 0)
                    {
                        var uVal = ((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128;
                        var vVal = ((112 * r - 94 * g - 18 * b + 128) >> 8) + 128;
                        uvRowPtr[x] = (byte)(uVal < 0 ? 0 : uVal > 255 ? 255 : uVal);
                        uvRowPtr[x + 1] = (byte)(vVal < 0 ? 0 : vVal > 255 ? 255 : vVal);
                    }
                }
            });
        }
    }

    private static void DrawCursorIfVisible(IntPtr targetDc, DisplayBounds display)
    {
        var cursorInfo = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref cursorInfo) || (cursorInfo.flags & 0x00000001) == 0 || cursorInfo.hCursor == IntPtr.Zero)
        {
            return;
        }

        var localX = cursorInfo.ptScreenPos.x - display.X;
        var localY = cursorInfo.ptScreenPos.y - display.Y;
        if (localX < -64 || localY < -64 || localX > display.Width + 64 || localY > display.Height + 64)
        {
            return;
        }

        if (GetIconInfo(cursorInfo.hCursor, out var iconInfo))
        {
            try
            {
                DrawIconEx(
                    targetDc,
                    localX - iconInfo.xHotspot,
                    localY - iconInfo.yHotspot,
                    cursorInfo.hCursor,
                    0,
                    0,
                    0,
                    IntPtr.Zero,
                    0x0003);
            }
            finally
            {
                if (iconInfo.hbmMask != IntPtr.Zero) DeleteObject(iconInfo.hbmMask);
                if (iconInfo.hbmColor != IntPtr.Zero) DeleteObject(iconInfo.hbmColor);
            }
        }
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO pci);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(
        IntPtr hdc,
        int xLeft,
        int yTop,
        IntPtr hIcon,
        int cxWidth,
        int cyWidth,
        uint istepIfAniCur,
        IntPtr hbrFlickerFreeDraw,
        uint diFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        [In] ref BITMAPINFO pbmi,
        uint usage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint offset);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(
        IntPtr hdc,
        int x,
        int y,
        int cx,
        int cy,
        IntPtr hdcSrc,
        int x1,
        int y1,
        uint rop);

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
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

    private sealed class MediaFoundationH264Encoder : IDisposable
    {
        private const uint MfVersion = 0x00020070;
        private const uint MfStartupNoSocket = 0x00000001;
        private const uint MftOutputStreamProvidesSamples = 0x00000100;
        private const uint MftMessageNotifyBeginStreaming = 0x10000000;
        private const uint MftMessageNotifyStartOfStream = 0x10000003;
        private const uint MftMessageNotifyEndOfStream = 0x10000004;
        private const int MfENeedMoreInput = unchecked((int)0xC00D6D72);
        private const int MfETransformStreamChange = unchecked((int)0xC00D6D61);

        private static readonly Guid ClsidCmsH264EncoderMft = new("6ca50344-051a-4ded-9779-a43305165e35");
        private static readonly Guid MftCategoryVideoEncoder = new("f79eac7d-e545-4387-bdee-d647d7bde42a");
        private static readonly Guid MfMediaTypeVideo = new("73646976-0000-0010-8000-00aa00389b71");
        private static readonly Guid MfVideoFormatH264 = new("34363248-0000-0010-8000-00aa00389b71");
        private static readonly Guid MfVideoFormatNv12 = new("3231564e-0000-0010-8000-00aa00389b71");

        private static readonly Guid MfMtMajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static readonly Guid MfMtSubtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static readonly Guid MfMtAvgBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
        private static readonly Guid MfMtInterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        private static readonly Guid MfMtFrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
        private static readonly Guid MfMtFrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        private static readonly Guid MfMtMpeg2Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036");

        private static readonly Guid CodecApiAvLowLatencyMode = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
        private static readonly Guid CodecApiAvEncMpvGopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");

        private readonly IMFTransform transform;
        private readonly bool providerAllocatesOutput;
        private readonly int outputBufferCapacity;
        private bool mfStarted;

        public MediaFoundationH264Encoder(int width, int height, int fps)
        {
            ThrowIfFailed(MFStartup(MfVersion, MfStartupNoSocket), "MFStartup");
            mfStarted = true;

            transform = TryCreateHardwareEncoder(width, height, fps) ?? CreateSoftwareEncoder(width, height, fps);

            ThrowIfFailed(transform.GetOutputStreamInfo(0, out var streamInfo), "GetOutputStreamInfo");
            providerAllocatesOutput = (streamInfo.dwFlags & MftOutputStreamProvidesSamples) != 0;
            outputBufferCapacity = Math.Max((int)streamInfo.cbSize, width * height * 2);

            ThrowIfFailed(transform.ProcessMessage(MftMessageNotifyBeginStreaming, IntPtr.Zero), "BeginStreaming");
            ThrowIfFailed(transform.ProcessMessage(MftMessageNotifyStartOfStream, IntPtr.Zero), "StartOfStream");
        }

        private static IMFTransform? TryCreateHardwareEncoder(int width, int height, int fps)
        {
            var outputTypeInfo = new MFT_REGISTER_TYPE_INFO
            {
                guidMajorType = MfMediaTypeVideo,
                guidSubtype = MfVideoFormatH264
            };
            const uint MftEnumFlagHardware = 0x00000004;
            const uint MftEnumFlagSortAndFilter = 0x00000040;

            var hr = MFTEnumEx(
                MftCategoryVideoEncoder,
                MftEnumFlagHardware | MftEnumFlagSortAndFilter,
                IntPtr.Zero,
                ref outputTypeInfo,
                out var activatePtr,
                out var count);

            if (hr < 0 || activatePtr == IntPtr.Zero || count == 0)
            {
                return null;
            }

            try
            {
                var ptrSize = IntPtr.Size;
                for (var i = 0; i < count; i++)
                {
                    var itemPtr = Marshal.ReadIntPtr(activatePtr, i * ptrSize);
                    if (itemPtr == IntPtr.Zero) continue;
                    var activate = (IMFActivate)Marshal.GetObjectForIUnknown(itemPtr);
                    try
                    {
                        if (activate.ActivateObject(typeof(IMFTransform).GUID, out var obj) >= 0 &&
                            obj is IMFTransform hwTransform)
                        {
                            try
                            {
                                ConfigureEncoder(hwTransform, width, height, fps);
                                return hwTransform;
                            }
                            catch (COMException)
                            {
                                Marshal.ReleaseComObject(hwTransform);
                            }
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(activate);
                    }
                }
            }
            finally
            {
                var ptrSize = IntPtr.Size;
                for (var i = 0; i < count; i++)
                {
                    var itemPtr = Marshal.ReadIntPtr(activatePtr, i * ptrSize);
                    if (itemPtr != IntPtr.Zero) Marshal.Release(itemPtr);
                }
                Marshal.FreeCoTaskMem(activatePtr);
            }

            return null;
        }

        private static IMFTransform CreateSoftwareEncoder(int width, int height, int fps)
        {
            var type = Type.GetTypeFromCLSID(ClsidCmsH264EncoderMft)
                ?? throw new IOException("Windows H.264 encoder is unavailable.");
            var swTransform = (IMFTransform)(Activator.CreateInstance(type)
                ?? throw new IOException("Windows could not create the H.264 encoder."));
            ConfigureEncoder(swTransform, width, height, fps);
            return swTransform;
        }

        private static void ConfigureEncoder(IMFTransform target, int width, int height, int fps)
        {
            if (target is ICodecAPI codecApi)
            {
                object lowLatency = true;
                codecApi.SetValue(CodecApiAvLowLatencyMode, ref lowLatency);
                object gopSize = (uint)fps;
                codecApi.SetValue(CodecApiAvEncMpvGopSize, ref gopSize);
            }

            ConfigureOutputType(target, width, height, fps);
            ConfigureInputType(target, width, height, fps);
        }

        public byte[]? EncodeFrame(byte[] nv12, long timestamp100Ns, long duration100Ns)
        {
            ThrowIfFailed(MFCreateSample(out var inputSample), "MFCreateSample");
            try
            {
                ThrowIfFailed(MFCreateMemoryBuffer((uint)nv12.Length, out var inputBuffer), "MFCreateMemoryBuffer");
                try
                {
                    ThrowIfFailed(inputBuffer.Lock(out var ptr, out _, out _), "LockInput");
                    try
                    {
                        Marshal.Copy(nv12, 0, ptr, nv12.Length);
                    }
                    finally
                    {
                        inputBuffer.Unlock();
                    }

                    ThrowIfFailed(inputBuffer.SetCurrentLength((uint)nv12.Length), "SetCurrentLength");
                    ThrowIfFailed(inputSample.AddBuffer(inputBuffer), "AddBuffer");
                    ThrowIfFailed(inputSample.SetSampleTime(timestamp100Ns), "SetSampleTime");
                    ThrowIfFailed(inputSample.SetSampleDuration(duration100Ns), "SetSampleDuration");
                    ThrowIfFailed(transform.ProcessInput(0, inputSample, 0), "ProcessInput");
                }
                finally
                {
                    Marshal.ReleaseComObject(inputBuffer);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(inputSample);
            }

            using var outputStream = new MemoryStream();
            while (true)
            {
                IMFSample? outSample = null;
                IMFMediaBuffer? outBuffer = null;
                if (!providerAllocatesOutput)
                {
                    ThrowIfFailed(MFCreateSample(out outSample), "MFCreateOutputSample");
                    ThrowIfFailed(MFCreateMemoryBuffer((uint)outputBufferCapacity, out outBuffer), "MFCreateOutputBuffer");
                    ThrowIfFailed(outSample.AddBuffer(outBuffer), "AddOutputBuffer");
                }

                var outputData = new MFT_OUTPUT_DATA_BUFFER
                {
                    dwStreamID = 0,
                    pSample = outSample,
                    dwStatus = 0,
                    pEvents = null
                };

                var hr = transform.ProcessOutput(0, 1, ref outputData, out _);
                if (hr == MfETransformStreamChange)
                {
                    if (outBuffer is not null) Marshal.ReleaseComObject(outBuffer);
                    if (outSample is not null) Marshal.ReleaseComObject(outSample);
                    if (outputData.pEvents is not null) Marshal.ReleaseComObject(outputData.pEvents);
                    continue;
                }

                if (hr == MfENeedMoreInput)
                {
                    if (outBuffer is not null) Marshal.ReleaseComObject(outBuffer);
                    if (outSample is not null) Marshal.ReleaseComObject(outSample);
                    if (outputData.pEvents is not null) Marshal.ReleaseComObject(outputData.pEvents);
                    break;
                }

                ThrowIfFailed(hr, "ProcessOutput");

                try
                {
                    if (outputData.pSample is not null)
                    {
                        ThrowIfFailed(outputData.pSample.ConvertToContiguousBuffer(out var contiguous), "ConvertToContiguousBuffer");
                        try
                        {
                            ThrowIfFailed(contiguous.Lock(out var dataPtr, out _, out var length), "LockOutput");
                            try
                            {
                                if (length > 0)
                                {
                                    var chunk = new byte[length];
                                    Marshal.Copy(dataPtr, chunk, 0, (int)length);
                                    outputStream.Write(chunk, 0, chunk.Length);
                                }
                            }
                            finally
                            {
                                contiguous.Unlock();
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(contiguous);
                        }
                    }
                }
                finally
                {
                    if (outBuffer is not null) Marshal.ReleaseComObject(outBuffer);
                    if (outSample is not null) Marshal.ReleaseComObject(outSample);
                    else if (outputData.pSample is not null) Marshal.ReleaseComObject(outputData.pSample);
                    if (outputData.pEvents is not null) Marshal.ReleaseComObject(outputData.pEvents);
                }
            }

            return outputStream.Length > 0 ? outputStream.ToArray() : null;
        }

        private static void ConfigureOutputType(IMFTransform target, int width, int height, int fps)
        {
            ThrowIfFailed(MFCreateMediaType(out var outputType), "MFCreateMediaType");
            try
            {
                ThrowIfFailed(outputType.SetGUID(MfMtMajorType, MfMediaTypeVideo), "SetGUID(Major)");
                ThrowIfFailed(outputType.SetGUID(MfMtSubtype, MfVideoFormatH264), "SetGUID(H264)");
                ThrowIfFailed(outputType.SetUINT32(MfMtAvgBitrate, 12_000_000), "SetUINT32(Bitrate)");
                ThrowIfFailed(outputType.SetUINT32(MfMtInterlaceMode, 2), "SetUINT32(Progressive)");
                ThrowIfFailed(outputType.SetUINT64(MfMtFrameSize, PackUInt64(width, height)), "SetUINT64(FrameSize)");
                ThrowIfFailed(outputType.SetUINT64(MfMtFrameRate, PackUInt64(fps, 1)), "SetUINT64(FrameRate)");
                ThrowIfFailed(outputType.SetUINT32(MfMtMpeg2Profile, 66), "SetUINT32(BaselineProfile)");
                ThrowIfFailed(target.SetOutputType(0, outputType, 0), "SetOutputType");
            }
            finally
            {
                Marshal.ReleaseComObject(outputType);
            }
        }

        private static void ConfigureInputType(IMFTransform target, int width, int height, int fps)
        {
            ThrowIfFailed(MFCreateMediaType(out var inputType), "MFCreateMediaType");
            try
            {
                ThrowIfFailed(inputType.SetGUID(MfMtMajorType, MfMediaTypeVideo), "SetGUID(Major)");
                ThrowIfFailed(inputType.SetGUID(MfMtSubtype, MfVideoFormatNv12), "SetGUID(NV12)");
                ThrowIfFailed(inputType.SetUINT32(MfMtInterlaceMode, 2), "SetUINT32(Progressive)");
                ThrowIfFailed(inputType.SetUINT64(MfMtFrameSize, PackUInt64(width, height)), "SetUINT64(FrameSize)");
                ThrowIfFailed(inputType.SetUINT64(MfMtFrameRate, PackUInt64(fps, 1)), "SetUINT64(FrameRate)");
                ThrowIfFailed(target.SetInputType(0, inputType, 0), "SetInputType");
            }
            finally
            {
                Marshal.ReleaseComObject(inputType);
            }
        }

        private static ulong PackUInt64(int high, int low) => ((ulong)(uint)high << 32) | (uint)low;

        private static void ThrowIfFailed(int hr, string operation)
        {
            if (hr < 0)
            {
                throw new COMException($"{operation} failed with HRESULT 0x{hr:X8}", hr);
            }
        }

        public void Dispose()
        {
            try
            {
                transform.ProcessMessage(MftMessageNotifyEndOfStream, IntPtr.Zero);
            }
            catch (COMException)
            {
                // Ignore shutdown errors.
            }

            Marshal.ReleaseComObject(transform);
            if (mfStarted)
            {
                MFShutdown();
                mfStarted = false;
            }
        }

        [DllImport("mfplat.dll")]
        private static extern int MFStartup(uint version, uint dwFlags);

        [DllImport("mfplat.dll")]
        private static extern int MFShutdown();

        [DllImport("mfplat.dll")]
        private static extern int MFCreateMediaType(out IMFMediaType ppMFType);

        [DllImport("mfplat.dll")]
        private static extern int MFCreateSample(out IMFSample ppIMFSample);

        [DllImport("mfplat.dll")]
        private static extern int MFCreateMemoryBuffer(uint cbMaxLength, out IMFMediaBuffer ppBuffer);

        [DllImport("mfplat.dll")]
        private static extern int MFTEnumEx(
            Guid guidCategory,
            uint flags,
            IntPtr pInputType,
            ref MFT_REGISTER_TYPE_INFO pOutputType,
            out IntPtr pppMFTActivate,
            out uint pnumMFTActivate);

        [StructLayout(LayoutKind.Sequential)]
        private struct MFT_REGISTER_TYPE_INFO
        {
            public Guid guidMajorType;
            public Guid guidSubtype;
        }

        [ComImport, Guid("7fee9e9a-4a89-47a6-899c-b6a53a70fb67"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFActivate
        {
            void GetItem([In] ref Guid guidKey, IntPtr pValue);
            void GetItemType([In] ref Guid guidKey, out uint pType);
            void CompareItem([In] ref Guid guidKey, IntPtr Value, out bool pbResult);
            void Compare(IntPtr pTheirs, uint MatchType, out bool pbResult);
            void GetUINT32([In] ref Guid guidKey, out uint punValue);
            void GetUINT64([In] ref Guid guidKey, out ulong punValue);
            void GetDouble([In] ref Guid guidKey, out double pfValue);
            void GetGUID([In] ref Guid guidKey, out Guid pguidValue);
            void GetStringLength([In] ref Guid guidKey, out uint pcchLength);
            void GetString([In] ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
            void GetAllocatedString([In] ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
            void GetBlobSize([In] ref Guid guidKey, out uint pcbBlobSize);
            void GetBlob([In] ref Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
            void GetAllocatedBlob([In] ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
            void GetUnknown([In] ref Guid guidKey, [In] ref Guid riid, out IntPtr ppv);
            void SetItem([In] ref Guid guidKey, IntPtr Value);
            void DeleteItem([In] ref Guid guidKey);
            void DeleteAllItems();
            void SetUINT32([In] ref Guid guidKey, uint unValue);
            void SetUINT64([In] ref Guid guidKey, ulong unValue);
            void SetDouble([In] ref Guid guidKey, double fValue);
            void SetGUID([In] ref Guid guidKey, [In] ref Guid guidValue);
            void SetString([In] ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            void SetBlob([In] ref Guid guidKey, IntPtr pBuf, uint cbBufSize);
            void SetUnknown([In] ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
            void LockStore();
            void UnlockStore();
            void GetCount(out uint pcItems);
            void GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
            void CopyAllItems(IntPtr pDest);
            [PreserveSig]
            int ActivateObject([In] ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
            [PreserveSig]
            int ShutdownObject();
            [PreserveSig]
            int DetachObject();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MFT_OUTPUT_STREAM_INFO
        {
            public uint dwFlags;
            public uint cbSize;
            public uint cbAlignment;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MFT_OUTPUT_DATA_BUFFER
        {
            public uint dwStreamID;
            public IMFSample? pSample;
            public uint dwStatus;
            [MarshalAs(UnmanagedType.Interface)]
            public object? pEvents;
        }

        [ComImport, Guid("bf94c121-5b05-4e6f-8000-ba598961414d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFTransform
        {
            void GetStreamLimits(out uint pdwInputMinimum, out uint pdwInputMaximum, out uint pdwOutputMinimum, out uint pdwOutputMaximum);
            void GetStreamCount(out uint pcInputStreams, out uint pcOutputStreams);
            void GetStreamIDs(uint dwInputIDArraySize, IntPtr pdwInputIDs, uint dwOutputIDArraySize, IntPtr pdwOutputIDs);
            void GetInputStreamInfo(uint dwInputStreamID, out MFT_OUTPUT_STREAM_INFO pStreamInfo);
            [PreserveSig]
            int GetOutputStreamInfo(uint dwOutputStreamID, out MFT_OUTPUT_STREAM_INFO pStreamInfo);
            void GetAttributes(out IntPtr pAttributes);
            void GetInputStreamAttributes(uint dwInputStreamID, out IntPtr pAttributes);
            void GetOutputStreamAttributes(uint dwOutputStreamID, out IntPtr pAttributes);
            void DeleteInputStream(uint dwStreamID);
            void AddInputStreams(uint cStreams, IntPtr adwStreamIDs);
            void GetInputAvailableType(uint dwInputStreamID, uint dwTypeIndex, out IMFMediaType ppType);
            void GetOutputAvailableType(uint dwOutputStreamID, uint dwTypeIndex, out IMFMediaType ppType);
            [PreserveSig]
            int SetInputType(uint dwInputStreamID, IMFMediaType pType, uint dwFlags);
            [PreserveSig]
            int SetOutputType(uint dwOutputStreamID, IMFMediaType pType, uint dwFlags);
            void GetInputCurrentType(uint dwInputStreamID, out IMFMediaType ppType);
            void GetOutputCurrentType(uint dwOutputStreamID, out IMFMediaType ppType);
            void GetInputStatus(uint dwInputStreamID, out uint pdwFlags);
            void GetOutputStatus(out uint pdwFlags);
            void SetOutputBounds(long hnsLowerBound, long hnsUpperBound);
            void ProcessEvent(uint dwInputStreamID, IntPtr pEvent);
            [PreserveSig]
            int ProcessMessage(uint eMessage, IntPtr ulParam);
            [PreserveSig]
            int ProcessInput(uint dwInputStreamID, IMFSample pSample, uint dwFlags);
            [PreserveSig]
            int ProcessOutput(uint dwFlags, uint cOutputBufferCount, ref MFT_OUTPUT_DATA_BUFFER pOutputSamples, out uint pdwStatus);
        }

        [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFMediaType
        {
            void GetItem([In] ref Guid guidKey, IntPtr pValue);
            void GetItemType([In] ref Guid guidKey, out uint pType);
            void CompareItem([In] ref Guid guidKey, IntPtr Value, out bool pbResult);
            void Compare(IntPtr pTheirs, uint MatchType, out bool pbResult);
            void GetUINT32([In] ref Guid guidKey, out uint punValue);
            void GetUINT64([In] ref Guid guidKey, out ulong punValue);
            void GetDouble([In] ref Guid guidKey, out double pfValue);
            void GetGUID([In] ref Guid guidKey, out Guid pguidValue);
            void GetStringLength([In] ref Guid guidKey, out uint pcchLength);
            void GetString([In] ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
            void GetAllocatedString([In] ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
            void GetBlobSize([In] ref Guid guidKey, out uint pcbBlobSize);
            void GetBlob([In] ref Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
            void GetAllocatedBlob([In] ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
            void GetUnknown([In] ref Guid guidKey, [In] ref Guid riid, out IntPtr ppv);
            void SetItem([In] ref Guid guidKey, IntPtr Value);
            void DeleteItem([In] ref Guid guidKey);
            void DeleteAllItems();
            [PreserveSig]
            int SetUINT32([In] ref Guid guidKey, uint unValue);
            [PreserveSig]
            int SetUINT64([In] ref Guid guidKey, ulong unValue);
            void SetDouble([In] ref Guid guidKey, double fValue);
            [PreserveSig]
            int SetGUID([In] ref Guid guidKey, [In] ref Guid guidValue);
            void SetString([In] ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            void SetBlob([In] ref Guid guidKey, IntPtr pBuf, uint cbBufSize);
            void SetUnknown([In] ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
            void LockStore();
            void UnlockStore();
            void GetCount(out uint pcItems);
            void GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
            void CopyAllItems(IntPtr pDest);
        }

        [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFSample
        {
            void GetItem([In] ref Guid guidKey, IntPtr pValue);
            void GetItemType([In] ref Guid guidKey, out uint pType);
            void CompareItem([In] ref Guid guidKey, IntPtr Value, out bool pbResult);
            void Compare(IntPtr pTheirs, uint MatchType, out bool pbResult);
            void GetUINT32([In] ref Guid guidKey, out uint punValue);
            void GetUINT64([In] ref Guid guidKey, out ulong punValue);
            void GetDouble([In] ref Guid guidKey, out double pfValue);
            void GetGUID([In] ref Guid guidKey, out Guid pguidValue);
            void GetStringLength([In] ref Guid guidKey, out uint pcchLength);
            void GetString([In] ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
            void GetAllocatedString([In] ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
            void GetBlobSize([In] ref Guid guidKey, out uint pcbBlobSize);
            void GetBlob([In] ref Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
            void GetAllocatedBlob([In] ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
            void GetUnknown([In] ref Guid guidKey, [In] ref Guid riid, out IntPtr ppv);
            void SetItem([In] ref Guid guidKey, IntPtr Value);
            void DeleteItem([In] ref Guid guidKey);
            void DeleteAllItems();
            void SetUINT32([In] ref Guid guidKey, uint unValue);
            void SetUINT64([In] ref Guid guidKey, ulong unValue);
            void SetDouble([In] ref Guid guidKey, double fValue);
            void SetGUID([In] ref Guid guidKey, [In] ref Guid guidValue);
            void SetString([In] ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            void SetBlob([In] ref Guid guidKey, IntPtr pBuf, uint cbBufSize);
            void SetUnknown([In] ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
            void LockStore();
            void UnlockStore();
            void GetCount(out uint pcItems);
            void GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
            void CopyAllItems(IntPtr pDest);
            void GetSampleFlags(out uint pdwSampleFlags);
            void SetSampleFlags(uint dwSampleFlags);
            void GetSampleTime(out long phnsSampleTime);
            [PreserveSig]
            int SetSampleTime(long hnsSampleTime);
            void GetSampleDuration(out long phnsSampleDuration);
            [PreserveSig]
            int SetSampleDuration(long hnsSampleDuration);
            void GetBufferCount(out uint pdwBufferCount);
            void GetBufferByIndex(uint dwIndex, out IMFMediaBuffer ppBuffer);
            [PreserveSig]
            int ConvertToContiguousBuffer(out IMFMediaBuffer ppBuffer);
            [PreserveSig]
            int AddBuffer(IMFMediaBuffer pBuffer);
            void RemoveBufferByIndex(uint dwIndex);
            void RemoveAllBuffers();
            void GetTotalLength(out uint pcbTotalLength);
            void CopyToBuffer(IMFMediaBuffer pBuffer);
        }

        [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFMediaBuffer
        {
            [PreserveSig]
            int Lock(out IntPtr ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);
            [PreserveSig]
            int Unlock();
            void GetCurrentLength(out uint pcbCurrentLength);
            [PreserveSig]
            int SetCurrentLength(uint cbCurrentLength);
            void GetMaxLength(out uint pcbMaxLength);
        }

        [ComImport, Guid("901db4c7-31ce-41a2-85dc-8fa0bf41b8da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICodecAPI
        {
            [PreserveSig]
            int IsSupported([In] ref Guid Api);
            [PreserveSig]
            int IsModifiable([In] ref Guid Api);
            [PreserveSig]
            int GetParameterRange([In] ref Guid Api, out object ValueMin, out object ValueMax, out object SteppingDelta);
            [PreserveSig]
            int GetParameterValues([In] ref Guid Api, out IntPtr Values, out uint ValuesCount);
            [PreserveSig]
            int GetDefaultValue([In] ref Guid Api, out object Value);
            [PreserveSig]
            int GetValue([In] ref Guid Api, out object Value);
            [PreserveSig]
            int SetValue([In] ref Guid Api, [In] ref object Value);
            [PreserveSig]
            int RegisterForEvent([In] ref Guid Api, IntPtr userData);
            [PreserveSig]
            int UnregisterForEvent([In] ref Guid Api);
            [PreserveSig]
            int SetAllDefaults();
            [PreserveSig]
            int SetValueWithNotify([In] ref Guid Api, [In] ref object Value, out IntPtr ChangedParam, out uint ChangedParamCount);
            [PreserveSig]
            int SetAllDefaultsWithNotify(out IntPtr ChangedParam, out uint ChangedParamCount);
            [PreserveSig]
            int GetAllSettings(IntPtr pStream);
            [PreserveSig]
            int SetAllSettings(IntPtr pStream);
            [PreserveSig]
            int SetAllSettingsWithNotify(IntPtr pStream, out IntPtr ChangedParam, out uint ChangedParamCount);
        }
    }
}
