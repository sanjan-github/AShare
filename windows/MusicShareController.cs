using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace AShare.Windows;

internal enum MusicShareAudioSource
{
    LaptopOnly,
    PhoneAndLaptop
}

/// <summary>
/// Streams Android device audio to Windows speakers via headless scrcpy audio-only mode
/// and dispatches Android media/volume keyevents over ADB.
/// </summary>
internal sealed class MusicShareController
{
    public const int KeyCodeVolumeUp = 24;
    public const int KeyCodeVolumeDown = 25;
    public const int KeyCodeMediaPlayPause = 85;
    public const int KeyCodeMediaNext = 87;
    public const int KeyCodeMediaPrevious = 88;

    private readonly SemaphoreSlim lifecycleLock = new(1, 1);
    private Process? activeProcess;
    private bool stopRequested;

    public bool IsRunning => activeProcess is { HasExited: false };
    public string? ActiveSerial { get; private set; }
    public MusicShareAudioSource? ActiveSource { get; private set; }

    public event Action<string?>? SessionEnded;

    public async Task StartAsync(string scrcpyExePath, string serial, MusicShareAudioSource source)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            throw new ArgumentException("Select a phone before starting Music Share.", nameof(serial));
        }

        if (!File.Exists(scrcpyExePath))
        {
            throw new FileNotFoundException("Audio streaming tool (scrcpy.exe) was not found.", scrcpyExePath);
        }

        var adbPath = AdbClient.GetBundledAdbPath();

        await lifecycleLock.WaitAsync();
        try
        {
            if (activeProcess is { HasExited: false })
            {
                throw new InvalidOperationException("Music Share is already running.");
            }

            stopRequested = false;

            var startInfo = new ProcessStartInfo(scrcpyExePath)
            {
                WorkingDirectory = Path.GetDirectoryName(scrcpyExePath)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            startInfo.Environment["ADB"] = adbPath;

            startInfo.ArgumentList.Add("-s");
            startInfo.ArgumentList.Add(serial);
            startInfo.ArgumentList.Add("--no-video");
            startInfo.ArgumentList.Add("--no-window");
            startInfo.ArgumentList.Add("--require-audio");
            startInfo.ArgumentList.Add("--audio-buffer=50");
            if (source == MusicShareAudioSource.PhoneAndLaptop)
            {
                startInfo.ArgumentList.Add("--audio-source=playback");
                startInfo.ArgumentList.Add("--audio-dup");
            }
            else
            {
                startInfo.ArgumentList.Add("--audio-source=output");
            }

            var stdoutBuilder = new StringBuilder();
            var stderrBuilder = new StringBuilder();
            var outputLock = new object();

            var process = new Process
            {
                StartInfo = startInfo,
                EnableRaisingEvents = true
            };
            process.OutputDataReceived += (_, args) =>
            {
                if (args.Data is not null) lock (outputLock) stdoutBuilder.AppendLine(args.Data);
            };
            process.ErrorDataReceived += (_, args) =>
            {
                if (args.Data is not null) lock (outputLock) stderrBuilder.AppendLine(args.Data);
            };

            var startupSettled = false;
            var exitedHandled = 0;

            process.Exited += (_, _) =>
            {
                if (!startupSettled || Interlocked.Exchange(ref exitedHandled, 1) != 0)
                {
                    return;
                }

                var wasStopRequested = stopRequested;
                string stdoutText, stderrText;
                lock (outputLock)
                {
                    stdoutText = stdoutBuilder.ToString();
                    stderrText = stderrBuilder.ToString();
                }

                var exitCode = 0;
                try { exitCode = process.ExitCode; } catch (InvalidOperationException) { }

                CleanupProcessReferences(process);
                var message = !wasStopRequested && exitCode != 0
                    ? TranslateAudioError(stderrText, stdoutText, exitCode, source)
                    : null;
                SessionEnded?.Invoke(message);
            };

            if (!process.Start())
            {
                process.Dispose();
                throw new IOException("Windows could not start Music Share audio streaming.");
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            activeProcess = process;
            ActiveSerial = serial;
            ActiveSource = source;

            await Task.Delay(750);
            if (process.HasExited)
            {
                string stdoutText, stderrText;
                lock (outputLock)
                {
                    stdoutText = stdoutBuilder.ToString();
                    stderrText = stderrBuilder.ToString();
                }

                var exitCode = process.ExitCode;
                CleanupProcessReferences(process);
                if (exitCode != 0)
                {
                    throw new IOException(TranslateAudioError(stderrText, stdoutText, exitCode, source));
                }

                SessionEnded?.Invoke(null);
                return;
            }

            startupSettled = true;
            if (process.HasExited && Interlocked.Exchange(ref exitedHandled, 1) == 0)
            {
                var exitCode = process.ExitCode;
                CleanupProcessReferences(process);
                SessionEnded?.Invoke(exitCode != 0 && !stopRequested
                    ? TranslateAudioError(stderrBuilder.ToString(), stdoutBuilder.ToString(), exitCode, source)
                    : null);
            }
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
            stopRequested = true;
            var process = activeProcess;
            if (process is null)
            {
                ActiveSerial = null;
                ActiveSource = null;
                return;
            }

            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    using var cts = new CancellationTokenSource(1500);
                    try
                    {
                        await process.WaitForExitAsync(cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        // Process cleanup will finish asynchronously.
                    }
                }
            }
            catch (InvalidOperationException)
            {
                // Process already exited.
            }
            finally
            {
                CleanupProcessReferences(process);
            }
        }
        finally
        {
            lifecycleLock.Release();
        }
    }

    public static Task SendMediaKeyAsync(string serial, int androidKeyCode)
    {
        return AdbClient.RunAdbAsync(
            TimeSpan.FromSeconds(5),
            "-s", serial,
            "shell", "input", "keyevent", androidKeyCode.ToString(CultureInfo.InvariantCulture));
    }

    private static string TranslateAudioError(string stderr, string stdout, int exitCode, MusicShareAudioSource source)
    {
        var combined = $"{stderr}\n{stdout}";

        if (source == MusicShareAudioSource.PhoneAndLaptop &&
            (combined.Contains("AudioPlaybackCapture", StringComparison.OrdinalIgnoreCase) ||
             combined.Contains("audio-dup", StringComparison.OrdinalIgnoreCase) ||
             combined.Contains("API 33", StringComparison.OrdinalIgnoreCase) ||
             combined.Contains("Android 13", StringComparison.OrdinalIgnoreCase)))
        {
            return "Phone + Laptop audio requires Android 13 or newer. Try \"Laptop speakers only\" instead.";
        }

        if (combined.Contains("Audio capture", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("AudioRecord", StringComparison.OrdinalIgnoreCase))
        {
            return "Phone audio capture failed. Make sure no phone call or protected DRM app is blocking capture, or switch to \"Laptop speakers only\".";
        }

        return ScrcpyController.TranslateScrcpyError(stderr, stdout, exitCode);
    }

    private void CleanupProcessReferences(Process process)
    {
        if (ReferenceEquals(activeProcess, process))
        {
            activeProcess = null;
            ActiveSerial = null;
            ActiveSource = null;
        }

        try { process.Dispose(); } catch (InvalidOperationException) { }
    }
}
