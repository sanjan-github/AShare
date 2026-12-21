using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AShare.Windows;

internal sealed class UsbPhoneConnection
{
    private const int DevicePort = 39081;
    private const string Hello = "HELLO ASHARE/1";
    private const string Connected = "CONNECTED ASHARE/1";
    private const string Ping = "PING";
    private const string Pong = "PONG";
    private readonly SemaphoreSlim connectionLock = new(1, 1);
    private TcpClient? client;
    private StreamReader? reader;
    private StreamWriter? writer;
    private CancellationTokenSource? monitorCancellation;
    private string? deviceSerial;
    private int hostPort;

    public event Action<string>? StatusChanged;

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
            var devices = await RunAdbAsync("devices", "-l");
            var serial = FindUsbDevice(devices);
            var port = GetAvailablePort();

            updateStatus("Opening the USB connection…");
            await RunAdbAsync("-s", serial, "forward", $"tcp:{port}", $"tcp:{DevicePort}");

            using var connectTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var newClient = new TcpClient { NoDelay = true };
            try
            {
                await newClient.ConnectAsync(IPAddress.Loopback, port, connectTimeout.Token);
                var stream = newClient.GetStream();
                var newReader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
                var newWriter = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true)
                {
                    NewLine = "\n",
                    AutoFlush = true
                };

                await newWriter.WriteLineAsync(Hello.AsMemory(), connectTimeout.Token);
                if (await newReader.ReadLineAsync(connectTimeout.Token) != Hello ||
                    await newReader.ReadLineAsync(connectTimeout.Token) != Connected)
                {
                    throw new IOException("The phone returned an invalid AShare handshake.");
                }

                client = newClient;
                reader = newReader;
                writer = newWriter;
                deviceSerial = serial;
                hostPort = port;
                monitorCancellation = new CancellationTokenSource();
                _ = MonitorConnectionAsync(newClient, newReader, newWriter, monitorCancellation.Token);
                updateStatus("Phone connected over USB.");
            }
            catch
            {
                newClient.Dispose();
                await TryRemoveForwardAsync(serial, port);
                throw;
            }
        }
        finally
        {
            connectionLock.Release();
        }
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

    private async Task MonitorConnectionAsync(
        TcpClient monitoredClient,
        StreamReader monitoredReader,
        StreamWriter monitoredWriter,
        CancellationToken cancellationToken)
    {
        string reason;
        try
        {
            while (true)
            {
                var message = await monitoredReader.ReadLineAsync(cancellationToken);
                if (message is null)
                {
                    throw new IOException("The phone closed the connection.");
                }

                if (message != Ping)
                {
                    throw new IOException("The phone sent an unexpected connection message.");
                }

                await monitoredWriter.WriteLineAsync(Pong.AsMemory(), cancellationToken);
            }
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

    private async Task DisconnectCoreAsync()
    {
        var serial = deviceSerial;
        var port = hostPort;
        monitorCancellation?.Cancel();
        client?.Dispose();
        client = null;
        reader?.Dispose();
        reader = null;
        writer?.Dispose();
        writer = null;
        monitorCancellation?.Dispose();
        monitorCancellation = null;
        deviceSerial = null;
        hostPort = 0;

        if (serial is not null && port != 0)
        {
            await TryRemoveForwardAsync(serial, port);
        }
    }

    private static string FindUsbDevice(string deviceOutput)
    {
        var rows = deviceOutput
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length >= 2)
            .Where(parts => !parts[0].Equals("List", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        var unauthorized = rows.Any(parts => parts[1] == "unauthorized");
        if (unauthorized)
        {
            throw new IOException("Unlock the phone and approve the USB debugging prompt.");
        }

        var devices = rows
            .Where(parts => parts[1] == "device")
            .Where(parts => !parts[0].StartsWith("emulator-", StringComparison.OrdinalIgnoreCase))
            .Where(parts => !parts[0].Contains(':'))
            .Select(parts => parts[0])
            .ToArray();

        return devices.Length switch
        {
            1 => devices[0],
            0 => throw new IOException("No authorized USB phone found. Connect the phone, enable USB debugging, and approve this computer."),
            _ => throw new IOException("More than one USB phone is connected. Disconnect extra phones and try again.")
        };
    }

    private static int GetAvailablePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<string> RunAdbAsync(params string[] arguments)
    {
        var adbPath = Path.Combine(AppContext.BaseDirectory, "tools", "platform-tools", "adb.exe");
        if (!File.Exists(adbPath))
        {
            throw new IOException("AShare could not find its bundled Android USB component.");
        }

        var startInfo = new ProcessStartInfo(adbPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new IOException("AShare could not start its Android USB component.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var standardOutput = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var standardError = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("Android USB detection timed out.");
        }

        var output = await standardOutput;
        var error = await standardError;
        if (process.ExitCode != 0)
        {
            var details = string.IsNullOrWhiteSpace(error) ? output.Trim() : error.Trim();
            throw new IOException(details.Length == 0
                ? "The Android USB command failed."
                : $"The Android USB command failed: {details}");
        }

        return output;
    }

    private static async Task TryRemoveForwardAsync(string serial, int port)
    {
        try
        {
            await RunAdbAsync("-s", serial, "forward", "--remove", $"tcp:{port}");
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            // A disconnected phone may prevent ADB from removing its old forward.
        }
    }
}
