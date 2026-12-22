using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AShare.Windows;

internal sealed class VirtualDisplayDriverInstaller
{
    private const string Version = "26.12.3";
    private const string ReleaseApi = "https://api.github.com/repos/VirtualDrivers/Virtual-Display-Driver/releases/tags/26.12.3";

    public async Task<int> GetInstalledDeviceCountAsync()
    {
        var startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("/enum-devices");
        startInfo.ArgumentList.Add("/deviceid");
        startInfo.ArgumentList.Add("Root\\MttVDD");

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Windows could not check for the display driver.");
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await outputTask;
        var error = await errorTask;
        if (process.ExitCode != 0)
        {
            throw new IOException($"Windows could not check for the display driver: {error.Trim()}");
        }

        return Regex.Matches(output, @"(?im)^\s*Instance ID:\s*ROOT\\DISPLAY\\").Count;
    }

    public async Task RestartDeviceIfNeededAsync(bool isAdministrator)
    {
        var pnputil = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
        var enumInfo = new ProcessStartInfo(pnputil)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        enumInfo.ArgumentList.Add("/enum-devices");
        enumInfo.ArgumentList.Add("/deviceid");
        enumInfo.ArgumentList.Add("Root\\MttVDD");

        var instanceIds = new List<string>();
        using (var enumProc = Process.Start(enumInfo))
        {
            if (enumProc is not null)
            {
                var enumOut = await enumProc.StandardOutput.ReadToEndAsync();
                await enumProc.WaitForExitAsync();
                foreach (Match match in Regex.Matches(enumOut, @"(?im)^\s*Instance ID:\s*(ROOT\\DISPLAY\\\S+)"))
                {
                    instanceIds.Add(match.Groups[1].Value.Trim());
                }
            }
        }
        if (instanceIds.Count == 0)
        {
            instanceIds.Add("ROOT\\DISPLAY\\0000");
        }

        foreach (var instanceId in instanceIds)
        {
            var startInfo = new ProcessStartInfo(pnputil)
            {
                UseShellExecute = !isAdministrator,
                CreateNoWindow = isAdministrator,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            if (!isAdministrator)
            {
                startInfo.Verb = "runas";
            }

            startInfo.ArgumentList.Add("/restart-device");
            startInfo.ArgumentList.Add(instanceId);

            try
            {
                using var process = Process.Start(startInfo);
                if (process is not null)
                {
                    await process.WaitForExitAsync();
                }
            }
            catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
            {
                throw new OperationCanceledException("Administrator approval was cancelled.", exception);
            }
        }
    }

    public async Task<bool> IsInstalledAsync()
    {
        return await GetInstalledDeviceCountAsync() > 0;
    }

    public async Task InstallAsync(Action<string> reportProgress)
    {
        if (await IsInstalledAsync())
        {
            reportProgress("Display driver is already installed. Skipping setup.");
            return;
        }

        if (Environment.Is64BitOperatingSystem is false || RuntimeInformation.OSArchitecture != Architecture.X64)
        {
            throw new PlatformNotSupportedException("AShare driver setup currently supports x64 Windows only.");
        }

        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AShare/0.1");
        reportProgress("Checking signed driver release…");
        using var releaseResponse = await client.GetAsync(ReleaseApi);
        releaseResponse.EnsureSuccessStatusCode();
        using var release = JsonDocument.Parse(await releaseResponse.Content.ReadAsStreamAsync());

        var expectedName = "VirtualDisplayDriver-x64.Driver.Only.zip";
        var asset = release.RootElement.GetProperty("assets").EnumerateArray()
            .FirstOrDefault(item => item.GetProperty("name").GetString() == expectedName);
        if (asset.ValueKind == JsonValueKind.Undefined)
        {
            throw new InvalidDataException($"Release {Version} has no x64 driver package.");
        }

        var digest = asset.GetProperty("digest").GetString();
        if (digest is null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("GitHub did not provide a SHA-256 digest for the signed driver package.");
        }

        var downloadUrl = asset.GetProperty("browser_download_url").GetString();
        if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Host != "github.com")
        {
            throw new InvalidDataException("The driver release returned an invalid download address.");
        }

        var installRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AShare", "drivers", Version);
        Directory.CreateDirectory(installRoot);

        var packageDirectory = Path.Combine(installRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(packageDirectory);
        try
        {
            var archivePath = Path.Combine(packageDirectory, expectedName);
            reportProgress("Downloading signed driver: 0%…");
            using var downloadResponse = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
            downloadResponse.EnsureSuccessStatusCode();
            var contentLength = downloadResponse.Content.Headers.ContentLength;
            await using var source = await downloadResponse.Content.ReadAsStreamAsync();
            string actualDigest;
            {
                await using var destination = new FileStream(archivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                long totalRead = 0;
                int bytesRead;
                while ((bytesRead = await source.ReadAsync(buffer)) != 0)
                {
                    await destination.WriteAsync(buffer.AsMemory(0, bytesRead));
                    hash.AppendData(buffer, 0, bytesRead);
                    totalRead += bytesRead;
                    reportProgress(contentLength is > 0
                        ? $"Downloading signed driver: {Math.Min(100, totalRead * 100 / contentLength.Value)}%…"
                        : $"Downloading signed driver: {totalRead / 1024} KB…");
                }
                await destination.FlushAsync();
                actualDigest = Convert.ToHexString(hash.GetHashAndReset());
            }
            if (!actualDigest.Equals(digest["sha256:".Length..], StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The downloaded driver package failed its SHA-256 check.");
            }

            reportProgress("Checking package and preparing driver…");
            ZipFile.ExtractToDirectory(archivePath, packageDirectory);
            var infPath = Directory.EnumerateFiles(packageDirectory, "MttVDD.inf", SearchOption.AllDirectories).SingleOrDefault();
            if (infPath is null)
            {
                throw new InvalidDataException("The signed driver package has no MttVDD.inf file.");
            }

            var scriptPath = Path.Combine(AppContext.BaseDirectory, "InstallVirtualDisplayDriver.ps1");
            if (!File.Exists(scriptPath))
            {
                throw new FileNotFoundException("AShare driver setup file is missing.", scriptPath);
            }

            var powerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            var startInfo = new ProcessStartInfo(powerShell)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-ExecutionPolicy");
            startInfo.ArgumentList.Add("Bypass");
            startInfo.ArgumentList.Add("-File");
            startInfo.ArgumentList.Add(scriptPath);
            startInfo.ArgumentList.Add("-InfPath");
            startInfo.ArgumentList.Add(infPath);
            var logPath = Path.Combine(packageDirectory, "setup.log");
            startInfo.ArgumentList.Add("-LogPath");
            startInfo.ArgumentList.Add(logPath);

            reportProgress("Installing driver. Approve Windows administrator prompt…");
            try
            {
                using var installer = Process.Start(startInfo)
                    ?? throw new InvalidOperationException("Windows could not start AShare driver setup.");
                await installer.WaitForExitAsync();
                if (installer.ExitCode != 0)
                {
                    var details = File.Exists(logPath) ? await File.ReadAllTextAsync(logPath) : "No setup log was created.";
                    throw new InvalidOperationException($"Windows driver setup failed with exit code {installer.ExitCode}. {details.Trim()}");
                }
            }
            catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
            {
                throw new OperationCanceledException("Administrator approval was cancelled.", exception);
            }
        }
        finally
        {
            try
            {
                if (Directory.Exists(packageDirectory))
                {
                    Directory.Delete(packageDirectory, recursive: true);
                }
            }
            catch
            {
                // Ignore temp cleanup failure if Explorer or AV still holds a file lock.
            }
        }
    }
}
