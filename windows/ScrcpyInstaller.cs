using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace AShare.Windows;

/// <summary>
/// Downloads, verifies, and stages Genymobile/scrcpy v5.1 on demand for Control Phone mode.
/// </summary>
internal sealed class ScrcpyInstaller
{
    public const string Version = "v5.1";
    private const string DownloadUrl = "https://github.com/Genymobile/scrcpy/releases/download/v5.1/scrcpy-win64-v5.1.zip";
    private const string ExpectedSha256 = "c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4";

    private readonly SemaphoreSlim installLock = new(1, 1);

    private static string InstallRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AShare",
        "scrcpy");

    private static string TargetDirectory => Path.Combine(InstallRoot, Version);
    public static string ScrcpyExePath => Path.Combine(TargetDirectory, "scrcpy.exe");
    private static string ScrcpyServerPath => Path.Combine(TargetDirectory, "scrcpy-server");

    public bool IsInstalled() => File.Exists(ScrcpyExePath) && File.Exists(ScrcpyServerPath);

    public async Task<string> EnsureInstalledAsync(
        Action<string>? reportProgress = null,
        CancellationToken cancellationToken = default)
    {
        await installLock.WaitAsync(cancellationToken);
        try
        {
            if (IsInstalled())
            {
                return ScrcpyExePath;
            }

            if (!Environment.Is64BitOperatingSystem || RuntimeInformation.OSArchitecture != Architecture.X64)
            {
                throw new PlatformNotSupportedException("Control Phone mode currently supports x64 Windows only.");
            }

            if (!Uri.TryCreate(DownloadUrl, UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps ||
                uri.Host != "github.com")
            {
                throw new InvalidDataException("Invalid scrcpy download address.");
            }

            Directory.CreateDirectory(InstallRoot);
            var stagingDir = Path.Combine(InstallRoot, $".staging-{Guid.NewGuid():N}");
            Directory.CreateDirectory(stagingDir);

            try
            {
                var archivePath = Path.Combine(stagingDir, "scrcpy-win64-v5.1.zip");
                using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
                client.DefaultRequestHeaders.UserAgent.ParseAdd("AShare/0.1");

                reportProgress?.Invoke($"Downloading phone control tool (scrcpy {Version}): 0%…");
                HttpResponseMessage response;
                try
                {
                    response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                    response.EnsureSuccessStatusCode();
                }
                catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
                {
                    throw new IOException(
                        "Could not download phone control tool (scrcpy v5.1). Check your internet connection and try again.",
                        exception);
                }

                string actualDigest;
                using (response)
                {
                    var contentLength = response.Content.Headers.ContentLength;
                    await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
                    await using var destination = new FileStream(archivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

                    var buffer = new byte[81920];
                    long totalRead = 0;
                    int bytesRead;
                    while ((bytesRead = await source.ReadAsync(buffer, cancellationToken)) != 0)
                    {
                        await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                        hash.AppendData(buffer, 0, bytesRead);
                        totalRead += bytesRead;
                        reportProgress?.Invoke(contentLength is > 0
                            ? $"Downloading phone control tool (scrcpy {Version}): {Math.Min(100, totalRead * 100 / contentLength.Value)}%…"
                            : $"Downloading phone control tool (scrcpy {Version}): {totalRead / 1024} KB…");
                    }

                    await destination.FlushAsync(cancellationToken);
                    actualDigest = Convert.ToHexString(hash.GetHashAndReset());
                }

                if (!actualDigest.Equals(ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(archivePath);
                    throw new InvalidDataException("The downloaded scrcpy package failed its SHA-256 integrity check.");
                }

                reportProgress?.Invoke("Setting up phone control tool…");
                var extractDir = Path.Combine(stagingDir, "extract");
                ZipFile.ExtractToDirectory(archivePath, extractDir);

                var foundExe = Directory.EnumerateFiles(extractDir, "scrcpy.exe", SearchOption.AllDirectories)
                    .SingleOrDefault()
                    ?? throw new FileNotFoundException("The scrcpy archive did not contain scrcpy.exe.");
                var payloadDir = Path.GetDirectoryName(foundExe)!;
                if (!File.Exists(Path.Combine(payloadDir, "scrcpy-server")))
                {
                    throw new FileNotFoundException("The scrcpy archive was missing scrcpy-server.");
                }

                if (Directory.Exists(TargetDirectory))
                {
                    Directory.Delete(TargetDirectory, recursive: true);
                }

                Directory.Move(payloadDir, TargetDirectory);
                if (!IsInstalled())
                {
                    throw new IOException("Phone control tool files could not be staged.");
                }

                return ScrcpyExePath;
            }
            finally
            {
                CleanupStagingDirectories();
            }
        }
        finally
        {
            installLock.Release();
        }
    }

    private static void CleanupStagingDirectories()
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(InstallRoot, ".staging-*"))
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch (IOException)
                {
                    // Ignore locked temp folder.
                }
            }
        }
        catch (IOException)
        {
            // Ignore cleanup errors.
        }
    }
}
