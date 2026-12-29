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
        var generation = Interlocked.Increment(ref session);
        start.Environment["PADX_TOUCH_PIPE"] = name;
        var stop = new CancellationTokenSource();
        var worker = Task.Run(() => ServeAsync(name, generation, stop.Token));
        return new Connection(stop, worker);
    }

    private sealed class Connection(CancellationTokenSource stop, Task worker) : IDisposable
    {
        private int closed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0) return;
            stop.Cancel();
            _ = worker.ContinueWith(_ => stop.Dispose(), TaskScheduler.Default);
        }
    }

    private async Task ServeAsync(string name, long generation, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(token);
                    await ReadAsync(server, generation, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception error) { Trace.TraceInformation("Touch diagnostics interrupted: {0}", error.Message); }
                if (token.IsCancellationRequested) break;
                await dispatcher.InvokeAsync(() => Reset(generation), token);
                await Task.Delay(250, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { Trace.TraceInformation("Touch diagnostics closed: {0}", error.Message); }
        finally { dispatcher.Post(() => Reset(generation)); }
    }

    private void Reset(long generation)
    {
        if (generation == Interlocked.Read(ref session))
            Changed?.Invoke(null);
    }

    private async Task ReadAsync(Stream server, long generation, CancellationToken token)
    {
        using var reader = new StreamReader(server, leaveOpen: true);
        var previous = DateTimeOffset.MinValue;
        var reply = new byte[1];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        while (!token.IsCancellationRequested)
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            if (await reader.ReadLineAsync(timeout.Token) is not { } line) break;
            if (!Hidden)
            {
                var packet = JsonSerializer.Deserialize<TouchDiagnostics>(line);
                if (packet != null && packet.Time > previous && DateTimeOffset.UtcNow - packet.Time < TimeSpan.FromSeconds(1))
                {
                    previous = packet.Time;
                    // Await one presentation before acknowledging. Cancel stale dispatcher work on timeout.
                    await dispatcher.InvokeAsync(() =>
                    {
                        if (!Hidden && generation == Interlocked.Read(ref session) &&
                            DateTimeOffset.UtcNow - packet.Time < TimeSpan.FromSeconds(1))
                            Changed?.Invoke(packet);
                    }, timeout.Token);
                }
            }
            reply[0] = Hidden ? (byte)2 : Preview ? (byte)1 : (byte)0;
            await server.WriteAsync(reply, timeout.Token);
        }
    }
}
