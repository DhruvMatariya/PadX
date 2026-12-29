using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using PadX.Core;

namespace PadX.App.Services;

internal sealed class TouchMonitor(IUiDispatcher dispatcher)
{
    private long session;
    public volatile bool Preview;
    public volatile bool Hidden;
    public event Action<TouchDiagnostics?>? Changed;

    public IDisposable Attach(ProcessStartInfo start)
    {
        var name = $"PadX-touch-{Guid.NewGuid():N}";
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var generation = Interlocked.Increment(ref session);
        start.Environment["PADX_TOUCH_PIPE"] = name;
        _ = Task.Run(() => ReadAsync(server, generation));
        return server;
    }

    private async Task ReadAsync(NamedPipeServerStream server, long generation)
    {
        try
        {
            await server.WaitForConnectionAsync();
            using var reader = new StreamReader(server);
            var previous = DateTimeOffset.MinValue;
            while (await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3)) is { } line)
            {
                if (Hidden)
                {
                    await server.WriteAsync(new byte[] { 2 });
                    continue;
                }
                var packet = JsonSerializer.Deserialize<TouchDiagnostics>(line);
                if (packet != null && packet.Time > previous && DateTimeOffset.UtcNow - packet.Time < TimeSpan.FromSeconds(1))
                {
                    previous = packet.Time;
                    // At most one presentation update can be outstanding.
                    await dispatcher.InvokeAsync(() =>
                    {
                        if (generation == Interlocked.Read(ref session) && DateTimeOffset.UtcNow - packet.Time < TimeSpan.FromSeconds(1))
                            Changed?.Invoke(packet);
                    }, CancellationToken.None);
                }
                await server.WriteAsync(new byte[] { Preview ? (byte)1 : (byte)0 });
            }
        }
        catch (Exception error) { Trace.TraceInformation("Touch diagnostics closed: {0}", error.Message); }
        finally
        {
            server.Dispose();
            dispatcher.Post(() =>
            {
                if (generation == Interlocked.Read(ref session))
                    Changed?.Invoke(null);
            });
        }
    }
}
