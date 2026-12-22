using System.Buffers.Binary;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace AShare.Windows;

/// <summary>
/// Captures default Windows playback audio via WASAPI loopback and streams 16-bit PCM frames.
/// </summary>
internal sealed class WasapiAudioStreamer : IDisposable
{
    private const int ERender = 0;
    private const int EConsole = 0;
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
    private readonly CancellationTokenSource stopSource = new();
    private Task? streamTask;

    public WasapiAudioStreamer(Func<byte, byte[], CancellationToken, Task> sendFrameAsync)
    {
        this.sendFrameAsync = sendFrameAsync;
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

            ThrowIfFailed(enumerator.GetDefaultAudioEndpoint(ERender, EConsole, out device), "GetDefaultAudioEndpoint");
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
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException)
        {
            // Socket closed while audio was shutting down.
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

    private static unsafe byte[]? ConvertToPcm16(
        IntPtr dataPtr,
        int frames,
        int inChannels,
        int outChannels,
        int bitsPerSample,
        bool isFloat)
    {
        if (!((isFloat && bitsPerSample == 32) || (!isFloat && bitsPerSample == 16)))
        {
            return null;
        }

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

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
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

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IntPtr ppDevices);
        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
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
