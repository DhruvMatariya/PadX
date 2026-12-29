using System.Threading.Channels;

namespace PadX.Core;

public sealed record DiagnosticFinger(int Id, double X, double Y, string Zone);
public sealed record DiagnosticEvent(DateTimeOffset Time, string Message);
public sealed record TouchDiagnostics(DateTimeOffset Time, bool Connected, string Profile,
    DiagnosticFinger[] Fingers, string Recognition, string Landing, string Assignment, bool Preview,
    DiagnosticEvent[] Events);

/// <summary>Only transitions enter the history. The latest frame travels separately.</summary>
public sealed class TouchHistory
{
    public const int Capacity = 32;
    private readonly Channel<DiagnosticEvent> events;
    private long dropped;
    public long Dropped => Interlocked.Read(ref dropped);

    public TouchHistory()
    {
        events = Channel.CreateBounded<DiagnosticEvent>(
            new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropOldest },
            _ => Interlocked.Increment(ref dropped));
    }

    public void Add(string message) => events.Writer.TryWrite(new(DateTimeOffset.UtcNow, message));

    public DiagnosticEvent[] Drain()
    {
        var result = new List<DiagnosticEvent>();
        while (result.Count < Capacity && events.Reader.TryRead(out var item))
            result.Add(item);
        return result.ToArray();
    }
}
