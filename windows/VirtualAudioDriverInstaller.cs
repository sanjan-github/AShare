using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AShare.Windows;

internal sealed class VirtualAudioDriverInstaller
{
    private const string Version = "25.7.14";
    private const string ReleaseApi = "https://api.github.com/repos/VirtualDrivers/Virtual-Audio-Driver/releases/tags/25.7.14";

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
        startInfo.ArgumentList.Add("ROOT\\VirtualAudioDriver");

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Windows could not check for the virtual audio driver.");
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await outputTask;
        var error = await errorTask;
        if (process.ExitCode != 0)
        {
            throw new IOException($"Windows could not check for the virtual audio driver: {error.Trim()}");
        }

        return Regex.Matches(output, @"(?im)^\s*Instance ID:\s*ROOT\\MEDIA\\").Count;
    }

    public async Task<bool> IsInstalledAsync() => await GetInstalledDeviceCountAsync() > 0;

    public async Task InstallAsync(Action<string> reportProgress)
    {
        if (await IsInstalledAsync())
        {
            reportProgress("Virtual audio driver is already installed.");
            return;
        }

        if (Environment.Is64BitOperatingSystem is false || RuntimeInformation.OSArchitecture != Architecture.X64)
        {
            throw new PlatformNotSupportedException("AShare audio driver setup currently supports x64 Windows only.");
        }

        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AShare/0.1");
        reportProgress("Checking signed virtual audio driver release…");
        using var releaseResponse = await client.GetAsync(ReleaseApi);
        releaseResponse.EnsureSuccessStatusCode();
        using var release = JsonDocument.Parse(await releaseResponse.Content.ReadAsStreamAsync());

        var expectedName = "Virtual.Audio.Driver.Signed.-.25.7.14.zip";
        var asset = release.RootElement.GetProperty("assets").EnumerateArray()
            .FirstOrDefault(item => item.GetProperty("name").GetString() == expectedName);
        if (asset.ValueKind == JsonValueKind.Undefined)
        {
            throw new InvalidDataException($"Release {Version} has no signed audio driver package.");
        }

        var digest = asset.GetProperty("digest").GetString();
        if (digest is null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("GitHub did not provide a SHA-256 digest for the audio driver package.");
        }

        var downloadUrl = asset.GetProperty("browser_download_url").GetString();
        if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Host != "github.com")
        {
            throw new InvalidDataException("The audio driver release returned an invalid download address.");
        }

        var installRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AShare", "audio-drivers", Version);
        Directory.CreateDirectory(installRoot);

        var packageDirectory = Path.Combine(installRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(packageDirectory);
        var archivePath = Path.Combine(packageDirectory, expectedName);
        reportProgress("Downloading virtual audio driver: 0%…");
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
                    ? $"Downloading virtual audio driver: {Math.Min(100, totalRead * 100 / contentLength.Value)}%…"
                    : $"Downloading virtual audio driver: {totalRead / 1024} KB…");
            }
            await destination.FlushAsync();
            actualDigest = Convert.ToHexString(hash.GetHashAndReset());
        }

        var expectedDigest = digest["sha256:".Length..].Trim();
        if (!actualDigest.Equals(expectedDigest, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The downloaded virtual audio driver did not match GitHub's SHA-256 digest.");
        }

        var extractDirectory = Path.Combine(packageDirectory, "files");
        ZipFile.ExtractToDirectory(archivePath, extractDirectory);
        var infPath = Directory.GetFiles(extractDirectory, "VirtualAudioDriver.inf", SearchOption.AllDirectories).FirstOrDefault()
            ?? throw new FileNotFoundException("The virtual audio driver INF file was missing.");

        var scriptPath = Path.Combine(AppContext.BaseDirectory, "InstallVirtualAudioDriver.ps1");
        if (!File.Exists(scriptPath))
        {
            throw new FileNotFoundException("AShare could not find its virtual audio setup script.", scriptPath);
        }

        var logPath = Path.Combine(packageDirectory, "setup.log");
        reportProgress("Waiting for Windows administrator approval…");
        var powerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var startInfo = new ProcessStartInfo(powerShell)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(scriptPath);
        startInfo.ArgumentList.Add("-InfPath");
        startInfo.ArgumentList.Add(infPath);
        startInfo.ArgumentList.Add("-LogPath");
        startInfo.ArgumentList.Add(logPath);

        try
        {
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Windows could not start audio driver setup.");
            await process.WaitForExitAsync();
            if (process.ExitCode != 0)
            {
                var logDetail = File.Exists(logPath) ? File.ReadAllText(logPath).Trim() : string.Empty;
                throw new InvalidOperationException(string.IsNullOrEmpty(logDetail)
                    ? $"Windows audio driver setup failed with exit code {process.ExitCode}."
                    : $"Windows audio driver setup failed with exit code {process.ExitCode}.\n{logDetail}");
            }
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("Administrator approval was cancelled.", exception);
        }
    }
}
