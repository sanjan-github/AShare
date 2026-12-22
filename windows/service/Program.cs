using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace AShare.Service;

internal static class Program
{
    private const string ServiceName = "AShareService";
    private const string ServiceVersion = "2";
    private const string ControlPipeName = "AShareControlPipe";
    private const string DriverPipeName = "MTTVirtualDisplayPipe";
    private static readonly SemaphoreSlim DriverLock = new(1, 1);

    private static IntPtr statusHandle;
    private static ServiceStatus currentStatus;
    private static readonly CancellationTokenSource Shutdown = new();
    private static ServiceMainDelegate? serviceMainDelegate;
    private static HandlerExDelegate? handlerExDelegate;

    public static int Main(string[] args)
    {
        if (args.Contains("--console", StringComparer.OrdinalIgnoreCase))
        {
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                Shutdown.Cancel();
            };
            RunPipeServerAsync(Shutdown.Token).GetAwaiter().GetResult();
            return 0;
        }

        serviceMainDelegate = ServiceMain;
        var table = new[]
        {
            new ServiceTableEntry { Name = ServiceName, Callback = serviceMainDelegate },
            new ServiceTableEntry { Name = null, Callback = null }
        };

        StartServiceCtrlDispatcherW(table);
        return 0;
    }

    private static void ServiceMain(uint argc, IntPtr argv)
    {
        handlerExDelegate = ControlHandler;
        statusHandle = RegisterServiceCtrlHandlerExW(ServiceName, handlerExDelegate, IntPtr.Zero);
        if (statusHandle == IntPtr.Zero)
        {
            return;
        }

        SetState(ServiceState.StartPending, waitHint: 3000);
        var serverTask = Task.Run(() => RunPipeServerAsync(Shutdown.Token));
        SetState(ServiceState.Running);

        serverTask.GetAwaiter().GetResult();
        SetState(ServiceState.Stopped);
    }

    private static uint ControlHandler(uint control, uint eventType, IntPtr eventData, IntPtr context)
    {
        if (control is 1 or 5) // SERVICE_CONTROL_STOP or SERVICE_CONTROL_SHUTDOWN
        {
            SetState(ServiceState.StopPending, waitHint: 5000);
            Shutdown.Cancel();
            return 0;
        }

        return 0;
    }

    private static void SetState(ServiceState state, uint waitHint = 0)
    {
        currentStatus = new ServiceStatus
        {
            ServiceType = 0x00000010, // SERVICE_WIN32_OWN_PROCESS
            CurrentState = (uint)state,
            ControlsAccepted = state == ServiceState.Running ? 0x00000005u : 0u, // STOP | SHUTDOWN
            Win32ExitCode = 0,
            ServiceSpecificExitCode = 0,
            CheckPoint = 0,
            WaitHint = waitHint
        };
        SetServiceStatus(statusHandle, ref currentStatus);
    }

    private static async Task RunPipeServerAsync(CancellationToken token)
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));

        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = NamedPipeServerStreamAcl.Create(
                    ControlPipeName,
                    PipeDirection.InOut,
                    4,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    1024,
                    1024,
                    security);

                await server.WaitForConnectionAsync(token);
                var connectedPipe = server;
                server = null;
                _ = Task.Run(() => HandleClientAsync(connectedPipe, token), token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                await Task.Delay(250, token);
            }
            finally
            {
                server?.Dispose();
            }
        }
    }

    private static async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        await using (pipe)
        {
            try
            {
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);
                await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, leaveOpen: true)
                {
                    NewLine = "\n",
                    AutoFlush = true
                };

                var command = await reader.ReadLineAsync(token);
                var reply = await ExecuteCommandAsync(command?.Trim() ?? string.Empty, token);
                await writer.WriteLineAsync(reply.AsMemory(), token);
            }
            catch (Exception)
            {
                // Client disconnected early.
            }
        }
    }

    private static async Task<string> ExecuteCommandAsync(string command, CancellationToken token)
    {
        await DriverLock.WaitAsync(token);
        try
        {
            return command switch
            {
                "VERSION" => ServiceVersion,
                "STATUS" => await GetStatusAsync(token),
                "ENSURE_ON" => await EnsureDisplayAsync(1, token),
                "SET_OFF" => await EnsureDisplayAsync(0, token),
                "REPAIR" => await RepairDisplayAsync(token),
                _ => "ERR:Unknown command."
            };
        }
        catch (Exception exception)
        {
            return $"ERR:{exception.Message}";
        }
        finally
        {
            DriverLock.Release();
        }
    }

    private static async Task<string> GetStatusAsync(CancellationToken token)
    {
        var instances = await EnumerateDriverInstancesAsync(token);
        if (instances.Count == 0)
        {
            return "NO_DRIVER";
        }

        var restarted = false;
        foreach (var instance in instances)
        {
            if (instance.HasProblem)
            {
                await RunPnputilAsync(["/restart-device", instance.InstanceId], token);
                restarted = true;
            }
        }

        if (restarted)
        {
            await Task.Delay(500, token);
            instances = await EnumerateDriverInstancesAsync(token);
        }

        // Disabled virtual devices mean the driver is installed and cleanly unplugged while idle.
        if (instances.All(instance => instance.IsDisabled))
        {
            return "READY";
        }

        return PipeExists() ? "READY" : "OFFLINE";
    }

    private static async Task<string> EnsureDisplayAsync(int count, CancellationToken token)
    {
        var instances = await EnumerateDriverInstancesAsync(token);
        if (instances.Count == 0)
        {
            return count == 0 ? "OK" : "ERR:Virtual display driver is not installed.";
        }

        if (count <= 0)
        {
            if (PipeExists())
            {
                try
                {
                    await SendDriverPipeCommandAsync("SETDISPLAYCOUNT 0", TimeSpan.FromMilliseconds(1500), token);
                }
                catch (Exception)
                {
                    // Disabling the virtual adapter below removes any remaining virtual monitor cleanly.
                }
            }

            foreach (var instance in instances)
            {
                if (!instance.IsDisabled)
                {
                    await RunPnputilAsync(["/disable-device", instance.InstanceId], token);
                }
            }

            return "OK";
        }

        var toggledDevice = false;
        foreach (var instance in instances)
        {
            if (instance.IsDisabled)
            {
                await RunPnputilAsync(["/enable-device", instance.InstanceId], token);
                toggledDevice = true;
            }
            else if (instance.HasProblem)
            {
                await RunPnputilAsync(["/restart-device", instance.InstanceId], token);
                toggledDevice = true;
            }
        }

        if (toggledDevice || !PipeExists())
        {
            if (!toggledDevice && !PipeExists())
            {
                await RunPnputilAsync(["/restart-device", instances[0].InstanceId], token);
            }

            for (var i = 0; i < 16; i++)
            {
                await Task.Delay(250, token);
                if (PipeExists())
                {
                    break;
                }
            }
        }

        var response = await SendDriverPipeCommandAsync($"SETDISPLAYCOUNT {count}", TimeSpan.FromSeconds(5), token);
        if (response.Contains("Failed", StringComparison.OrdinalIgnoreCase))
        {
            return $"ERR:{response.Trim()}";
        }

        return "OK";
    }

    private static async Task<string> RepairDisplayAsync(CancellationToken token)
    {
        var instances = await EnumerateDriverInstancesAsync(token);
        if (instances.Count == 0)
        {
            return "ERR:Virtual display driver is not installed.";
        }

        foreach (var instance in instances)
        {
            var verb = instance.IsDisabled ? "/enable-device" : "/restart-device";
            await RunPnputilAsync([verb, instance.InstanceId], token);
        }

        for (var i = 0; i < 16; i++)
        {
            await Task.Delay(250, token);
            if (PipeExists())
            {
                var response = await SendDriverPipeCommandAsync("SETDISPLAYCOUNT 1", TimeSpan.FromSeconds(5), token);
                return response.Contains("Failed", StringComparison.OrdinalIgnoreCase)
                    ? $"ERR:{response.Trim()}"
                    : "OK";
            }
        }

        return "ERR:Driver restarted, but control pipe did not come back online.";
    }

    private static bool PipeExists()
    {
        try
        {
            return Directory.GetFiles(@"\\.\pipe\", DriverPipeName).Length > 0;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static async Task<List<DriverDeviceInstance>> EnumerateDriverInstancesAsync(CancellationToken token)
    {
        var output = await RunPnputilAsync(["/enum-devices", "/deviceid", @"Root\MttVDD"], token);
        var instances = new List<DriverDeviceInstance>();
        string? currentId = null;
        string? currentStatus = null;

        void CommitCurrent()
        {
            if (currentId is not null)
            {
                var status = currentStatus ?? string.Empty;
                instances.Add(new DriverDeviceInstance(
                    currentId,
                    status.Contains("Disabled", StringComparison.OrdinalIgnoreCase),
                    status.Contains("Problem", StringComparison.OrdinalIgnoreCase)));
            }
        }

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("Instance ID:", StringComparison.OrdinalIgnoreCase))
            {
                CommitCurrent();
                currentId = line["Instance ID:".Length..].Trim();
                currentStatus = null;
            }
            else if (currentId is not null && line.StartsWith("Status:", StringComparison.OrdinalIgnoreCase))
            {
                currentStatus = line["Status:".Length..].Trim();
            }
        }

        CommitCurrent();
        return instances;
    }

    private static async Task<string> RunPnputilAsync(string[] args, CancellationToken token)
    {
        var startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = Process.Start(startInfo)
            ?? throw new IOException("Could not start pnputil.");
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        return await stdout + "\n" + await stderr;
    }

    private static async Task<string> SendDriverPipeCommandAsync(string command, TimeSpan timeout, CancellationToken token)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(timeout);

        await using var pipe = new NamedPipeClientStream(".", DriverPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(cts.Token);

        var responseTask = ReadAllAsync(pipe, cts.Token);
        await pipe.WriteAsync(Encoding.Unicode.GetBytes(command), cts.Token);
        await pipe.FlushAsync(cts.Token);
        return await responseTask;
    }

    private static async Task<string> ReadAllAsync(NamedPipeClientStream pipe, CancellationToken token)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[1024];
        int read;
        while ((read = await pipe.ReadAsync(buffer, token)) > 0)
        {
            ms.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private readonly record struct DriverDeviceInstance(string InstanceId, bool IsDisabled, bool HasProblem);
    private enum ServiceState : uint { Stopped = 1, StartPending = 2, StopPending = 3, Running = 4 }

    private delegate void ServiceMainDelegate(uint argc, IntPtr argv);
    private delegate uint HandlerExDelegate(uint control, uint eventType, IntPtr eventData, IntPtr context);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ServiceTableEntry
    {
        public string? Name;
        public ServiceMainDelegate? Callback;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartServiceCtrlDispatcherW(ServiceTableEntry[] serviceTable);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterServiceCtrlHandlerExW(string serviceName, HandlerExDelegate handler, IntPtr context);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetServiceStatus(IntPtr statusHandle, ref ServiceStatus status);
}
