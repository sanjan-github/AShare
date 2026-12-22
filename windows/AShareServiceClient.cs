using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;

namespace AShare.Windows;

internal sealed class AShareServiceClient
{
    private const string ServiceName = "AShareService";
    private const string ControlPipeName = "AShareControlPipe";
    private const string ExpectedServiceVersion = "2";

    public async Task<string?> TryQueryStatusAsync()
    {
        try
        {
            return await SendCommandAsync("STATUS", TimeSpan.FromSeconds(3));
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or OperationCanceledException)
        {
            return null;
        }
    }

    public async Task<bool> IsServiceCurrentAsync()
    {
        try
        {
            var reply = await SendCommandAsync("VERSION", TimeSpan.FromSeconds(2));
            return string.Equals(reply, ExpectedServiceVersion, StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or OperationCanceledException)
        {
            return false;
        }
    }

    public async Task EnsureScreenOnAsync()
    {
        var reply = await SendCommandAsync("ENSURE_ON", TimeSpan.FromSeconds(30));
        if (reply.StartsWith("ERR:", StringComparison.Ordinal))
        {
            throw new IOException(reply["ERR:".Length..]);
        }
    }

    public async Task SetScreenOffAsync()
    {
        var reply = await SendCommandAsync("SET_OFF", TimeSpan.FromSeconds(30));
        if (reply.StartsWith("ERR:", StringComparison.Ordinal))
        {
            throw new IOException(reply["ERR:".Length..]);
        }
    }

    public async Task RepairDriverAsync()
    {
        var reply = await SendCommandAsync("REPAIR", TimeSpan.FromSeconds(30));
        if (reply.StartsWith("ERR:", StringComparison.Ordinal))
        {
            throw new IOException(reply["ERR:".Length..]);
        }
    }

    public async Task InstallAndStartServiceAsync(Action<string> reportStatus)
    {
        var sourceDir = Path.Combine(AppContext.BaseDirectory, "service");
        var sourceExe = Path.Combine(sourceDir, "AShare.Service.exe");
        if (!File.Exists(sourceExe))
        {
            throw new FileNotFoundException("AShare background service files are missing.", sourceExe);
        }

        var targetDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "AShare",
            "Service");
        var targetExe = Path.Combine(targetDir, "AShare.Service.exe");

        var escapedSourceDir = sourceDir.Replace("'", "''");
        var escapedTargetDir = targetDir.Replace("'", "''");
        var escapedTargetExe = targetExe.Replace("'", "''");

        reportStatus("Finishing one-time Windows service setup…");
        var script =
            $"$ErrorActionPreference='Stop'; " +
            $"if (Get-Service -Name '{ServiceName}' -ErrorAction SilentlyContinue) {{ " +
            $"Stop-Service -Name '{ServiceName}' -Force -ErrorAction SilentlyContinue; " +
            $"for ($i=0; $i -lt 30; $i++) {{ if ((Get-Service -Name '{ServiceName}').Status -eq 'Stopped') {{ break }}; Start-Sleep -Milliseconds 200 }} }}; " +
            $"New-Item -ItemType Directory -Force -Path '{escapedTargetDir}' | Out-Null; " +
            $"Copy-Item -Path '{escapedSourceDir}\\*' -Destination '{escapedTargetDir}' -Recurse -Force; " +
            $"if (-not (Get-Service -Name '{ServiceName}' -ErrorAction SilentlyContinue)) {{ " +
            $"& sc.exe create '{ServiceName}' binPath= '\"{escapedTargetExe}\"' start= auto DisplayName= 'AShare Display Service' | Out-Null; " +
            $"if ($LASTEXITCODE -ne 0) {{ throw 'Could not register AShare background service.' }} }} else {{ " +
            $"& sc.exe config '{ServiceName}' binPath= '\"{escapedTargetExe}\"' start= auto | Out-Null; " +
            $"if ($LASTEXITCODE -ne 0) {{ throw 'Could not update AShare background service.' }} }}; " +
            $"Start-Service -Name '{ServiceName}'";

        var powerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var startInfo = new ProcessStartInfo(powerShell)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-EncodedCommand");
        startInfo.ArgumentList.Add(encoded);

        try
        {
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Windows could not start service setup.");
            await process.WaitForExitAsync();
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"Windows background service setup failed (exit code {process.ExitCode}).");
            }
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("Administrator approval was cancelled.", exception);
        }
    }

    private static async Task<string> SendCommandAsync(string command, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        await using var pipe = new NamedPipeClientStream(".", ControlPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(cts.Token);

        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, leaveOpen: true)
        {
            NewLine = "\n",
            AutoFlush = true
        };
        using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);

        await writer.WriteLineAsync(command.AsMemory(), cts.Token);
        return (await reader.ReadLineAsync(cts.Token))?.Trim() ?? string.Empty;
    }
}
