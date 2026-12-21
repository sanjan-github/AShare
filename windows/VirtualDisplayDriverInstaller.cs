using System.Diagnostics;
using System.IO.Compression;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace AShare.Windows;

internal sealed class VirtualDisplayDriverInstaller
{
    private const string Version = "26.12.3";
    private const string ReleaseApi = "https://api.github.com/repos/VirtualDrivers/Virtual-Display-Driver/releases/tags/26.12.3";

    public async Task InstallAsync()
    {
        if (Environment.Is64BitOperatingSystem is false || RuntimeInformation.OSArchitecture != Architecture.X64)
        {
            throw new PlatformNotSupportedException("AShare driver setup currently supports x64 Windows only.");
        }

        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AShare/0.1");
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
        var archivePath = Path.Combine(packageDirectory, expectedName);
        var archiveBytes = await client.GetByteArrayAsync(uri);
        var actualDigest = Convert.ToHexString(SHA256.HashData(archiveBytes));
        if (!actualDigest.Equals(digest["sha256:".Length..], StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The downloaded driver package failed its SHA-256 check.");
        }

        await File.WriteAllBytesAsync(archivePath, archiveBytes);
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

        var startInfo = new ProcessStartInfo("powershell.exe")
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

        using var installer = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Windows could not start AShare driver setup.");
        await installer.WaitForExitAsync();
        if (installer.ExitCode != 0)
        {
            throw new InvalidOperationException($"Windows driver setup failed with exit code {installer.ExitCode}.");
        }
    }
}
