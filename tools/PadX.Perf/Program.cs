using System.Diagnostics;
using PadX.Core;
using PadX.Core.Configuration;
using PadX.Input.Processing;

// Synthetic, byte-aligned reports. No driver, desktop or hardware required.
const int iterations = 100_000;
var epoch = DateTimeOffset.UnixEpoch;
var slots = Enumerable.Range(0, 3).Select(i =>
{
    int bit = 24 + i * 32;
    return new FingerLayout(new(bit, 8, 0, 255), new(bit + 8, 8, 0, 255), new(bit + 16, 8, 0, 255),
        new(bit + 24, 1, 0, 1), new(bit + 25, 1, 0, 1));
}).ToArray();
var parser = new TouchpadReportReader(new(15, [new(1, new(8, 8, 0, 3), new(16, 8, 0, 255), slots)]),
    message => throw new InvalidDataException(message));
byte[] report = [1, 1, 0, 1, 10, 200, 3, 2, 20, 100, 3, 3, 80, 200, 3];
for (byte count = 1; count <= 3; count++)
{
    report[1] = count;
    Measure($"decode {count}", i =>
    {
        report[2] = (byte)i;
        if (parser.Process(epoch, report)?.Contacts.Count != count) throw new InvalidDataException();
    });
}
await using var actions = new SlideActionRunner(_ => throw new InvalidOperationException(), Console.Error.WriteLine);
var engine = new PadXEngine(PadXConfiguration.CreateDefault(), actions);
engine.SetPracticeMode(true);
var events = 0;
engine.GestureFired += _ => events++;
var frames = Enumerable.Range(0, iterations).Select(i => new ContactFrame(epoch.AddMilliseconds(8L * i),
    [new Contact(1, .05, .85 - i % 50 * .012, i % 50 != 49, true)])).ToArray();
Measure("practice engine", i => engine.ProcessFrame(frames[i]));
Console.WriteLine($"gesture events including warmup: {events}");
engine.Shutdown();
var raw = new CaptureEvent("raw", epoch, "test", Report: new(0, 1, report.Length, report));
Measure("raw JSON only", _ => CaptureLog.Write(TextWriter.Null, raw));

using var stall = new ManualResetEventSlim();
using var started = new ManualResetEventSlim();
int opened = 0;
await using (var runner = new SlideActionRunner(_ =>
{
    Interlocked.Increment(ref opened);
    started.Set();
    stall.Wait(TimeSpan.FromSeconds(30));
    return new Control();
}, Console.Error.WriteLine))
{
    var slide = new GestureEvent("left", GestureKind.Slide, -.05)
    {
        Binding = new("left", GestureKind.Slide, [new("brightness")])
    };
    try
    {
        for (int i = 0; i < 10_000; i++)
        {
            runner.Submit(slide with { ContactId = i }, true);
            if (i == 0 && !started.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            runner.EndSlide(true);
        }
        // Inspect both revisions without adding a production API to the baseline.
        var set = typeof(SlideActionRunner).GetField("outstanding",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(runner)!;
        Console.WriteLine($"outstanding while blocked: {set.GetType().GetProperty("Count")!.GetValue(set)}");
        runner.CancelAll();
    }
    finally { stall.Set(); }
}
Console.WriteLine($"device opens after cancellation: {opened}");

static void Measure(string label, Action<int> run)
{
    for (int i = 0; i < 10_000; i++) run(i);
    var times = new long[iterations];
    var before = GC.GetAllocatedBytesForCurrentThread();
    var start = Stopwatch.GetTimestamp();
    for (int i = 0; i < iterations; i++)
    {
        var t = Stopwatch.GetTimestamp();
        run(i);
        times[i] = Stopwatch.GetTimestamp() - t;
    }
    var elapsed = Stopwatch.GetElapsedTime(start);
    var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
    Array.Sort(times);
    Console.WriteLine($"{label}: {iterations / elapsed.TotalSeconds:F0}/s {bytes / (double)iterations:F1} B/op p95 {times[95000] * 1e6 / Stopwatch.Frequency:F2} us");
}

sealed class Control : ILevelControl
{
    public int ReadLevel() => 50;
    public LevelChange SetLevel(int percent) => new(50, percent);
    public void Dispose() { }
}
