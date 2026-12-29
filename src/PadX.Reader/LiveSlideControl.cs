#if WINDOWS
using System.Diagnostics;
using System.Text.Json;
using PadX.Actions;
using PadX.Core;
using PadX.Core.Configuration;
using PadX.Input;
using PadX.Input.Processing;
using PadX.Reader;
using PadX.Reader.Overlay;

internal static class LiveSlideControl
{
    public static async Task RunAsync(string[] args, Action<CaptureEvent> print,
        CancellationToken parentStopping = default, Action? onRegistered = null, TextReader? commands = null)
    {
        var (path, paused, practice) = ParseArguments(args);
        if (parentStopping.IsCancellationRequested)
            return;
        using var current = Process.GetCurrentProcess();
        using var lease = AcquireControlLease(current.SessionId);
        var version1 = path is null ? null : ReadConfig(path);
        var managed = parentStopping.CanBeCanceled;
        var version2 = path is null ? await LoadVersion2Async(managed) : null;
        // Only optional output goes through this queue. Never shed readiness or control replies.
        await using var logs = new BufferedOutput<Action>(256, write => write());
        void Info(string message) => logs.Post(() => Console.WriteLine(message));
        void Error(string message) => logs.Post(() => Console.Error.WriteLine(message));
        await using var cursorLock = new WindowsCursorLock(Error);
        await using var overlay = new LevelOverlayHost(Error);
        var history = new TouchHistory();
        using var shutter = new ScreenshotSound { Enabled = version2?.Global.ScreenshotSoundEnabled == true };
        await using var runner = new SlideActionRunner(WindowsLevelControls.CreateRegistry(Info),
            error => { history.Add("Action failed · " + error.Message); Error(error.Message); }, Error, cursorLock, overlay.Publish)
        { GestureActions = new WindowsGestureActions(history, shutter) };
        await using var foreground = managed || version2?.ApplicationProfiles.Any(profile => profile.Enabled) == true
            ? new WindowsForegroundApplication(Error) : null;
        var engine = version1 is not null ? new PadXEngine(version1, runner) : new PadXEngine(version2!, runner, foreground);
        using var metrics = managed && Environment.GetEnvironmentVariable("PADX_PERF") == "1"
            ? new PerformanceSample(runner, history, () => logs.Dropped, Info) : null;
        overlay.Metrics = metrics;
        await using var diagnostics = managed ? new DiagnosticPublisher(engine, runner, history, metrics) : null;
        engine.SetPaused(paused);
        if (practice)
            engine.SetPracticeMode(true);
        if (managed && version2 is not null)
            Console.WriteLine($"PADX-READER/1 CONFIG {ConfigurationRevision.Compute(version2)}");

        (DateTimeOffset Start, int Contact, string Zone)? lastSlide = null;
        engine.GestureFired += gesture =>
        {
            var action = gesture.ResolvedBinding?.Action ??
                (gesture.Binding is { Actions.Count: 1 } binding ? binding.Actions[0] : null);
            if (gesture.Gesture != GestureKind.Slide || action is null)
                return;
            var key = (gesture.StartedAt, gesture.ContactId, gesture.ZoneId);
            if (lastSlide != key)
            {
                lastSlide = key;
                var mode = engine.IsPracticeMode ? "Practice" : "Control";
                var profile = gesture.ResolvedBinding?.ProfileId is { } profileId
                    ? $" [{profileId}]" : "";
                if (action.Type == ActionConfig.ClipboardType)
                {
                    Info($"{mode}{profile}: {gesture.ZoneId} {gesture.Direction} → Clipboard History.");
                    return;
                }
                Info($"{mode}{profile}: {gesture.ZoneId} {gesture.Direction} → {action.Type} " +
                    $"(sensitivity {action.Sensitivity?.ToString("G") ?? "default"}, bounds {action.Minimum ?? 0}–{action.Maximum ?? 100}%, " +
                    $"cursor lock {gesture.ResolvedBinding?.LockCursor.ToString() ?? "V1 policy"}).");
            }
        };

        string? source = null;
        var reader = new RawTouchpadReader(entry =>
        {
            switch (entry.Kind)
            {
                case "frame" when entry.Frame is { } frame:
                    if (source is null)
                    {
                        source = entry.DeviceId;
                        Info($"Using {source} for slide input.");
                    }
                    if (source == entry.DeviceId)
                    {
                        var start = metrics == null ? 0 : Stopwatch.GetTimestamp();
                        engine.ProcessFrame(frame);
                        metrics?.Frame(Stopwatch.GetTimestamp() - start);
                        diagnostics?.Frame(frame);
                    }
                    break;
                case "removed":
                    diagnostics?.Device(entry.DeviceId, false);
                    if (source == entry.DeviceId)
                    {
                        engine.ResetInput();
                        source = null;
                        lastSlide = null;
                    }
                    logs.Post(() => print(entry));
                    break;
                case "loss":
                    if (entry.DeviceId is null || source == entry.DeviceId)
                    {
                        engine.ProcessFrame(null);
                        diagnostics?.Lost();
                    }
                    logs.Post(() => print(entry));
                    break;
                case "diagnostic":
                    // The existing HID reader reports malformed and discarded packets here.
                    if (source is not null && source == entry.DeviceId)
                        engine.ReportInputFault();
                    logs.Post(() => print(entry));
                    break;
                case "device":
                    diagnostics?.Device(entry.DeviceId, entry.Device?.Layout != null);
                    logs.Post(() => print(entry));
                    break;
            }
        }, includeRaw: false) { InputMeasured = metrics == null ? null : metrics.Input };

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(parentStopping);
        var watchFullscreen = managed || (!paused && (version2?.Global.PauseInFullscreen ?? version1?.PauseInFullscreen) == true);
        bool? fullscreenActive = false;
        var global = version2?.Global;
        var pauseGate = new object();
        void PublishPause(Guid request = default)
        {
            if (managed)
                Console.WriteLine(ReaderConfigurationProtocol.Modes(request, paused,
                    practice || global?.StartInPracticeMode == true, global?.PauseInFullscreen == true && managed ? fullscreenActive : false));
        }
        PublishPause();
        var fullscreen = watchFullscreen ? WatchFullscreenAsync(engine, managed, active =>
        {
            lock (pauseGate)
            {
                fullscreenActive = active;
                PublishPause();
            }
        }, cancellation.Token) : Task.CompletedTask;
        if (commands is not null)
            _ = Task.Run(() => ReadCommandsAsync(commands, engine, cancellation, (id, value) =>
            {
                lock (pauseGate)
                {
                    engine.SetPaused(value);
                    paused = value;
                    PublishPause(id);
                }
            }, snapshot =>
            {
                lock (pauseGate)
                {
                    global = snapshot.Global;
                    shutter.Enabled = snapshot.Global.ScreenshotSoundEnabled;
                    PublishPause();
                }
            }));
        ConsoleCancelEventHandler stop = (_, e) =>
        {
            e.Cancel = true;
            engine.Shutdown();
            cancellation.Cancel();
        };
        var watchesConsole = !parentStopping.CanBeCanceled;
        if (watchesConsole)
            Console.CancelKeyPress += stop;
        try
        {
            var mode = paused ? "Paused" : engine.IsPracticeMode ? "Practice" : "Live";
            Console.WriteLine(watchesConsole ? $"{mode} slide control. Press Ctrl+C to stop." : $"{mode} slide control.");
            if (!cancellation.IsCancellationRequested)
                reader.Run(cancellation.Token, onRegistered);
        }
        finally
        {
            cancellation.Cancel();
            await fullscreen;
            if (watchesConsole)
                Console.CancelKeyPress -= stop;
            engine.Shutdown();
            await cursorLock.DisposeAsync();
            await overlay.DisposeAsync();
        }
    }

    private static async Task ReadCommandsAsync(TextReader commands, PadXEngine engine,
        CancellationTokenSource lifetime, Action<Guid, bool> setPause, Action<PadXConfiguration> activated)
    {
        try
        {
            var token = lifetime.Token;
            var store = FileConfigurationStorage.ForCurrentUser();
            var service = new ConfigurationService(store);
            while (!token.IsCancellationRequested && await commands.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                if (ReaderConfigurationProtocol.TryReadPause(line, out var pauseId, out var value))
                {
                    setPause(pauseId, value);
                    continue;
                }
                if (!ReaderConfigurationProtocol.TryReadReload(line, out var id, out var revision))
                {
                    Console.Error.WriteLine("Reader ignored a malformed configuration request.");
                    continue;
                }
                var result = await ReaderConfigurationReload.ActivateAsync(service, store.PrimaryPath, revision, engine, token)
                    .ConfigureAwait(false);
                if (result.Snapshot is { } snapshot)
                    activated(snapshot);
                Console.WriteLine(ReaderConfigurationProtocol.Reply(id, revision, result.Code));
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception error) { Console.Error.WriteLine($"Reader configuration channel closed: {error.Message}"); }
        finally
        {
            try { lifetime.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    private static async Task WatchFullscreenAsync(PadXEngine engine, bool managed, Action<bool?> changed, CancellationToken token)
    {
        try
        {
            await WindowsForegroundApplication.WatchFullscreenAsync(active =>
            {
                engine.SetForegroundFullscreen(active);
                if (managed)
                    changed(active);
                else if (active)
                    Console.WriteLine("Fullscreen detected. New gestures pause until fullscreen ends.");
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            engine.SetForegroundFullscreen(false);
            if (managed)
                changed(null);
            Console.Error.WriteLine($"Fullscreen detection stopped: {error.Message}");
        }
    }

    private static FileStream AcquireControlLease(int sessionId)
    {
        var directory = Path.Combine(Path.GetTempPath(), "PadX");
        Directory.CreateDirectory(directory);
        try
        {
            return new FileStream(Path.Combine(directory, $"reader-control-{sessionId}.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
        {
            throw new InvalidOperationException("A PadX Reader is already controlling gestures in this session.", ex);
        }
    }

    private static async Task<PadXConfiguration> LoadVersion2Async(bool managed)
    {
        FileConfigurationStorage store;
        try { store = FileConfigurationStorage.ForCurrentUser(); }
        catch (InvalidOperationException ex) when (!managed)
        {
            Console.Error.WriteLine($"Using in-memory defaults: {ex.Message}");
            return PadXConfiguration.CreateDefault();
        }

        var startup = await RuntimeConfiguration.LoadAsync(new ConfigurationService(store));
        var result = startup.StoreResult;
        Console.WriteLine($"V2 configuration: {result.Status} · {store.PrimaryPath}");
        if (managed && result.Status is not (ConfigurationStatus.Success or ConfigurationStatus.Recovered or ConfigurationStatus.NotFound))
            throw new InvalidOperationException($"Reader could not load saved settings ({result.Status}): " +
                (result.Diagnostics.FirstOrDefault()?.Message ?? store.PrimaryPath));
        foreach (var profile in startup.Configuration.ApplicationProfiles.Prepend(startup.Configuration.DefaultProfile))
            foreach (var zone in profile.Zones)
                Console.WriteLine($"Configured [{profile.Id}] {zone.Geometry.Id} ({(zone.Enabled && profile.Enabled ? "enabled" : "disabled")}): " +
                    string.Join(", ", zone.Bindings.Where(binding => binding.Gesture == GestureKind.Slide)
                        .Select(binding => $"{binding.Direction} → {binding.Action.Type}{(binding.Enabled ? "" : " (disabled)")}")));
        if (result.Status != ConfigurationStatus.NotFound)
        {
            foreach (var diagnostic in result.Diagnostics)
                Console.Error.WriteLine($"{diagnostic.FilePath} {diagnostic.JsonPath}: {diagnostic.Message}");
        }

        if (result.Status is not (ConfigurationStatus.Success or ConfigurationStatus.Recovered))
            Console.Error.WriteLine($"Using in-memory defaults ({result.Status}). Configuration path: {store.PrimaryPath}");
        return startup.Configuration;
    }

    private static AppConfig ReadConfig(string path)
    {
        using var stream = File.OpenRead(path);
        var config = JsonSerializer.Deserialize<AppConfig>(stream, JsonSerializerOptions.Web);
        if (config is not { Version: 1, Zones: not null, Profiles: not null } ||
            config.Profiles.Any(profile => profile?.Bindings is null ||
                profile.Bindings.Any(binding => binding?.Actions is null || binding.Actions.Any(action => action is null))))
        {
            throw new InvalidDataException("Expected a version 1 PadX configuration with zones and profile bindings.");
        }
        return config;
    }

    private static (string? Path, bool Paused, bool Practice) ParseArguments(string[] args)
    {
        string? path = null;
        var paused = false;
        var practice = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--config" when path is null && i + 1 < args.Length:
                    path = args[++i];
                    break;
                case "--paused" when !paused:
                    paused = true;
                    break;
                case "--practice" when !practice:
                    practice = true;
                    break;
                default:
                    throw new ArgumentException($"Invalid control option: {args[i]}.");
            }
        }
        return (path, paused, practice);
    }
}
#endif
