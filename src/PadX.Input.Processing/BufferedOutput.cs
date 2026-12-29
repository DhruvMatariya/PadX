using System.Threading.Channels;

namespace PadX.Input.Processing;

/// <summary>Nonblocking producers and one ordered sink. Strict capture stops at the first gap.</summary>
public sealed class BufferedOutput<T> : IAsyncDisposable
{
    private readonly Channel<T> queue;
    private readonly Task worker;
    private readonly CancellationTokenSource? capture;
    private Exception? failure;
    private long dropped;
    public long Dropped => Interlocked.Read(ref dropped);

    public BufferedOutput(int capacity, Action<T> write, CancellationTokenSource? capture = null)
    {
        this.capture = capture;
        queue = Channel.CreateBounded<T>(new BoundedChannelOptions(capacity) { SingleReader = true });
        worker = Task.Run(async () =>
        {
            try
            {
                await foreach (var item in queue.Reader.ReadAllAsync().ConfigureAwait(false))
                    write(item);
            }
            catch (Exception error) { Fail(error); }
        });
    }

    public void Post(T item)
    {
        if (queue.Writer.TryWrite(item)) return;
        Interlocked.Increment(ref dropped);
        if (capture != null && Volatile.Read(ref failure) == null)
            Fail(new IOException("Capture queue full. The recording is incomplete."));
    }

    private void Fail(Exception error)
    {
        if (Interlocked.CompareExchange(ref failure, error, null) != null) return;
        queue.Writer.TryComplete();
        capture?.Cancel();
    }

    public async ValueTask DisposeAsync()
    {
        queue.Writer.TryComplete();
        if (capture == null)
        {
            // An optional console sink can stay blocked when its parent stops reading.
            await Task.WhenAny(worker, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false);
            return;
        }
        await worker.ConfigureAwait(false);
        if (failure != null)
            throw new IOException("Could not complete capture. " + failure.Message, failure);
    }
}
