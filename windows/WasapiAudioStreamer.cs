using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;

namespace AShare.Windows;

/// <summary>
/// Captures default Windows playback audio via WASAPI loopback and streams 16-bit PCM frames.
/// </summary>
internal sealed class WasapiAudioStreamer : IDisposable
{
    private const int ERender = 0;
    private const int EConsole = 0;
    private const uint DeviceStateActive = 0x00000001;
    private const uint StgmRead = 0x00000000;
    private const uint ClsctxAll = 23;
    private const int AudclntShareModeShared = 0;
    private const uint AudclntStreamFlagsLoopback = 0x00020000;
    private const uint AudclntBufferFlagsSilent = 0x2;
    private const ushort WaveFormatPcm = 1;
    private const ushort WaveFormatIeeeFloat = 3;
    private const ushort WaveFormatExtensible = 0xFFFE;

    private static readonly Guid ClsidMmDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidIAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    private static readonly Guid IidIAudioCaptureClient = new("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
    private static readonly Guid SubtypeIeeeFloat = new("00000003-0000-0010-8000-00AA00389B71");

    private readonly Func<byte, byte[], CancellationToken, Task> sendFrameAsync;
    private readonly bool preferVirtualAudioDevice;
    private readonly CancellationTokenSource stopSource = new();
    private Task? streamTask;

    public WasapiAudioStreamer(
        Func<byte, byte[], CancellationToken, Task> sendFrameAsync,
        bool preferVirtualAudioDevice = false)
    {
        this.sendFrameAsync = sendFrameAsync;
        this.preferVirtualAudioDevice = preferVirtualAudioDevice;
    }

    public void Start()
    {
        streamTask = Task.Run(RunLoopAsync, stopSource.Token);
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

    private async Task RunLoopAsync()
    {
        var token = stopSource.Token;
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioClient? audioClient = null;
        IAudioCaptureClient? captureClient = null;
        var mixFormatPtr = IntPtr.Zero;

        try
        {
            var enumType = Type.GetTypeFromCLSID(ClsidMmDeviceEnumerator)
                ?? throw new IOException("Windows audio device enumerator is unavailable.");
            enumerator = (IMMDeviceEnumerator)(Activator.CreateInstance(enumType)
                ?? throw new IOException("Could not create Windows audio enumerator."));

            if (preferVirtualAudioDevice)
            {
                device = TryFindVirtualAudioEndpoint(enumerator);
            }
            if (device is null)
            {
                ThrowIfFailed(enumerator.GetDefaultAudioEndpoint(ERender, EConsole, out device), "GetDefaultAudioEndpoint");
            }
            var iidAudioClient = IidIAudioClient;
            ThrowIfFailed(device.Activate(ref iidAudioClient, ClsctxAll, IntPtr.Zero, out var clientObj), "Activate(IAudioClient)");
            audioClient = (IAudioClient)clientObj;

            ThrowIfFailed(audioClient.GetMixFormat(out mixFormatPtr), "GetMixFormat");
            var format = Marshal.PtrToStructure<WAVEFORMATEX>(mixFormatPtr);
            var isFloat = IsFloatFormat(mixFormatPtr, format);
            var inChannels = Math.Max(1, (int)format.nChannels);
            var outChannels = Math.Min(inChannels, 2);
            var sampleRate = (int)format.nSamplesPerSec;
            var bitsPerSample = (int)format.wBitsPerSample;

            var configPayload = new byte[12];
            BinaryPrimitives.WriteInt32BigEndian(configPayload.AsSpan(0, 4), sampleRate);
            BinaryPrimitives.WriteInt32BigEndian(configPayload.AsSpan(4, 4), outChannels);
            BinaryPrimitives.WriteInt32BigEndian(configPayload.AsSpan(8, 4), 16);
            await sendFrameAsync(UsbPhoneConnection.FrameTypeAudioConfig, configPayload, token);

            // 20 ms buffer in 100-ns units.
            ThrowIfFailed(
                audioClient.Initialize(
                    AudclntShareModeShared,
                    AudclntStreamFlagsLoopback,
                    200_000,
                    0,
                    mixFormatPtr,
                    IntPtr.Zero),
                "IAudioClient.Initialize");

            var iidCapture = IidIAudioCaptureClient;
            ThrowIfFailed(audioClient.GetService(ref iidCapture, out var captureObj), "GetService(IAudioCaptureClient)");
            captureClient = (IAudioCaptureClient)captureObj;

            ThrowIfFailed(audioClient.Start(), "IAudioClient.Start");

            while (!token.IsCancellationRequested)
            {
                ThrowIfFailed(captureClient.GetNextPacketSize(out var packetFrames), "GetNextPacketSize");
                if (packetFrames == 0)
                {
                    await Task.Delay(5, token);
                    continue;
                }

                while (packetFrames > 0 && !token.IsCancellationRequested)
                {
                    ThrowIfFailed(
                        captureClient.GetBuffer(
                            out var dataPtr,
                            out var numFrames,
                            out var flags,
                            out _,
                            out _),
                        "GetBuffer");

                    byte[]? pcmBytes = null;
                    try
                    {
                        if (numFrames > 0 && (flags & AudclntBufferFlagsSilent) == 0)
                        {
                            pcmBytes = ConvertToPcm16(
                                dataPtr,
                                (int)numFrames,
                                inChannels,
                                outChannels,
                                bitsPerSample,
                                isFloat);
                        }
                    }
                    finally
                    {
                        captureClient.ReleaseBuffer(numFrames);
                    }

                    if (pcmBytes is { Length: > 0 })
                    {
                        await sendFrameAsync(UsbPhoneConnection.FrameTypeAudioPcm, pcmBytes, token);
                    }

                    ThrowIfFailed(captureClient.GetNextPacketSize(out packetFrames), "GetNextPacketSize");
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (COMException)
        {
            // Audio endpoint changed or unavailable; stop audio without breaking video.
        }
        finally
        {
            if (audioClient is not null)
            {
                try
                {
                    audioClient.Stop();
                }
                catch (COMException)
                {
                    // Ignore stop error.
                }
            }

            if (mixFormatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFormatPtr);
            if (captureClient is not null) Marshal.ReleaseComObject(captureClient);
            if (audioClient is not null) Marshal.ReleaseComObject(audioClient);
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    private static unsafe byte[] ConvertToPcm16(
        IntPtr dataPtr,
        int frames,
        int inChannels,
        int outChannels,
        int bitsPerSample,
        bool isFloat)
    {
        var output = new byte[frames * outChannels * 2];
        fixed (byte* outPtr = output)
        {
            var dst = (short*)outPtr;
            if (isFloat && bitsPerSample == 32)
            {
                var src = (float*)dataPtr;
                for (var f = 0; f < frames; f++)
                {
                    var baseIdx = f * inChannels;
                    for (var c = 0; c < outChannels; c++)
                    {
                        var sample = Math.Clamp(src[baseIdx + c], -1.0f, 1.0f);
                        dst[f * outChannels + c] = (short)(sample * 32767.0f);
                    }
                }
            }
            else if (!isFloat && bitsPerSample == 16)
            {
                var src = (short*)dataPtr;
                for (var f = 0; f < frames; f++)
                {
                    var baseIdx = f * inChannels;
                    for (var c = 0; c < outChannels; c++)
                    {
                        dst[f * outChannels + c] = src[baseIdx + c];
                    }
                }
            }
        }

        return output;
    }

    private static bool IsFloatFormat(IntPtr formatPtr, WAVEFORMATEX format)
    {
        if (format.wFormatTag == WaveFormatIeeeFloat)
        {
            return true;
        }

        if (format.wFormatTag == WaveFormatPcm)
        {
            return false;
        }

        if (format.wFormatTag == WaveFormatExtensible && format.cbSize >= 22)
        {
            var subFormatOffset = Marshal.SizeOf<WAVEFORMATEX>() + 6;
            var guidBytes = new byte[16];
            Marshal.Copy(IntPtr.Add(formatPtr, subFormatOffset), guidBytes, 0, 16);
            return new Guid(guidBytes) == SubtypeIeeeFloat;
        }

        return format.wBitsPerSample == 32;
    }

    private static void ThrowIfFailed(int hr, string operation)
    {
        if (hr < 0)
        {
            throw new COMException($"{operation} failed with HRESULT 0x{hr:X8}", hr);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    private static IMMDevice? TryFindVirtualAudioEndpoint(IMMDeviceEnumerator enumerator)
    {
        if (enumerator.EnumAudioEndpoints(ERender, DeviceStateActive, out var collectionObj) < 0 ||
            collectionObj is not IMMDeviceCollection collection)
        {
            return null;
        }

        try
        {
            if (collection.GetCount(out var count) < 0)
            {
                return null;
            }

            var key = new PROPERTYKEY
            {
                fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
                pid = 14 // PKEY_Device_FriendlyName
            };

            for (uint i = 0; i < count; i++)
            {
                if (collection.Item(i, out var candidate) < 0) continue;
                try
                {
                    if (candidate.OpenPropertyStore(StgmRead, out var store) >= 0)
                    {
                        try
                        {
                            if (store.GetValue(ref key, out var prop) >= 0)
                            {
                                var name = prop.vt == 31 && prop.pwszVal != IntPtr.Zero
                                    ? Marshal.PtrToStringUni(prop.pwszVal)
                                    : null;
                                PropVariantClear(ref prop);
                                if (name is not null && name.Contains("Virtual Audio", StringComparison.OrdinalIgnoreCase))
                                {
                                    return candidate;
                                }
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(store);
                        }
                    }
                }
                catch (COMException)
                {
                    // Ignore unreadable endpoint.
                }

                Marshal.ReleaseComObject(candidate);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(collection);
        }

        return null;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public IntPtr pwszVal;
        public IntPtr padding;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, uint dwStateMask, [MarshalAs(UnmanagedType.IUnknown)] out object ppDevices);
        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig]
        int GetCount(out uint pcDevices);
        [PreserveSig]
        int Item(uint nDevice, out IMMDevice ppDevice);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig]
        int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint cProps);
        [PreserveSig]
        int GetAt(uint iProp, out PROPERTYKEY pkey);
        [PreserveSig]
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig]
        int Initialize(int ShareMode, uint StreamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr AudioSessionGuid);
        int GetBufferSize(out uint pNumBufferFrames);
        int GetStreamLatency(out long phnsLatency);
        int GetCurrentPadding(out uint pNumPaddingFrames);
        int IsFormatSupported(int ShareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
        [PreserveSig]
        int GetMixFormat(out IntPtr ppDeviceFormat);
        int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
        [PreserveSig]
        int Start();
        [PreserveSig]
        int Stop();
        int Reset();
        int SetEventHandle(IntPtr eventHandle);
        [PreserveSig]
        int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig]
        int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
        [PreserveSig]
        int ReleaseBuffer(uint NumFramesRead);
        [PreserveSig]
        int GetNextPacketSize(out uint pNumFramesInNextPacket);
    }
}
