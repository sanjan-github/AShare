using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace AShare.Windows;

internal sealed record WifiPairingInfo(
    string PairingCode,
    int Port,
    string FingerprintHex,
    IReadOnlyList<string> CandidateIps,
    string QrPayload);

internal sealed class WifiPhoneHost
{
    public const int DefaultTlsPort = 39082;
    public const int DiscoveryPort = 39083;

    private const string HelloPrefix = "HELLO ASHARE/1";
    private const string Connected = "CONNECTED ASHARE/1";
    private const string DiscoverRequest = "ASHARE_DISCOVER/1";

    private readonly SemaphoreSlim stateLock = new(1, 1);
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly ShareTransferCoordinator shareCoordinator = new();

    private TcpListener? listener;
    private UdpClient? discoveryClient;
    private CancellationTokenSource? hostCancellation;
    private X509Certificate2? certificate;
    private TcpClient? activeClient;
    private SslStream? activeStream;
    private H264ScreenStreamer? streamer;
    private WasapiAudioStreamer? audioStreamer;
    private volatile DisplayBoundsBox? activeDisplayBox;
    private string? activePairingCode;
    private int failedPairingAttempts;

    public event Action? ClientConnected;
    public event Action<string>? StatusChanged;
    public event Action<byte>? AudioRouteChanged;
    public event Action<string>? ClipboardTextReceived;
    public event Action<ShareTransferProgress>? FileTransferProgress;
    public event Action<ReceivedShareItem>? FileReceived;
    public event Action<string>? ShareError;

    public bool IsHosting => listener is not null;
    public bool IsConnected => activeStream is not null;
    public bool IsShareOnly { get; set; }

    public async Task<WifiPairingInfo> StartHostingAsync()
    {
        await stateLock.WaitAsync();
        try
        {
            await StopHostingCoreAsync();

            var ips = GetCandidateIpv4Addresses();
            if (ips.Count == 0)
            {
                throw new IOException("No active Wi-Fi or hotspot network found. Connect to Wi-Fi or turn on Mobile Hotspot.");
            }

            certificate = CreateEphemeralCertificate();
            var fingerprintHex = Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256));
            var code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
            activePairingCode = code;
            Interlocked.Exchange(ref failedPairingAttempts, 0);

            var tcpListener = CreateListener();
            var port = ((IPEndPoint)tcpListener.LocalEndpoint).Port;
            listener = tcpListener;

            var udp = new UdpClient(new IPEndPoint(IPAddress.Any, DiscoveryPort))
            {
                EnableBroadcast = true
            };
            discoveryClient = udp;

            hostCancellation = new CancellationTokenSource();
            var token = hostCancellation.Token;
            _ = AcceptLoopAsync(tcpListener, certificate, code, token);
            _ = DiscoveryLoopAsync(udp, port, fingerprintHex, token);

            var qrPayload = $"ashare://pair?ips={string.Join(',', ips)}&port={port}&code={code}&fp={fingerprintHex}";
            return new WifiPairingInfo(code, port, fingerprintHex, ips, qrPayload);
        }
        finally
        {
            stateLock.Release();
        }
    }

    public async Task StartStreamingAsync(
        DisplayBounds display,
        byte audioMode,
        Action<string> onStreamError,
        Action<DisplayBounds>? onModeChanged = null)
    {
        await stateLock.WaitAsync();
        try
        {
            if (activeStream is null)
            {
                throw new InvalidOperationException("No Wi-Fi phone is connected.");
            }

            await StopStreamerCoreAsync();
            activeDisplayBox = new DisplayBoundsBox(display);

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
            stateLock.Release();
        }
    }

    public async Task SetAudioRouteModeAsync(byte audioMode)
    {
        await stateLock.WaitAsync();
        try
        {
            if (activeStream is null)
            {
                return;
            }

            await ApplyAudioRouteCoreAsync(audioMode, notifyPhone: true);
        }
        finally
        {
            stateLock.Release();
        }
    }

    private async Task ApplyAudioRouteCoreAsync(byte audioMode, bool notifyPhone)
    {
        var activeAudio = audioStreamer;
        audioStreamer = null;
        if (activeAudio is not null)
        {
            await activeAudio.StopAsync();
            activeAudio.Dispose();
        }

        if (notifyPhone && activeStream is not null)
        {
            await SendAudioRouteCoreAsync(audioMode, CancellationToken.None);
        }

        if (audioMode != 1 && activeStream is not null && activeDisplayBox is not null)
        {
            var newAudio = new WasapiAudioStreamer(SendFrameAsync);
            audioStreamer = newAudio;
            newAudio.Start();
        }
    }

    private Task SendAudioRouteCoreAsync(byte audioMode, CancellationToken token)
    {
        return SendFrameAsync(UsbPhoneConnection.FrameTypeAudioRoute, [audioMode], token);
    }

    public async Task StopStreamingAsync()
    {
        await stateLock.WaitAsync();
        try
        {
            await StopStreamerCoreAsync();
        }
        finally
        {
            stateLock.Release();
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
        if (activeStream is null)
        {
            throw new InvalidOperationException("Connect your phone before sending files.");
        }

        return shareCoordinator.SendFilesAsync(
            filePaths,
            SendFrameAsync,
            progress => FileTransferProgress?.Invoke(progress),
            cancellationToken);
    }

    public async Task DisconnectClientAsync()
    {
        await stateLock.WaitAsync();
        try
        {
            await DisconnectClientCoreAsync();
        }
        finally
        {
            stateLock.Release();
        }
    }

    public async Task StopHostingAsync()
    {
        await stateLock.WaitAsync();
        try
        {
            await StopHostingCoreAsync();
        }
        finally
        {
            stateLock.Release();
        }
    }

    private async Task AcceptLoopAsync(
        TcpListener tcpListener,
        X509Certificate2 cert,
        string expectedCode,
        CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await tcpListener.AcceptTcpClientAsync(token);
                client.NoDelay = true;
                _ = HandleClientAsync(client, cert, expectedCode, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (ObjectDisposedException)
        {
            // Listener stopped.
        }
        catch (SocketException exception)
        {
            StatusChanged?.Invoke($"Wi-Fi host stopped: {exception.Message}");
        }
    }

    private async Task HandleClientAsync(
        TcpClient client,
        X509Certificate2 cert,
        string expectedCode,
        CancellationToken token)
    {
        SslStream? ssl = null;
        var promotedToActive = false;
        var reason = "Phone disconnected.";
        using var authTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
            authTimeout.CancelAfter(TimeSpan.FromSeconds(10));
            await ssl.AuthenticateAsServerAsync(
                new SslServerAuthenticationOptions
                {
                    ServerCertificate = cert,
                    ClientCertificateRequired = false,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                },
                authTimeout.Token);

            var line = await ReadLineUtf8Async(ssl, authTimeout.Token) ?? string.Empty;
            var expectedLineBytes = Encoding.UTF8.GetBytes($"{HelloPrefix} {expectedCode}");
            var actualLineBytes = Encoding.UTF8.GetBytes(line);
            if (actualLineBytes.Length != expectedLineBytes.Length ||
                !CryptographicOperations.FixedTimeEquals(actualLineBytes, expectedLineBytes))
            {
                var fails = Interlocked.Increment(ref failedPairingAttempts);
                await Task.Delay(Math.Min(4000, 300 * fails), token);
                StatusChanged?.Invoke("Rejected an unpaired Wi-Fi connection attempt (wrong pairing code).");
                return;
            }
            Interlocked.Exchange(ref failedPairingAttempts, 0);

            var responseBytes = Encoding.UTF8.GetBytes($"{HelloPrefix}\n{Connected}\n");
            await ssl.WriteAsync(responseBytes, authTimeout.Token);
            await ssl.FlushAsync(authTimeout.Token);

            await stateLock.WaitAsync(token);
            try
            {
                await DisconnectClientCoreAsync();
                activeClient = client;
                activeStream = ssl;
                promotedToActive = true;
            }
            finally
            {
                stateLock.Release();
            }

            ClientConnected?.Invoke();

            var header = new byte[5];
            while (!token.IsCancellationRequested)
            {
                await ssl.ReadExactlyAsync(header, token);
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
                    await ssl.ReadExactlyAsync(payload, token);
                }

                if (frameType == UsbPhoneConnection.FrameTypePing)
                {
                    await SendFrameAsync(UsbPhoneConnection.FrameTypePong, [], token);
                }
                else if (frameType == UsbPhoneConnection.FrameTypeTouchEvent && payload is { Length: >= 9 } && activeDisplayBox is { } dispBox)
                {
                    var action = payload[0];
                    var nx = BinaryPrimitives.ReadSingleBigEndian(payload.AsSpan(1, 4));
                    var ny = BinaryPrimitives.ReadSingleBigEndian(payload.AsSpan(5, 4));
                    WindowsInputInjector.InjectTouch(dispBox.Value, action, nx, ny);
                }
                else if (frameType == UsbPhoneConnection.FrameTypeAudioRoute && payload is { Length: >= 1 })
                {
                    var mode = payload[0];
                    await stateLock.WaitAsync(token);
                    try
                    {
                        if (ReferenceEquals(activeClient, client))
                        {
                            await ApplyAudioRouteCoreAsync(mode, notifyPhone: false);
                        }
                    }
                    finally
                    {
                        stateLock.Release();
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
                else if (frameType == UsbPhoneConnection.FrameTypeDisconnect)
                {
                    reason = "Phone disconnected.";
                    break;
                }
                else
                {
                    throw new IOException("The phone sent an unexpected Wi-Fi message.");
                }
            }
        }
        catch (EndOfStreamException)
        {
            reason = "Phone closed the Wi-Fi connection.";
        }
        catch (OperationCanceledException) when (authTimeout.IsCancellationRequested || token.IsCancellationRequested)
        {
            if (!promotedToActive)
            {
                return;
            }
            reason = "Wi-Fi session timed out.";
        }
        catch (Exception exception) when (exception is IOException or SocketException or AuthenticationException)
        {
            reason = exception.Message;
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        finally
        {
            if (!promotedToActive)
            {
                ssl?.Dispose();
                client.Dispose();
            }
        }

        await stateLock.WaitAsync();
        try
        {
            if (!ReferenceEquals(activeClient, client))
            {
                ssl?.Dispose();
                client.Dispose();
                return;
            }

            await DisconnectClientCoreAsync();
            StatusChanged?.Invoke($"Wi-Fi disconnected: {reason}");
        }
        finally
        {
            stateLock.Release();
        }
    }

    private async Task DiscoveryLoopAsync(
        UdpClient udp,
        int tlsPort,
        string fingerprintHex,
        CancellationToken token)
    {
        var replyBytes = Encoding.UTF8.GetBytes(
            $"ASHARE_HOST/1|{Environment.MachineName}|{tlsPort}|{fingerprintHex}");
        try
        {
            while (!token.IsCancellationRequested)
            {
                var result = await udp.ReceiveAsync(token);
                var text = Encoding.UTF8.GetString(result.Buffer).Trim();
                if (text == DiscoverRequest)
                {
                    await udp.SendAsync(replyBytes, result.RemoteEndPoint, token);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (ObjectDisposedException)
        {
            // UDP client closed.
        }
        catch (SocketException)
        {
            // Ignore transient UDP socket errors.
        }
    }

    private async Task SendFrameAsync(byte frameType, byte[] payload, CancellationToken cancellationToken)
    {
        var current = activeStream;
        if (current is null)
        {
            return;
        }

        var header = new byte[5];
        header[0] = frameType;
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(1, 4), payload.Length);

        await writeLock.WaitAsync(cancellationToken);
        try
        {
            if (!ReferenceEquals(activeStream, current))
            {
                return;
            }

            await current.WriteAsync(header, cancellationToken);
            if (payload.Length > 0)
            {
                await current.WriteAsync(payload, cancellationToken);
            }
            await current.FlushAsync(cancellationToken);
        }
        finally
        {
            writeLock.Release();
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

        var activeVideo = streamer;
        streamer = null;
        if (activeVideo is not null)
        {
            await activeVideo.StopAsync();
            activeVideo.Dispose();
        }
    }

    private async Task DisconnectClientCoreAsync()
    {
        IsShareOnly = false;
        shareCoordinator.AbortAllIncoming();
        await StopStreamerCoreAsync();
        activeStream?.Dispose();
        activeStream = null;
        activeClient?.Dispose();
        activeClient = null;
    }

    private async Task StopHostingCoreAsync()
    {
        hostCancellation?.Cancel();
        await DisconnectClientCoreAsync();

        listener?.Stop();
        listener = null;
        discoveryClient?.Dispose();
        discoveryClient = null;
        hostCancellation?.Dispose();
        hostCancellation = null;
        certificate?.Dispose();
        certificate = null;
        activePairingCode = null;
    }

    private static TcpListener CreateListener()
    {
        try
        {
            var preferred = new TcpListener(IPAddress.Any, DefaultTlsPort);
            preferred.Start();
            return preferred;
        }
        catch (SocketException)
        {
            var fallback = new TcpListener(IPAddress.Any, 0);
            fallback.Start();
            return fallback;
        }
    }

    private static X509Certificate2 CreateEphemeralCertificate()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=AShare", ecdsa, HashAlgorithmName.SHA256);
        var now = DateTimeOffset.UtcNow;
        using var cert = request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pkcs12), null);
    }

    public static IReadOnlyList<string> GetCandidateIpv4Addresses()
    {
        var preferred = new List<string>();
        var secondary = new List<string>();

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                {
                    continue;
                }

                var ip = unicast.Address.ToString();
                if (ip.StartsWith("169.254.", StringComparison.Ordinal))
                {
                    continue;
                }

                if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ||
                    ip.StartsWith("192.168.137.", StringComparison.Ordinal))
                {
                    preferred.Add(ip);
                }
                else
                {
                    secondary.Add(ip);
                }
            }
        }

        preferred.AddRange(secondary);
        return preferred;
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
                    throw new IOException("The phone sent an oversized Wi-Fi handshake line.");
                }
                bytes.Add(single[0]);
            }
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}
