using System.Diagnostics;
using System.IO;
using System.Text;

namespace AShare.Windows;

internal enum ScrcpyControlMode
{
    MirrorAndControl,
    MouseAndKeyboardOnly
}

/// <summary>
/// Manages launching, monitoring, and stopping scrcpy in Mirror + Control and Alt-capture Mouse &amp; Keyboard modes.
/// </summary>
internal sealed class ScrcpyController
{
    private readonly SemaphoreSlim lifecycleLock = new(1, 1);
    private Process? activeProcess;
    private bool stopRequested;

    public bool IsRunning => activeProcess is { HasExited: false };
    public ScrcpyControlMode? ActiveMode { get; private set; }
    public string? ActiveSerial { get; private set; }

    public event Action<string?>? SessionEnded;

    public async Task StartAsync(string scrcpyExePath, string serial, ScrcpyControlMode mode)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            throw new ArgumentException("Select a phone before starting Control Phone mode.", nameof(serial));
        }

        if (!File.Exists(scrcpyExePath))
        {
            throw new FileNotFoundException("Phone control tool (scrcpy.exe) was not found.", scrcpyExePath);
        }

        var adbPath = AdbClient.GetBundledAdbPath();

        await lifecycleLock.WaitAsync();
        try
        {
            if (activeProcess is { HasExited: false })
            {
                throw new InvalidOperationException("Phone control is already running.");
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
            if (mode == ScrcpyControlMode.MouseAndKeyboardOnly)
            {
                startInfo.ArgumentList.Add("--no-video");
                startInfo.ArgumentList.Add("--no-audio");
                startInfo.ArgumentList.Add("--mouse=uhid");
            }
            else
            {
                // SDK mouse with ++++:bhsn lets the Windows cursor cross seamlessly in and out of the window with no Alt lock.
                startInfo.ArgumentList.Add("--mouse=sdk");
                startInfo.ArgumentList.Add("--mouse-bind=++++:bhsn");
                startInfo.ArgumentList.Add("--push-target=/sdcard/Download/");
            }
            startInfo.ArgumentList.Add("--keyboard=uhid");
            startInfo.ArgumentList.Add("--window-title");
            startInfo.ArgumentList.Add("AShare — Control Phone");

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
                if (args.Data is not null)
                {
                    lock (outputLock)
                    {
                        if (stdoutBuilder.Length < 32768) stdoutBuilder.AppendLine(args.Data);
                    }
                }
            };
            process.ErrorDataReceived += (_, args) =>
            {
                if (args.Data is not null)
                {
                    lock (outputLock)
                    {
                        if (stderrBuilder.Length < 32768) stderrBuilder.AppendLine(args.Data);
                    }
                }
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
                string stdoutText;
                string stderrText;
                lock (outputLock)
                {
                    stdoutText = stdoutBuilder.ToString();
                    stderrText = stderrBuilder.ToString();
                }

                var exitCode = 0;
                try
                {
                    exitCode = process.ExitCode;
                }
                catch (InvalidOperationException)
                {
                    // Process already disposed.
                }

                CleanupProcessReferences(process);
                var message = !wasStopRequested && exitCode != 0
                    ? TranslateScrcpyError(stderrText, stdoutText, exitCode)
                    : null;
                SessionEnded?.Invoke(message);
            };

            if (!process.Start())
            {
                process.Dispose();
                throw new IOException("Windows could not start the phone control tool.");
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            activeProcess = process;
            ActiveMode = mode;
            ActiveSerial = serial;

            await Task.Delay(600);
            if (process.HasExited)
            {
                string stdoutText;
                string stderrText;
                lock (outputLock)
                {
                    stdoutText = stdoutBuilder.ToString();
                    stderrText = stderrBuilder.ToString();
                }

                var exitCode = process.ExitCode;
                CleanupProcessReferences(process);
                if (exitCode != 0)
                {
                    throw new IOException(TranslateScrcpyError(stderrText, stdoutText, exitCode));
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
                    ? TranslateScrcpyError(stderrBuilder.ToString(), stdoutBuilder.ToString(), exitCode)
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
                ActiveMode = null;
                ActiveSerial = null;
                return;
            }

            try
            {
                if (!process.HasExited)
                {
                    process.CloseMainWindow();
                    using var cts = new CancellationTokenSource(1500);
                    try
                    {
                        await process.WaitForExitAsync(cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        if (!process.HasExited)
                        {
                            process.Kill(entireProcessTree: true);
                            using var exitCts = new CancellationTokenSource(500);
                            try { await process.WaitForExitAsync(exitCts.Token); } catch { }
                        }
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

    public static string TranslateScrcpyError(string stderr, string stdout, int exitCode)
    {
        var combined = $"{stderr}\n{stdout}";

        if (combined.Contains("unauthorized", StringComparison.OrdinalIgnoreCase))
        {
            return "Unlock your phone and tap Allow on the \"Allow USB debugging?\" prompt.";
        }

        if (combined.Contains("offline", StringComparison.OrdinalIgnoreCase))
        {
            return "Phone connection is offline. Unplug and replug the USB cable, or toggle Wireless debugging off and on.";
        }

        if (combined.Contains("INJECT_EVENTS", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("SecurityException", StringComparison.OrdinalIgnoreCase))
        {
            return "Xiaomi / MIUI / HyperOS phones require an extra setting: open Developer options → turn on \"USB debugging (Security settings)\" (SIM card & Mi Account may be needed), then reboot your phone.";
        }

        if (combined.Contains("/dev/uhid", StringComparison.OrdinalIgnoreCase) &&
            (combined.Contains("Permission denied", StringComparison.OrdinalIgnoreCase) ||
             combined.Contains("EACCES", StringComparison.OrdinalIgnoreCase)))
        {
            return "This phone blocked UHID virtual mouse/keyboard access. On Xiaomi/HyperOS, enable \"USB debugging (Security settings)\" in Developer options and reboot; otherwise check Android USB debugging permissions.";
        }

        if (combined.Contains("Could not find any ADB device", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("no permissions", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("USB debugging", StringComparison.OrdinalIgnoreCase))
        {
            return "No authorized phone found. Connect a USB cable (File Transfer) or Wireless debugging, turn on USB debugging in Developer options, and approve this computer.";
        }

        var errorLine = combined
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase));

        return errorLine is not null
            ? $"Phone control stopped: {errorLine}"
            : $"Phone control stopped (exit code {exitCode}).";
    }

    private void CleanupProcessReferences(Process process)
    {
        if (ReferenceEquals(activeProcess, process))
        {
            activeProcess = null;
            ActiveMode = null;
            ActiveSerial = null;
        }

        try
        {
            process.Dispose();
        }
        catch (InvalidOperationException)
        {
            // Ignore double-dispose.
        }
    }
}
