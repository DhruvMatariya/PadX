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

    public IDisposable Attach(ProcessStartInfo start, Func<NamedPipeServerStream, CancellationToken, Task<bool>> authorize)
    {
        var name = $"PadX-touch-{Guid.NewGuid():N}";
        var generation = Interlocked.Increment(ref session);
        start.Environment["PADX_TOUCH_PIPE"] = name;
        var stop = new CancellationTokenSource();
        var worker = Task.Run(() => ServeAsync(name, generation, authorize, stop.Token));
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

    private async Task ServeAsync(string name, long generation,
        Func<NamedPipeServerStream, CancellationToken, Task<bool>> authorize, CancellationToken token)
    {
        try
        {
            for (int failures = 0; failures < 8 && !token.IsCancellationRequested &&
                generation == Interlocked.Read(ref session); failures++)
            {
                try
                {
                    using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(token);
                    if (!await authorize(server, token))
                    {
                        Trace.TraceWarning("Unexpected diagnostic client rejected.");
                        continue;
                    }
                    await ReadAsync(server, generation, token, () => failures = 0);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception) { Trace.TraceInformation("Touch diagnostics interrupted."); }
                if (token.IsCancellationRequested || generation != Interlocked.Read(ref session)) break;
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

    private static readonly JsonSerializerOptions Options = new()
    {
        AllowDuplicateProperties = false, MaxDepth = 8, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    internal static TouchDiagnostics Parse(string line)
    {
        static bool Text(string? value) => value is { Length: <= 4096 } && !value.Any(char.IsControl);
        var packet = JsonSerializer.Deserialize<TouchDiagnostics>(line, Options);
        if (packet == null || packet.Time == default || !Text(packet.Profile) || !Text(packet.Recognition) ||
            !Text(packet.Landing) || !Text(packet.Assignment) || packet.Fingers is not { Length: <= 256 } ||
            packet.Events is not { Length: <= TouchHistory.Capacity } ||
            packet.Events.Any(e => e == null || !Text(e.Message)) ||
            packet.Fingers.Any(f => f == null || f.Id < 0 || !double.IsFinite(f.X) || !double.IsFinite(f.Y) || !Text(f.Zone)))
            throw new InvalidDataException("Invalid touch diagnostics.");
        return packet;
    }

    private async Task ReadAsync(Stream server, long generation, CancellationToken token, Action received)
    {
        using var reader = new StreamReader(server, leaveOpen: true);
        var lines = new ProtocolLines(reader, 262144);
        var previous = DateTimeOffset.MinValue;
        var reply = new byte[1];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        while (!token.IsCancellationRequested)
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            if (await lines.ReadAsync(timeout.Token) is not { } line) break;
            if (!Hidden)
            {
                var packet = Parse(line);
                var now = DateTimeOffset.UtcNow;
                if (packet.Time > previous && packet.Time <= now && now - packet.Time < TimeSpan.FromSeconds(1))
                {
                    previous = packet.Time;
                    // Await one presentation before acknowledging. Cancel stale dispatcher work on timeout.
                    await dispatcher.InvokeAsync(() =>
                    {
                        if (!timeout.IsCancellationRequested && !Hidden && generation == Interlocked.Read(ref session) &&
                            DateTimeOffset.UtcNow - packet.Time < TimeSpan.FromSeconds(1))
                            Changed?.Invoke(packet);
                    }, timeout.Token);
                }
            }
            if (generation != Interlocked.Read(ref session)) return;
            received();
            reply[0] = Hidden ? (byte)2 : Preview ? (byte)1 : (byte)0;
            await server.WriteAsync(reply, timeout.Token);
        }
    }
}
