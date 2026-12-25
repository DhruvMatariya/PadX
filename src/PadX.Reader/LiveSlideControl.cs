#if WINDOWS
using System.Text.Json;
using PadX.Actions;
using PadX.Core;
using PadX.Input;
using PadX.Input.Processing;
using PadX.Reader.Overlay;

internal static class LiveSlideControl
{
    public static async Task RunAsync(string[] args, Action<CaptureEvent> print)
    {
        var (path, paused, practice) = ParseArguments(args);
        var config = path is null ? DefaultSlideConfiguration.Create() : ReadConfig(path);
        await using var cursorLock = new WindowsCursorLock(Console.Error.WriteLine);
        await using var overlay = new LevelOverlayHost(Console.Error.WriteLine);
        await using var runner = new SlideActionRunner(type => WindowsLevelControls.Open(type, Console.WriteLine),
            error => Console.Error.WriteLine(error.Message), Console.Error.WriteLine, cursorLock, overlay.Publish);
        var engine = new PadXEngine(config, runner);
        engine.SetPaused(paused);
        engine.SetPracticeMode(practice);

        (DateTimeOffset Start, int Contact, string Zone)? lastSlide = null;
        engine.GestureFired += gesture =>
        {
            if (gesture.Gesture != GestureKind.Slide || gesture.Binding?.Actions.Count != 1)
                return;
            var key = (gesture.StartedAt, gesture.ContactId, gesture.ZoneId);
            if (lastSlide != key)
            {
                lastSlide = key;
                var mode = practice ? "Practice" : "Control";
                Console.WriteLine($"{mode}: {gesture.ZoneId} → {gesture.Binding.Actions[0].Type}");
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
                        Console.WriteLine($"Using {source} for slide input.");
                    }
                    if (source == entry.DeviceId)
                        engine.ProcessFrame(frame);
                    break;
                case "removed":
                    if (source == entry.DeviceId)
                    {
                        engine.ResetInput();
                        source = null;
                        lastSlide = null;
                    }
                    print(entry);
                    break;
                case "loss":
                    if (entry.DeviceId is null || source == entry.DeviceId)
                        engine.ProcessFrame(null);
                    print(entry);
                    break;
                case "diagnostic":
                    // The existing HID reader reports malformed and discarded packets here.
                    if (source is not null && source == entry.DeviceId)
                        engine.ReportInputFault();
                    print(entry);
                    break;
                case "device":
                    print(entry);
                    break;
            }
        });

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler stop = (_, e) =>
        {
            e.Cancel = true;
            engine.Shutdown();
            cancellation.Cancel();
        };
        Console.CancelKeyPress += stop;
        try
        {
            var mode = paused ? "Paused" : practice ? "Practice" : "Live";
            Console.WriteLine($"{mode} slide control. Press Ctrl+C to stop.");
            reader.Run(cancellation.Token);
        }
        finally
        {
            Console.CancelKeyPress -= stop;
            engine.Shutdown();
            await cursorLock.DisposeAsync();
            await overlay.DisposeAsync();
        }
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
