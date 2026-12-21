using System.IO;
using System.IO.Pipes;
using System.Text;

namespace AShare.Windows;

internal sealed class VirtualDisplayDriverClient
{
    private const string PipeName = "MTTVirtualDisplayPipe";
    private readonly SemaphoreSlim commandLock = new(1, 1);

    public async Task EnsureAvailableAsync()
    {
        var response = await SendCommandAsync("PING", TimeSpan.FromSeconds(3));
        if (response.Contains("PONG", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var details = response.Trim();
        throw new IOException(details.Length == 0
            ? "The driver pipe closed without a response."
            : $"The driver pipe did not return PONG. Reply: {details}");
    }

    public async Task SetDisplayCountAsync(int count)
    {
        if (count is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        var response = await SendCommandAsync($"SETDISPLAYCOUNT {count}", TimeSpan.FromSeconds(120));
        if (response.Contains("Failed", StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(response.Trim());
        }
    }

    private async Task<string> SendCommandAsync(string command, TimeSpan timeout)
    {
        await commandLock.WaitAsync();
        try
        {
            using var cancellation = new CancellationTokenSource(timeout);
            await using var pipe = new NamedPipeClientStream(
                ".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);

            await pipe.ConnectAsync(cancellation.Token);
            // Start draining before sending. The driver may reply and disconnect
            // immediately; waiting until after WriteAsync can lose that reply.
            var responseTask = ReadResponseAsync(pipe, cancellation.Token);
            await pipe.WriteAsync(Encoding.Unicode.GetBytes(command), cancellation.Token);
            await pipe.FlushAsync(cancellation.Token);
            return await responseTask;
        }
        finally
        {
            commandLock.Release();
        }
    }

    private static async Task<string> ReadResponseAsync(
        NamedPipeClientStream pipe, CancellationToken cancellationToken)
    {
        using var response = new MemoryStream();
        var buffer = new byte[1024];
        int bytesRead;
        while ((bytesRead = await pipe.ReadAsync(buffer, cancellationToken)) > 0)
        {
            response.Write(buffer, 0, bytesRead);
        }

        return Encoding.UTF8.GetString(response.ToArray());
    }
}
