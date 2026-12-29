using System.Diagnostics;
using PadX.Core;

namespace PadX.Reader;

/// <summary>Optional process-local counters. No coordinates, app identifiers or clipboard data.</summary>
internal sealed class PerformanceSample : IDisposable
{
    private readonly Timer timer;
    private readonly Action snapshot;
    private long messages, reports, frames, replies, inputTicks, engineTicks, replyTicks;
    private long created, updated, hidden, closed;
    private readonly long start = Stopwatch.GetTimestamp();

    public PerformanceSample(SlideActionRunner runner, TouchHistory history, Func<long> dropped, Action<string> log)
    {
        snapshot = () =>
        {
            var m = Interlocked.Read(ref messages);
            var f = Interlocked.Read(ref frames);
            var r = Interlocked.Read(ref replies);
            log(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"PERF seconds={Stopwatch.GetElapsedTime(start).TotalSeconds:F1} wm={m} reports={Interlocked.Read(ref reports)} frames={f} " +
                $"inputUs={Mean(inputTicks, m):F2} engineUs={Mean(engineTicks, f):F2} replies={r} ackUs={Mean(replyTicks, r):F2} " +
                $"outstanding={runner.OutstandingActions} rejected={runner.RejectedActions} logDrops={dropped()} historyDrops={history.Dropped} " +
                $"overlayCreate={created} update={updated} hide={hidden} close={closed}"));
        };
        timer = new Timer(_ => snapshot(), null, 10000, 10000);
    }

    private static double Mean(long ticks, long count) =>
        count == 0 ? 0 : ticks * 1_000_000d / Stopwatch.Frequency / count;

    public void Input(long ticks, int count)
    {
        Interlocked.Add(ref inputTicks, ticks);
        Interlocked.Add(ref reports, count);
        Interlocked.Increment(ref messages);
    }

    public void Frame(long ticks)
    {
        Interlocked.Add(ref engineTicks, ticks);
        Interlocked.Increment(ref frames);
    }

    public void Reply(long ticks)
    {
        Interlocked.Add(ref replyTicks, ticks);
        Interlocked.Increment(ref replies);
    }

    public void Created() => Interlocked.Increment(ref created);
    public void Updated() => Interlocked.Increment(ref updated);
    public void Hidden() => Interlocked.Increment(ref hidden);
    public void Closed() => Interlocked.Increment(ref closed);
    public void Dispose()
    {
        timer.Dispose();
        snapshot();
    }
}
