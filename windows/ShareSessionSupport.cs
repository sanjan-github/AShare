using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace AShare.Windows;

internal static class ShareProtocol
{
    public const byte FrameTypeClipboardText = 0x0A;
    public const byte FrameTypeFileStart = 0x0B;
    public const byte FrameTypeFileChunk = 0x0C;
    public const byte FrameTypeFileEnd = 0x0D;
    public const byte FrameTypeSessionMode = 0x0E;

    public const byte SessionModeSecondScreen = 0x00;
    public const byte SessionModeShareOnly = 0x01;

    public const int MaxClipboardUtf8Bytes = 1024 * 1024;
    public const int FileChunkSize = 64 * 1024;
    public const int MaxFileStartPayloadBytes = 8192;
    public const int MaxFileChunkPayloadBytes = 4 + FileChunkSize;

    public static bool IsShareFrame(byte frameType) =>
        frameType is FrameTypeClipboardText or FrameTypeFileStart or FrameTypeFileChunk or FrameTypeFileEnd;

    public static string SanitizeFileName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return "shared-file.bin";
        }

        var leaf = rawName;
        var lastSep = Math.Max(leaf.LastIndexOf('/'), leaf.LastIndexOf('\\'));
        if (lastSep >= 0)
        {
            leaf = leaf[(lastSep + 1)..];
        }

        var invalidChars = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(leaf.Length);
        foreach (var ch in leaf)
        {
            if (char.IsControl(ch) || Array.IndexOf(invalidChars, ch) >= 0)
            {
                builder.Append('_');
            }
            else
            {
                builder.Append(ch);
            }
        }

        var sanitized = builder.ToString().Trim().TrimEnd('.');
        if (string.IsNullOrEmpty(sanitized) || sanitized is "." or "..")
        {
            return "shared-file.bin";
        }

        var stem = Path.GetFileNameWithoutExtension(sanitized);
        if (IsWindowsReservedDeviceName(stem))
        {
            sanitized = "_" + sanitized;
        }

        if (sanitized.Length > 140)
        {
            var ext = Path.GetExtension(sanitized);
            if (ext.Length > 20)
            {
                ext = ext[..20];
            }
            var maxStemLen = Math.Max(1, 140 - ext.Length);
            var trimmedStem = Path.GetFileNameWithoutExtension(sanitized);
            if (trimmedStem.Length > maxStemLen)
            {
                trimmedStem = trimmedStem[..maxStemLen].TrimEnd('.');
            }
            sanitized = (string.IsNullOrEmpty(trimmedStem) ? "file" : trimmedStem) + ext;
        }

        return sanitized;
    }

    public static string InferMimeType(string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".heic" => "image/heic",
            ".mp4" => "video/mp4",
            ".mkv" => "video/x-matroska",
            ".mov" => "video/quicktime",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".m4a" => "audio/mp4",
            ".pdf" => "application/pdf",
            ".txt" or ".log" => "text/plain",
            ".json" => "application/json",
            ".zip" => "application/zip",
            ".apk" => "application/vnd.android.package-archive",
            _ => "application/octet-stream"
        };
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        if (bytes < 1024L * 1024L * 1024L) return $"{bytes / (1024.0 * 1024.0):0.#} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):0.##} GB";
    }

    private static bool IsWindowsReservedDeviceName(string stem)
    {
        if (string.IsNullOrEmpty(stem))
        {
            return false;
        }

        return stem.ToUpperInvariant() switch
        {
            "CON" or "PRN" or "AUX" or "NUL" or
            "COM1" or "COM2" or "COM3" or "COM4" or "COM5" or "COM6" or "COM7" or "COM8" or "COM9" or
            "LPT1" or "LPT2" or "LPT3" or "LPT4" or "LPT5" or "LPT6" or "LPT7" or "LPT8" or "LPT9" => true,
            _ => false
        };
    }
}

internal sealed record ShareTransferProgress(
    string Direction,
    string FileName,
    long BytesTransferred,
    long TotalBytes,
    bool IsComplete);

internal sealed class ReceivedShareItem
{
    public ReceivedShareItem(string fileName, string fullPath, long sizeBytes, DateTimeOffset receivedAt)
    {
        FileName = fileName;
        FullPath = fullPath;
        SizeBytes = sizeBytes;
        ReceivedAt = receivedAt;
    }

    public string FileName { get; }
    public string FullPath { get; }
    public long SizeBytes { get; }
    public DateTimeOffset ReceivedAt { get; }
    public string Subtitle => $"{ShareProtocol.FormatBytes(SizeBytes)} • {ReceivedAt.ToLocalTime():HH:mm}";
}

internal sealed class ClipboardSyncGuard
{
    private readonly object syncLock = new();
    private string lastRemoteApplied = string.Empty;
    private DateTimeOffset lastRemoteAppliedUtc = DateTimeOffset.MinValue;
    private string lastSentLocal = string.Empty;
    private DateTimeOffset lastSentLocalUtc = DateTimeOffset.MinValue;

    public bool ShouldSuppressLocalChange(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return true;
        }

        if (Encoding.UTF8.GetByteCount(text) > ShareProtocol.MaxClipboardUtf8Bytes)
        {
            return true;
        }

        var now = DateTimeOffset.UtcNow;
        lock (syncLock)
        {
            if (string.Equals(text, lastRemoteApplied, StringComparison.Ordinal) &&
                (now - lastRemoteAppliedUtc) < TimeSpan.FromSeconds(3))
            {
                return true;
            }

            if (string.Equals(text, lastSentLocal, StringComparison.Ordinal) &&
                (now - lastSentLocalUtc) < TimeSpan.FromMilliseconds(900))
            {
                return true;
            }

            lastSentLocal = text;
            lastSentLocalUtc = now;
            return false;
        }
    }

    public void RecordRemoteApplied(string text)
    {
        lock (syncLock)
        {
            lastRemoteApplied = text;
            lastRemoteAppliedUtc = DateTimeOffset.UtcNow;
        }
    }
}

/// <summary>
/// Handles chunked file streaming and reassembly plus clipboard frame parsing for USB and Wi-Fi sessions.
/// </summary>
internal sealed class ShareTransferCoordinator
{
    private const int MaxConcurrentIncomingTransfers = 16;

    private sealed class IncomingTransferState
    {
        public IncomingTransferState(
            int transferId,
            string fileName,
            long expectedSize,
            string tempPath,
            FileStream stream)
        {
            TransferId = transferId;
            FileName = fileName;
            ExpectedSize = expectedSize;
            TempPath = tempPath;
            Stream = stream;
        }

        public int TransferId { get; }
        public string FileName { get; }
        public long ExpectedSize { get; }
        public string TempPath { get; }
        public FileStream Stream { get; }
        public long ReceivedBytes { get; set; }
    }

    private readonly ConcurrentDictionary<int, IncomingTransferState> incomingTransfers = new();
    private readonly object fileFinalizeLock = new();
    private readonly Channel<Action> incomingQueue = Channel.CreateUnbounded<Action>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private int nextTransferId = 100;

    public ShareTransferCoordinator()
    {
        _ = Task.Run(ProcessIncomingQueueAsync);
    }

    public void EnqueueIncomingFrame(
        byte frameType,
        byte[]? payload,
        Action<string>? onClipboard,
        Action<ShareTransferProgress>? onProgress,
        Action<ReceivedShareItem>? onFileReceived,
        Action<string>? onShareError)
    {
        incomingQueue.Writer.TryWrite(() =>
            HandleIncomingFrame(frameType, payload, onClipboard, onProgress, onFileReceived, onShareError));
    }

    private async Task ProcessIncomingQueueAsync()
    {
        await foreach (var work in incomingQueue.Reader.ReadAllAsync())
        {
            try
            {
                work();
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine($"Share incoming queue error: {exception.Message}");
            }
        }
    }

    public static string GetDownloadsDirectory()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(userProfile, "Downloads", "AShare");
    }

    public async Task SendFilesAsync(
        IReadOnlyList<string> filePaths,
        Func<byte, byte[], CancellationToken, Task> sendFrameAsync,
        Action<ShareTransferProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        foreach (var path in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path) || Directory.Exists(path) || !File.Exists(path))
            {
                continue;
            }

            var fileInfo = new FileInfo(path);
            var safeName = ShareProtocol.SanitizeFileName(fileInfo.Name);
            var mime = ShareProtocol.InferMimeType(safeName);
            var transferId = Interlocked.Increment(ref nextTransferId);
            var totalBytes = fileInfo.Length;

            await sendFrameAsync(
                ShareProtocol.FrameTypeFileStart,
                BuildFileStartPayload(transferId, totalBytes, safeName, mime),
                cancellationToken);
            onProgress?.Invoke(new ShareTransferProgress("Sending", safeName, 0, totalBytes, false));

            byte endStatus = 0;
            try
            {
                await using var fileStream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite,
                    ShareProtocol.FileChunkSize,
                    useAsync: true);

                var buffer = new byte[4 + ShareProtocol.FileChunkSize];
                BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(0, 4), transferId);
                long sentBytes = 0;

                while (true)
                {
                    var read = await fileStream.ReadAsync(
                        buffer.AsMemory(4, ShareProtocol.FileChunkSize),
                        cancellationToken);
                    if (read <= 0)
                    {
                        break;
                    }

                    var chunkPayload = new byte[4 + read];
                    Buffer.BlockCopy(buffer, 0, chunkPayload, 0, 4 + read);
                    await sendFrameAsync(ShareProtocol.FrameTypeFileChunk, chunkPayload, cancellationToken);
                    sentBytes += read;
                    onProgress?.Invoke(new ShareTransferProgress("Sending", safeName, sentBytes, totalBytes, false));
                }

                onProgress?.Invoke(new ShareTransferProgress("Sent", safeName, sentBytes, totalBytes, true));
            }
            catch
            {
                endStatus = 1;
                throw;
            }
            finally
            {
                if (endStatus != 0)
                {
                    try
                    {
                        await sendFrameAsync(
                            ShareProtocol.FrameTypeFileEnd,
                            BuildFileEndPayload(transferId, endStatus),
                            CancellationToken.None);
                    }
                    catch
                    {
                        // Socket may already be closed.
                    }
                }
                else
                {
                    await sendFrameAsync(
                        ShareProtocol.FrameTypeFileEnd,
                        BuildFileEndPayload(transferId, 0),
                        cancellationToken);
                }
            }
        }
    }

    public void HandleIncomingFrame(
        byte frameType,
        byte[]? payload,
        Action<string>? onClipboard,
        Action<ShareTransferProgress>? onProgress,
        Action<ReceivedShareItem>? onFileReceived,
        Action<string>? onShareError)
    {
        switch (frameType)
        {
            case ShareProtocol.FrameTypeClipboardText:
                if (payload is null || payload.Length > ShareProtocol.MaxClipboardUtf8Bytes)
                {
                    onShareError?.Invoke("Ignored a clipboard item larger than 1 MB.");
                    return;
                }

                onClipboard?.Invoke(Encoding.UTF8.GetString(payload));
                break;

            case ShareProtocol.FrameTypeFileStart:
                HandleFileStart(payload, onProgress, onShareError);
                break;

            case ShareProtocol.FrameTypeFileChunk:
                HandleFileChunk(payload, onProgress, onShareError);
                break;

            case ShareProtocol.FrameTypeFileEnd:
                HandleFileEnd(payload, onProgress, onFileReceived, onShareError);
                break;
        }
    }

    public void AbortAllIncoming()
    {
        foreach (var kvp in incomingTransfers.ToArray())
        {
            if (incomingTransfers.TryRemove(kvp.Key, out var state))
            {
                CleanupIncomingState(state);
            }
        }
    }

    private void HandleFileStart(
        byte[]? payload,
        Action<ShareTransferProgress>? onProgress,
        Action<string>? onShareError)
    {
        if (payload is null || payload.Length < 16 || payload.Length > ShareProtocol.MaxFileStartPayloadBytes)
        {
            onShareError?.Invoke("Ignored an invalid incoming file header.");
            return;
        }

        if (incomingTransfers.Count >= MaxConcurrentIncomingTransfers)
        {
            onShareError?.Invoke("Too many simultaneous incoming files.");
            return;
        }

        var span = payload.AsSpan();
        var transferId = BinaryPrimitives.ReadInt32BigEndian(span[..4]);
        var fileSize = BinaryPrimitives.ReadInt64BigEndian(span.Slice(4, 8));
        var nameLen = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(12, 2));
        if (fileSize < 0 || 14 + nameLen + 2 > payload.Length)
        {
            onShareError?.Invoke("Ignored a malformed incoming file header.");
            return;
        }

        var rawName = Encoding.UTF8.GetString(span.Slice(14, nameLen));
        var mimeLen = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(14 + nameLen, 2));
        if (14 + nameLen + 2 + mimeLen > payload.Length)
        {
            onShareError?.Invoke("Ignored a malformed incoming file metadata block.");
            return;
        }

        var safeName = ShareProtocol.SanitizeFileName(rawName);
        var downloadsDir = Path.GetFullPath(GetDownloadsDirectory());
        var tempDir = Path.GetFullPath(Path.Combine(downloadsDir, ".tmp"));
        Directory.CreateDirectory(tempDir);

        var tempPath = Path.GetFullPath(Path.Combine(
            tempDir,
            $"{safeName}.{transferId}.{Guid.NewGuid():N}.part"));
        if (!tempPath.StartsWith(tempDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            onShareError?.Invoke("Blocked an unsafe incoming file path.");
            return;
        }

        FileStream stream;
        try
        {
            stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, ShareProtocol.FileChunkSize);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            onShareError?.Invoke($"Could not prepare file {safeName}: {exception.Message}");
            return;
        }

        var state = new IncomingTransferState(transferId, safeName, fileSize, tempPath, stream);
        if (!incomingTransfers.TryAdd(transferId, state))
        {
            CleanupIncomingState(state);
            return;
        }

        onProgress?.Invoke(new ShareTransferProgress("Receiving", safeName, 0, fileSize, false));
    }

    private void HandleFileChunk(
        byte[]? payload,
        Action<ShareTransferProgress>? onProgress,
        Action<string>? onShareError)
    {
        if (payload is null || payload.Length < 4 || payload.Length > ShareProtocol.MaxFileChunkPayloadBytes)
        {
            onShareError?.Invoke("Received an invalid file chunk size.");
            return;
        }

        var transferId = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(0, 4));
        if (!incomingTransfers.TryGetValue(transferId, out var state))
        {
            return;
        }

        var dataLen = payload.Length - 4;
        if (dataLen > 0)
        {
            if (state.ReceivedBytes + dataLen > state.ExpectedSize)
            {
                if (incomingTransfers.TryRemove(transferId, out _))
                {
                    CleanupIncomingState(state);
                }
                onShareError?.Invoke($"Cancelled {state.FileName}: received more bytes than declared.");
                return;
            }

            try
            {
                state.Stream.Write(payload, 4, dataLen);
                state.ReceivedBytes += dataLen;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (incomingTransfers.TryRemove(transferId, out _))
                {
                    CleanupIncomingState(state);
                }
                onShareError?.Invoke($"Could not write {state.FileName}: {exception.Message}");
                return;
            }
        }

        onProgress?.Invoke(new ShareTransferProgress(
            "Receiving",
            state.FileName,
            state.ReceivedBytes,
            state.ExpectedSize,
            false));
    }

    private void HandleFileEnd(
        byte[]? payload,
        Action<ShareTransferProgress>? onProgress,
        Action<ReceivedShareItem>? onFileReceived,
        Action<string>? onShareError)
    {
        if (payload is null || payload.Length < 5)
        {
            return;
        }

        var transferId = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(0, 4));
        var status = payload[4];
        if (!incomingTransfers.TryRemove(transferId, out var state))
        {
            return;
        }

        if (status != 0)
        {
            CleanupIncomingState(state);
            onShareError?.Invoke($"Transfer cancelled for {state.FileName}.");
            return;
        }

        try
        {
            state.Stream.Flush();
            state.Stream.Dispose();

            var downloadsDir = Path.GetFullPath(GetDownloadsDirectory());
            Directory.CreateDirectory(downloadsDir);

            string destinationPath;
            lock (fileFinalizeLock)
            {
                destinationPath = AllocateUniquePath(downloadsDir, state.FileName);
                File.Move(state.TempPath, destinationPath);
            }

            var finalName = Path.GetFileName(destinationPath);
            onProgress?.Invoke(new ShareTransferProgress(
                "Received",
                finalName,
                state.ReceivedBytes,
                state.ExpectedSize,
                true));
            onFileReceived?.Invoke(new ReceivedShareItem(
                finalName,
                destinationPath,
                state.ReceivedBytes,
                DateTimeOffset.UtcNow));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            CleanupIncomingState(state);
            onShareError?.Invoke($"Could not save {state.FileName}: {exception.Message}");
        }
    }

    private static string AllocateUniquePath(string directory, string fileName)
    {
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        var candidate = Path.GetFullPath(Path.Combine(directory, fileName));
        for (var suffix = 1; File.Exists(candidate); suffix++)
        {
            candidate = Path.GetFullPath(Path.Combine(directory, $"{baseName} ({suffix}){ext}"));
        }
        return candidate;
    }

    private static void CleanupIncomingState(IncomingTransferState state)
    {
        try
        {
            state.Stream.Dispose();
        }
        catch
        {
            // Ignore stream dispose failure.
        }

        try
        {
            if (File.Exists(state.TempPath))
            {
                File.Delete(state.TempPath);
            }
        }
        catch
        {
            // Ignore temp cleanup failure.
        }
    }

    private static byte[] BuildFileStartPayload(int transferId, long fileSize, string fileName, string mimeType)
    {
        var nameBytes = Encoding.UTF8.GetBytes(fileName);
        var mimeBytes = Encoding.UTF8.GetBytes(mimeType);
        if (14 + nameBytes.Length + 2 + mimeBytes.Length > ShareProtocol.MaxFileStartPayloadBytes)
        {
            throw new InvalidOperationException("Filename metadata exceeds maximum allowed size.");
        }

        var payload = new byte[14 + nameBytes.Length + 2 + mimeBytes.Length];
        var span = payload.AsSpan();
        BinaryPrimitives.WriteInt32BigEndian(span[..4], transferId);
        BinaryPrimitives.WriteInt64BigEndian(span.Slice(4, 8), fileSize);
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(12, 2), (ushort)nameBytes.Length);
        nameBytes.CopyTo(span.Slice(14, nameBytes.Length));
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(14 + nameBytes.Length, 2), (ushort)mimeBytes.Length);
        mimeBytes.CopyTo(span.Slice(14 + nameBytes.Length + 2, mimeBytes.Length));
        return payload;
    }

    private static byte[] BuildFileEndPayload(int transferId, byte status)
    {
        var payload = new byte[5];
        BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(0, 4), transferId);
        payload[4] = status;
        return payload;
    }

    public static async Task AdbPushFilesAsync(
        string serial,
        IReadOnlyList<string> filePaths,
        Action<ShareTransferProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            throw new InvalidOperationException("No connected phone was found.");
        }

        await AdbClient.RunAdbAsync("-s", serial, "shell", "mkdir", "-p", "/sdcard/Download/AShare");
        foreach (var path in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path) || Directory.Exists(path) || !File.Exists(path))
            {
                continue;
            }

            var info = new FileInfo(path);
            var safeName = ShareProtocol.SanitizeFileName(info.Name);
            var remotePath = $"/sdcard/Download/AShare/{safeName}";
            onProgress?.Invoke(new ShareTransferProgress("Sending", safeName, 0, info.Length, false));

            await AdbClient.RunAdbAsync(TimeSpan.FromMinutes(10), "-s", serial, "push", path, remotePath);
            try
            {
                await AdbClient.RunAdbAsync(
                    "-s",
                    serial,
                    "shell",
                    "am",
                    "broadcast",
                    "-a",
                    "android.intent.action.MEDIA_SCANNER_SCAN_FILE",
                    "-d",
                    $"file:///sdcard/Download/AShare/{Uri.EscapeDataString(safeName)}");
            }
            catch
            {
                // Ignore non-fatal media scan failure.
            }

            onProgress?.Invoke(new ShareTransferProgress("Sent", safeName, info.Length, info.Length, true));
        }
    }
}

/// <summary>
/// Accepts reverse-forwarded ADB Share connections (port 39084) from Android Share sheet / picker during Control Phone or Music Share.
/// </summary>
internal sealed class ReverseShareReceiver
{
    public const int AndroidReversePort = 39084;
    private const string Hello = "HELLO ASHARE/1";
    private const string Connected = "CONNECTED ASHARE/1";

    private readonly SemaphoreSlim lifecycleLock = new(1, 1);
    private readonly ShareTransferCoordinator coordinator = new();
    private TcpListener? listener;
    private CancellationTokenSource? cts;
    private string? activeSerial;

    public event Action<string>? ClipboardTextReceived;
    public event Action<ShareTransferProgress>? FileTransferProgress;
    public event Action<ReceivedShareItem>? FileReceived;
    public event Action<string>? ShareError;

    public async Task StartAsync(string serial)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return;
        }

        await lifecycleLock.WaitAsync();
        try
        {
            await StopCoreAsync();

            var tcp = new TcpListener(IPAddress.Loopback, 0);
            tcp.Start();
            var localPort = ((IPEndPoint)tcp.LocalEndpoint).Port;

            try
            {
                await AdbClient.RunAdbAsync("-s", serial, "reverse", $"tcp:{AndroidReversePort}", $"tcp:{localPort}");
            }
            catch
            {
                tcp.Stop();
                throw;
            }

            listener = tcp;
            activeSerial = serial;
            cts = new CancellationTokenSource();
            _ = AcceptLoopAsync(tcp, cts.Token);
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
            await StopCoreAsync();
        }
        finally
        {
            lifecycleLock.Release();
        }
    }

    private async Task StopCoreAsync()
    {
        coordinator.AbortAllIncoming();
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        try { listener?.Stop(); } catch (SocketException) { }
        listener = null;
        cts?.Dispose();
        cts = null;

        var serial = activeSerial;
        activeSerial = null;
        if (!string.IsNullOrWhiteSpace(serial))
        {
            try
            {
                await AdbClient.RunAdbAsync("-s", serial, "reverse", "--remove", $"tcp:{AndroidReversePort}");
            }
            catch
            {
                // Device may already be disconnected.
            }
        }
    }

    private async Task AcceptLoopAsync(TcpListener tcp, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await tcp.AcceptTcpClientAsync(token);
                client.NoDelay = true;
                _ = HandleClientAsync(client, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) { }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        handshakeTimeout.CancelAfter(TimeSpan.FromSeconds(10));
        using (client)
        await using (var stream = client.GetStream())
        {
            try
            {
                var line = await ReadLineUtf8Async(stream, handshakeTimeout.Token);
                if (line != Hello)
                {
                    return;
                }

                var reply = Encoding.UTF8.GetBytes($"{Hello}\n{Connected}\n");
                await stream.WriteAsync(reply, handshakeTimeout.Token);
                await stream.FlushAsync(handshakeTimeout.Token);

                var header = new byte[5];
                while (!token.IsCancellationRequested)
                {
                    await stream.ReadExactlyAsync(header, token);
                    var frameType = header[0];
                    var payloadLength = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1, 4));
                    if (payloadLength < 0 || payloadLength > 16 * 1024 * 1024)
                    {
                        return;
                    }

                    byte[]? payload = null;
                    if (payloadLength > 0)
                    {
                        payload = new byte[payloadLength];
                        await stream.ReadExactlyAsync(payload, token);
                    }

                    if (frameType == 0x03) // PING
                    {
                        var pong = new byte[] { 0x04, 0, 0, 0, 0 };
                        await stream.WriteAsync(pong, token);
                        await stream.FlushAsync(token);
                    }
                    else if (ShareProtocol.IsShareFrame(frameType))
                    {
                        coordinator.EnqueueIncomingFrame(
                            frameType,
                            payload,
                            text => ClipboardTextReceived?.Invoke(text),
                            progress => FileTransferProgress?.Invoke(progress),
                            item => FileReceived?.Invoke(item),
                            err => ShareError?.Invoke(err));
                    }
                    else if (frameType == 0x05) // DISCONNECT
                    {
                        return;
                    }
                }
            }
            catch (EndOfStreamException) { }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (SocketException) { }
        }
    }

    private static async Task<string?> ReadLineUtf8Async(Stream stream, CancellationToken token)
    {
        var bytes = new List<byte>(64);
        var single = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(single, token);
            if (read == 0)
            {
                return bytes.Count == 0 ? null : Encoding.UTF8.GetString(bytes.ToArray());
            }
            if (single[0] == (byte)'\n') break;
            if (single[0] != (byte)'\r')
            {
                if (bytes.Count >= 4096) throw new IOException("Handshake line too long.");
                bytes.Add(single[0]);
            }
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}
