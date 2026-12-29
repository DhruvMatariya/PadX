#if WINDOWS
using System.Diagnostics;
using PadX.Reader;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using PadX.Core;
using PadX.Core.Configuration;

internal sealed class DiagnosticPublisher : IAsyncDisposable
{
    private readonly PadXEngine engine;
    private readonly SlideActionRunner runner;
    private readonly TouchHistory history;
    private readonly HashSet<string> devices = [];
    private readonly CancellationTokenSource stop = new();
    private readonly Task worker;
    private readonly PerformanceSample? metrics;
    private volatile bool connected;
    private sealed record Sample(ContactFrame Frame, ProfileConfiguration? Profile);
    private volatile Sample? latest;
    private volatile string recognition = "Waiting for a touch";
    private volatile string landing = "";
    private volatile string assignment = "";
    private bool down;
    private bool recognized;
    private bool locked;
    private string? lastCancellation;
    private int reported;

    public DiagnosticPublisher(PadXEngine engine, SlideActionRunner runner, TouchHistory history, PerformanceSample? metrics)
    {
        this.metrics = metrics;
        this.engine = engine;
        this.runner = runner;
        this.history = history;
        engine.GestureFired += Recognized;
        runner.LevelApplied += Applied;
        worker = Task.Run(PublishAsync);
    }

    public void Device(string? id, bool present)
    {
        if (id == null)
            return;
        if (present)
            devices.Add(id);
        else
            devices.Remove(id);
        connected = devices.Count > 0;
        if (!connected)
            Lost();
    }

    public void Lost()
    {
        latest = null;
        if (down)
            history.Add(recognition = "Gesture cancelled · input lost");
        down = locked = false;
    }

    public void Frame(ContactFrame frame)
    {
        var state = engine.ContactState;
        var touching = frame.Contacts.Any(contact => contact.IsTipDown);
        if (touching && !down)
        {
            lastCancellation = null;
            recognized = false;
            assignment = "";
            landing = state.Profile?.Zones.FirstOrDefault(zone => zone.Geometry.Id == state.Landing)?.DisplayName ?? "";
            history.Add(recognition = "Contact detected");
            if (landing.Length > 0)
                history.Add(landing + " selected");
        }
        if (state.Cancellation is { } reason && reason != lastCancellation)
        {
            lastCancellation = reason;
            history.Add(recognition = "Gesture cancelled · " + reason);
        }
        if (!touching && down)
        {
            history.Add("Contact released");
            if (lastCancellation == null)
                recognition = locked || recognized ? recognition + " · released" : "Contact released";
            locked = false;
        }
        down = touching;
        latest = new(frame, state.Profile);
    }

    private void Recognized(GestureEvent gesture)
    {
        if (gesture.Gesture != GestureKind.Slide)
        {
            recognized = true;
            history.Add(recognition = gesture.Gesture + " detected");
            return;
        }
        if (locked)
            return;
        locked = true;
        Interlocked.Exchange(ref reported, 0);
        history.Add(recognition = $"Slide {gesture.Direction} detected");
        if (gesture.ResolvedBinding is not { } binding)
        {
            history.Add(assignment = "No enabled action for this direction");
            return;
        }
        if (binding.Action.Type == ActionConfig.ClipboardType)
        {
            history.Add(assignment = engine.IsPracticeMode ? "Clipboard History · preview only" : "Clipboard History requested");
            return;
        }
        var increase = binding.DeltaMultiplier * gesture.Delta > 0;
        history.Add(assignment = $"{binding.Action.Type} · {(increase ? "Increase" : "Decrease")} · " +
            (engine.IsPracticeMode ? "preview only" : "triggered"));
    }

    private void Applied(string type, int level)
    {
        if (Interlocked.Exchange(ref reported, 1) == 0)
            history.Add($"{type} applied · {level}%");
    }

    private async Task PublishAsync()
    {
        var name = Environment.GetEnvironmentVariable("PADX_TOUCH_PIPE");
        if (string.IsNullOrEmpty(name))
            return;
        var token = stop.Token;
        int failures = 0;
        while (!token.IsCancellationRequested && ++failures <= 8)
        {
            try { await SendAsync(name, token, () => failures = 0); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception)
            {
                if (failures <= 1) history.Add("Touch diagnostics interrupted. Reconnecting.");
            }
            finally { engine.RequestPreview(false); }
            try { await Task.Delay(500, token); }
            catch (OperationCanceledException) { break; }
        }
        if (!token.IsCancellationRequested)
        {
            try { Console.Error.WriteLine("Touch diagnostics offline after repeated connection failures. Restart Reader."); }
            catch (IOException) { /* Desktop closed its error stream. */ }
        }
    }

    private async Task SendAsync(string name, CancellationToken token, Action received)
    {
        using var pipe = DesktopPeer.Create(name);
        await pipe.ConnectAsync(5000, token);
        DesktopPeer.Verify(pipe);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        var activePeriod = TimeSpan.FromMilliseconds(33);
        var hiddenPeriod = TimeSpan.FromMilliseconds(500);
        using var timer = new PeriodicTimer(activePeriod);
        var reply = new byte[1];
        while (await timer.WaitForNextTickAsync(token))
        {
            var sample = latest;
            var now = DateTimeOffset.UtcNow;
            var profile = engine.CurrentProfile();
            var fingers = sample == null || now - sample.Frame.Timestamp > TimeSpan.FromMilliseconds(500)
                ? [] : sample.Frame.Contacts.Where(c => c.IsTipDown && double.IsFinite(c.X) && double.IsFinite(c.Y))
                    .Select(c => new DiagnosticFinger(c.Id, c.X, c.Y,
                        sample.Profile?.FindLandingZone(c.X, c.Y)?.DisplayName ?? "Outside zones")).ToArray();
            var packet = new TouchDiagnostics(now, connected, profile?.DisplayName ?? "Default", fingers, recognition,
                landing, assignment, engine.PreviewReady, history.Drain());
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            var line = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(packet) + "\n");
            var start = metrics == null ? 0 : Stopwatch.GetTimestamp();
            await pipe.WriteAsync(line, timeout.Token);
            if (await pipe.ReadAsync(reply, timeout.Token) == 0)
                break;
            if (reply[0] > 2) throw new InvalidDataException("Invalid diagnostic acknowledgement.");
            received();
            metrics?.Reply(Stopwatch.GetTimestamp() - start);
            engine.RequestPreview(reply[0] == 1);
            // Keep the diagnostic connection alive at low cost while the shell is hidden.
            var period = reply[0] == 2 ? hiddenPeriod : activePeriod;
            if (timer.Period != period) timer.Period = period;
        }
    }

    public async ValueTask DisposeAsync()
    {
        engine.GestureFired -= Recognized;
        runner.LevelApplied -= Applied;
        await stop.CancelAsync();
        await worker;
        stop.Dispose();
    }
}
#endif
