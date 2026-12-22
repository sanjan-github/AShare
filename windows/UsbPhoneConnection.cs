using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AShare.Windows;

internal sealed class UsbPhoneConnection
{
    public const byte FrameTypeVideoConfig = 0x01;
    public const byte FrameTypeVideoFrame = 0x02;
    public const byte FrameTypePing = 0x03;
    public const byte FrameTypePong = 0x04;
    public const byte FrameTypeDisconnect = 0x05;
    public const byte FrameTypeAudioConfig = 0x06;
    public const byte FrameTypeAudioPcm = 0x07;
    public const byte FrameTypeTouchEvent = 0x08;
    public const byte FrameTypeAudioRoute = 0x09;

    private const int DevicePort = 39081;
    private const string Hello = "HELLO ASHARE/1";
    private const string Connected = "CONNECTED ASHARE/1";

    private readonly SemaphoreSlim connectionLock = new(1, 1);
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly ShareTransferCoordinator shareCoordinator = new();
    private TcpClient? client;
    private NetworkStream? stream;
    private CancellationTokenSource? monitorCancellation;
    private H264ScreenStreamer? streamer;
    private WasapiAudioStreamer? audioStreamer;
    private volatile DisplayBoundsBox? activeDisplayBox;
    private byte audioRouteMode = 0;
    private string? deviceSerial;
    private int hostPort;

    public event Action<string>? StatusChanged;
    public event Action<byte>? AudioRouteChanged;
    public event Action<string>? ClipboardTextReceived;
    public event Action<ShareTransferProgress>? FileTransferProgress;
    public event Action<ReceivedShareItem>? FileReceived;
    public event Action<string>? ShareError;

    public bool IsConnected => client is not null;
    public bool IsShareOnly { get; set; }

    public async Task ConnectAsync(Action<string> updateStatus)
    {
        await connectionLock.WaitAsync();
        try
        {
            if (client is not null)
            {
                throw new InvalidOperationException("A phone is already connected.");
            }

            updateStatus("Looking for a USB phone…");
            var devices = await AdbClient.RunAdbAsync("devices", "-l");
            var serial = AdbClient.FindSingleUsbDevice(devices);
            var port = GetAvailablePort();

            updateStatus("Opening the USB connection…");
            await AdbClient.RunAdbAsync("-s", serial, "forward", $"tcp:{port}", $"tcp:{DevicePort}");

            using var connectTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            TcpClient? newClient = null;
            try
            {
                NetworkStream? connectedStream = null;
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    var candidate = new TcpClient { NoDelay = true };
                    try
                    {
                        await candidate.ConnectAsync(IPAddress.Loopback, port, connectTimeout.Token);
                        var candidateStream = candidate.GetStream();

                        var helloBytes = Encoding.UTF8.GetBytes(Hello + "\n");
                        await candidateStream.WriteAsync(helloBytes, connectTimeout.Token);
                        await candidateStream.FlushAsync(connectTimeout.Token);

                        var line1 = await ReadLineUtf8Async(candidateStream, connectTimeout.Token);
                        var line2 = line1 == Hello ? await ReadLineUtf8Async(candidateStream, connectTimeout.Token) : null;
                        if (line1 == Hello && line2 == Connected)
                        {
                            newClient = candidate;
                            connectedStream = candidateStream;
                            break;
                        }

                        candidate.Dispose();
                        if (attempt == 0)
                        {
                            await Task.Delay(350, connectTimeout.Token);
                            continue;
                        }
                        throw new IOException("The phone returned an invalid AShare handshake.");
                    }
                    catch (IOException) when (attempt == 0)
                    {
                        candidate.Dispose();
                        await Task.Delay(350, connectTimeout.Token);
                    }
                    catch
                    {
                        candidate.Dispose();
                        throw;
                    }
                }

                if (newClient is null || connectedStream is null)
                {
                    throw new IOException("The phone returned an invalid AShare handshake.");
                }

                client = newClient;
                stream = connectedStream;
                deviceSerial = serial;
                hostPort = port;
                monitorCancellation = new CancellationTokenSource();
                _ = MonitorConnectionAsync(newClient, connectedStream, monitorCancellation.Token);
                updateStatus("Phone connected over USB.");
            }
            catch
            {
                newClient?.Dispose();
                await TryRemoveForwardAsync(serial, port);
                throw;
            }
        }
        finally
        {
            connectionLock.Release();
        }
    }

    public async Task StartStreamingAsync(
        DisplayBounds display,
        byte audioMode,
        Action<string> onStreamError,
        Action<DisplayBounds>? onModeChanged = null)
    {
        await connectionLock.WaitAsync();
        try
        {
            if (client is null || stream is null)
            {
                throw new InvalidOperationException("Connect a phone before streaming.");
            }

            await StopStreamerCoreAsync();
            activeDisplayBox = new DisplayBoundsBox(display);
            audioRouteMode = audioMode;

            var newStreamer = new H264ScreenStreamer(
                display,
                SendFrameAsync,
                updated =>
                {
                    activeDisplayBox = new DisplayBoundsBox(updated);
                    onModeChanged?.Invoke(updated);
                });
            streamer = newStreamer;
            newStreamer.Start(onStreamError);

            await SendAudioRouteCoreAsync(audioMode, CancellationToken.None);
            if (audioMode != 1)
            {
                var newAudio = new WasapiAudioStreamer(SendFrameAsync);
                audioStreamer = newAudio;
                newAudio.Start();
            }
        }
        finally
        {
            connectionLock.Release();
        }
    }

    public async Task SetAudioRouteModeAsync(byte audioMode)
    {
        await connectionLock.WaitAsync();
        try
        {
            audioRouteMode = audioMode;
            if (stream is null)
            {
                return;
            }

            await ApplyAudioRouteCoreAsync(audioMode, notifyPhone: true);
        }
        finally
        {
            connectionLock.Release();
        }
    }

    private async Task ApplyAudioRouteCoreAsync(byte audioMode, bool notifyPhone)
    {
        audioRouteMode = audioMode;
        var activeAudio = audioStreamer;
        audioStreamer = null;
        if (activeAudio is not null)
        {
            await activeAudio.StopAsync();
            activeAudio.Dispose();
        }

        if (notifyPhone && stream is not null)
        {
            await SendAudioRouteCoreAsync(audioMode, CancellationToken.None);
        }

        if (audioMode != 1 && stream is not null && activeDisplayBox is not null)
        {
            var newAudio = new WasapiAudioStreamer(SendFrameAsync);
            audioStreamer = newAudio;
            newAudio.Start();
        }
    }

    private Task SendAudioRouteCoreAsync(byte audioMode, CancellationToken token)
    {
        return SendFrameAsync(FrameTypeAudioRoute, [audioMode], token);
    }

    public async Task StopStreamingAsync()
    {
        await connectionLock.WaitAsync();
        try
        {
            await StopStreamerCoreAsync();
        }
        finally
        {
            connectionLock.Release();
        }
    }

    public Task SendSessionModeAsync(byte sessionMode, CancellationToken cancellationToken = default)
    {
        IsShareOnly = sessionMode == ShareProtocol.SessionModeShareOnly;
        return SendFrameAsync(ShareProtocol.FrameTypeSessionMode, [sessionMode], cancellationToken);
    }

    public Task SendClipboardTextAsync(string text, CancellationToken cancellationToken = default)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length > ShareProtocol.MaxClipboardUtf8Bytes)
        {
            throw new InvalidOperationException("Clipboard text exceeds the 1 MB limit.");
        }

        return SendFrameAsync(ShareProtocol.FrameTypeClipboardText, bytes, cancellationToken);
    }

    public Task SendFilesAsync(
        IReadOnlyList<string> filePaths,
        CancellationToken cancellationToken = default)
    {
        if (stream is null)
        {
            throw new InvalidOperationException("Connect your phone before sending files.");
        }

        return shareCoordinator.SendFilesAsync(
            filePaths,
            SendFrameAsync,
            progress => FileTransferProgress?.Invoke(progress),
            cancellationToken);
    }

    public async Task DisconnectAsync()
    {
        await connectionLock.WaitAsync();
        try
        {
            await DisconnectCoreAsync();
        }
        finally
        {
            connectionLock.Release();
        }
    }

    private async Task SendFrameAsync(byte frameType, byte[] payload, CancellationToken cancellationToken)
    {
        var activeStream = stream;
        if (activeStream is null)
        {
            return;
        }

        var header = new byte[5];
        header[0] = frameType;
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(1, 4), payload.Length);

        await writeLock.WaitAsync(cancellationToken);
        try
        {
            if (!ReferenceEquals(stream, activeStream))
            {
                return;
            }

            await activeStream.WriteAsync(header, cancellationToken);
            if (payload.Length > 0)
            {
                await activeStream.WriteAsync(payload, cancellationToken);
            }
            await activeStream.FlushAsync(cancellationToken);
        }
        finally
        {
            writeLock.Release();
        }
    }

    private async Task MonitorConnectionAsync(
        TcpClient monitoredClient,
        NetworkStream monitoredStream,
        CancellationToken cancellationToken)
    {
        string reason;
        var header = new byte[5];
        try
        {
            while (true)
            {
                await monitoredStream.ReadExactlyAsync(header, cancellationToken);
                var frameType = header[0];
                var payloadLength = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1, 4));
                if (payloadLength < 0 || payloadLength > 16 * 1024 * 1024)
                {
                    throw new IOException("The phone sent an invalid frame length.");
                }

                byte[]? payload = null;
                if (payloadLength > 0)
                {
                    payload = new byte[payloadLength];
                    await monitoredStream.ReadExactlyAsync(payload, cancellationToken);
                }

                if (frameType == FrameTypePing)
                {
                    await SendFrameAsync(FrameTypePong, [], cancellationToken);
                }
                else if (frameType == FrameTypeTouchEvent && payload is { Length: >= 9 } && activeDisplayBox is { } dispBox)
                {
                    var action = payload[0];
                    var nx = BinaryPrimitives.ReadSingleBigEndian(payload.AsSpan(1, 4));
                    var ny = BinaryPrimitives.ReadSingleBigEndian(payload.AsSpan(5, 4));
                    WindowsInputInjector.InjectTouch(dispBox.Value, action, nx, ny);
                }
                else if (frameType == FrameTypeAudioRoute && payload is { Length: >= 1 })
                {
                    var mode = payload[0];
                    await connectionLock.WaitAsync(cancellationToken);
                    try
                    {
                        if (ReferenceEquals(client, monitoredClient))
                        {
                            await ApplyAudioRouteCoreAsync(mode, notifyPhone: false);
                        }
                    }
                    finally
                    {
                        connectionLock.Release();
                    }
                    AudioRouteChanged?.Invoke(mode);
                }
                else if (ShareProtocol.IsShareFrame(frameType))
                {
                    shareCoordinator.EnqueueIncomingFrame(
                        frameType,
                        payload,
                        text => ClipboardTextReceived?.Invoke(text),
                        progress => FileTransferProgress?.Invoke(progress),
                        item => FileReceived?.Invoke(item),
                        err => ShareError?.Invoke(err));
                }
                else if (frameType == FrameTypeDisconnect)
                {
                    throw new IOException("The phone closed the session.");
                }
                else
                {
                    throw new IOException("The phone sent an unexpected connection message.");
                }
            }
        }
        catch (EndOfStreamException)
        {
            reason = "The phone closed the connection.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (IOException exception)
        {
            reason = exception.Message;
        }
        catch (SocketException exception)
        {
            reason = exception.Message;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        await connectionLock.WaitAsync();
        try
        {
            if (!ReferenceEquals(client, monitoredClient))
            {
                return;
            }

            await DisconnectCoreAsync();
            StatusChanged?.Invoke($"USB phone disconnected: {reason}");
        }
        finally
        {
            connectionLock.Release();
        }
    }

    private async Task StopStreamerCoreAsync()
    {
        activeDisplayBox = null;
        var activeAudio = audioStreamer;
        audioStreamer = null;
        if (activeAudio is not null)
        {
            await activeAudio.StopAsync();
            activeAudio.Dispose();
        }

        var activeStreamer = streamer;
        streamer = null;
        if (activeStreamer is not null)
        {
            await activeStreamer.StopAsync();
            activeStreamer.Dispose();
        }
    }

    private async Task DisconnectCoreAsync()
    {
        IsShareOnly = false;
        shareCoordinator.AbortAllIncoming();
        await StopStreamerCoreAsync();

        var serial = deviceSerial;
        var port = hostPort;
        monitorCancellation?.Cancel();
        stream?.Dispose();
        stream = null;
        client?.Dispose();
        client = null;
        monitorCancellation?.Dispose();
        monitorCancellation = null;
        deviceSerial = null;
        hostPort = 0;

        if (serial is not null && port != 0)
        {
            await TryRemoveForwardAsync(serial, port);
        }
    }

    private static async Task<string?> ReadLineUtf8Async(Stream stream, CancellationToken cancellationToken)
    {
        var bytes = new List<byte>(64);
        var single = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(single, cancellationToken);
            if (read == 0)
            {
                return bytes.Count == 0 ? null : Encoding.UTF8.GetString(bytes.ToArray());
            }

            if (single[0] == (byte)'\n')
            {
                break;
            }

            if (single[0] != (byte)'\r')
            {
                if (bytes.Count >= 4096)
                {
                    throw new IOException("The phone sent an oversized handshake line.");
                }
                bytes.Add(single[0]);
            }
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static int GetAvailablePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task TryRemoveForwardAsync(string serial, int port)
    {
        try
        {
            await AdbClient.RunAdbAsync("-s", serial, "forward", "--remove", $"tcp:{port}");
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            // A disconnected phone may prevent ADB from removing its old forward.
        }
    }
}
