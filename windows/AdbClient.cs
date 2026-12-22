using System.Diagnostics;
using System.IO;
using System.Net;

namespace AShare.Windows;

internal sealed record AdbDevice(string Serial, string State, string Model, bool IsWireless)
{
    public string DisplayName
    {
        get
        {
            var label = string.IsNullOrWhiteSpace(Model) ? Serial : $"{Model} ({Serial})";
            var transport = IsWireless ? "Wi-Fi" : "USB";
            return State == "device"
                ? $"{label} [{transport}]"
                : $"{label} [{transport} — {State}]";
        }
    }
}

/// <summary>
/// Shared bundled ADB runner and USB / Wireless debugging device helper.
/// </summary>
internal static class AdbClient
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan WirelessTimeout = TimeSpan.FromSeconds(20);

    public static string GetBundledAdbPath()
    {
        var adbPath = Path.Combine(AppContext.BaseDirectory, "tools", "platform-tools", "adb.exe");
        if (!File.Exists(adbPath))
        {
            throw new IOException("AShare could not find its bundled Android USB component.");
        }

        return adbPath;
    }

    public static Task<string> RunAdbAsync(params string[] arguments) =>
        RunAdbAsync(DefaultTimeout, arguments);

    public static async Task<string> RunAdbAsync(TimeSpan timeout, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(GetBundledAdbPath())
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
        using var cancellation = new CancellationTokenSource(timeout);
        var standardOutput = process.StandardOutput.ReadToEndAsync(cancellation.Token);
        var standardError = process.StandardError.ReadToEndAsync(cancellation.Token);

        try
        {
            await process.WaitForExitAsync(cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Process exited between timeout and Kill.
            }

            throw new TimeoutException("Android device detection timed out.");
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

    public static IReadOnlyList<AdbDevice> ParseDevices(string deviceOutput)
    {
        var devices = new List<AdbDevice>();
        var lines = deviceOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var parts = rawLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts[0].Equals("List", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var serial = parts[0];
            if (serial.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var state = parts[1];
            var isWireless = serial.Contains(':') || serial.Contains("._adb", StringComparison.OrdinalIgnoreCase);
            var model = string.Empty;
            for (var i = 2; i < parts.Length; i++)
            {
                if (parts[i].StartsWith("model:", StringComparison.Ordinal))
                {
                    model = parts[i]["model:".Length..].Replace('_', ' ');
                    break;
                }
            }

            devices.Add(new AdbDevice(serial, state, model, isWireless));
        }

        return devices;
    }

    public static async Task<IReadOnlyList<AdbDevice>> ListDevicesAsync()
    {
        var output = await RunAdbAsync("devices", "-l");
        return ParseDevices(output);
    }

    public static string FindSingleUsbDevice(string deviceOutput)
    {
        var devices = ParseDevices(deviceOutput)
            .Where(device => !device.IsWireless)
            .ToArray();

        if (devices.Any(device => device.State == "unauthorized"))
        {
            throw new IOException("Unlock the phone and approve the USB debugging prompt.");
        }

        var authorized = devices
            .Where(device => device.State == "device")
            .Select(device => device.Serial)
            .ToArray();

        return authorized.Length switch
        {
            1 => authorized[0],
            0 => throw new IOException("No authorized USB phone found. Connect the phone, enable USB debugging, and approve this computer."),
            _ => throw new IOException("More than one USB phone is connected. Disconnect extra phones and try again.")
        };
    }

    public static async Task<string> PairWirelessAsync(string endpoint, string pairingCode)
    {
        var normalizedEndpoint = ValidateEndpoint(endpoint, "pairing IP:port (from \"Pair device with pairing code\")");
        var code = pairingCode.Trim();
        if (code.Length != 6 || !code.All(char.IsAsciiDigit))
        {
            throw new ArgumentException("Enter the 6-digit pairing code shown on your phone's Wireless debugging popup.");
        }

        string output;
        try
        {
            output = await RunAdbAsync(WirelessTimeout, "pair", normalizedEndpoint, code);
        }
        catch (IOException exception)
        {
            throw new IOException(TranslateWirelessFailure(exception.Message, isPairing: true), exception);
        }

        if (ContainsWirelessFailure(output))
        {
            throw new IOException(TranslateWirelessFailure(output, isPairing: true));
        }

        return $"Paired with {normalizedEndpoint}. Now enter the IP:port from the main Wireless debugging screen and click Connect.";
    }

    public static async Task<string> ConnectWirelessAsync(string endpoint)
    {
        var normalizedEndpoint = ValidateEndpoint(endpoint, "IP:port (from the main Wireless debugging screen)");

        string output;
        try
        {
            output = await RunAdbAsync(WirelessTimeout, "connect", normalizedEndpoint);
        }
        catch (IOException exception)
        {
            throw new IOException(TranslateWirelessFailure(exception.Message, isPairing: false), exception);
        }

        if (ContainsWirelessFailure(output))
        {
            throw new IOException(TranslateWirelessFailure(output, isPairing: false));
        }

        return normalizedEndpoint;
    }

    private static string ValidateEndpoint(string rawEndpoint, string description)
    {
        var trimmed = rawEndpoint.Trim();
        var colonIndex = trimmed.LastIndexOf(':');
        if (colonIndex <= 0 || colonIndex >= trimmed.Length - 1)
        {
            throw new ArgumentException($"Enter a valid {description}, such as 192.168.1.42:37123.");
        }

        var host = trimmed[..colonIndex];
        var portText = trimmed[(colonIndex + 1)..];
        if (host.StartsWith('-') || host.Any(char.IsWhiteSpace) ||
            (!IPAddress.TryParse(host, out _) && Uri.CheckHostName(host) == UriHostNameType.Unknown))
        {
            throw new ArgumentException($"Enter a valid {description}, such as 192.168.1.42:37123.");
        }

        if (!int.TryParse(portText, out var port) || port is < 1 or > 65535)
        {
            throw new ArgumentException("Port must be a number between 1 and 65535.");
        }

        return $"{host}:{port}";
    }

    private static bool ContainsWirelessFailure(string output)
    {
        return output.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("cannot connect", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("unable to connect", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("refused", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("wrong password", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("protocol fault", StringComparison.OrdinalIgnoreCase);
    }

    private static string TranslateWirelessFailure(string rawMessage, bool isPairing)
    {
        if (rawMessage.Contains("wrong password", StringComparison.OrdinalIgnoreCase) ||
            rawMessage.Contains("protocol fault", StringComparison.OrdinalIgnoreCase))
        {
            return "Wireless pairing code was rejected or expired. Reopen \"Pair device with pairing code\" on your phone for a fresh IP:port and 6-digit code.";
        }

        if (isPairing)
        {
            return "Could not pair wirelessly. Make sure both devices are on the same trusted Wi-Fi and use the temporary IP:port shown inside \"Pair device with pairing code\".";
        }

        return "Could not connect wirelessly. Make sure Wireless debugging is still on and use the IP:port shown on the main Wireless debugging screen (not the pairing popup port).";
    }
}
