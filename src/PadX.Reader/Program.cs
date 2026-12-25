using System.Globalization;
using PadX.Input.Processing;

if (args is ["--help"] or ["-h"])
{
    PrintUsage();
    return 0;
}

try
{
    if (args is ["replay", var capturePath])
    {
        using var input = File.OpenText(capturePath);
        CaptureLog.Replay(input, Print);
        return 0;
    }

#if WINDOWS
    if (args is [] or ["capture"] or ["capture", _])
    {
        var path = Path.GetFullPath(args.Length == 2
            ? args[1]
            : $"padx-touchpad-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss-fff}.jsonl");
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        using var output = new StreamWriter(stream, bufferSize: 32 * 1024);
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler stop = (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += stop;
        try
        {
            CaptureLog.Write(output, new CaptureEvent("capture", DateTimeOffset.UtcNow, Version: CaptureLog.Version));
            Console.WriteLine($"Capturing Precision Touchpad input to {path}. Press Ctrl+C to stop.");
            var reader = new PadX.Input.RawTouchpadReader(entry =>
            {
                CaptureLog.Write(output, entry);
                Print(entry);
            });
            reader.Run(cancellation.Token);
        }
        finally
        {
            Console.CancelKeyPress -= stop;
        }
        return 0;
    }
#endif

    PrintUsage();
    return 2;
}
catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
    or ArgumentException or System.ComponentModel.Win32Exception)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static void Print(CaptureEvent entry)
{
    var prefix = $"[{entry.Timestamp:O}] {entry.DeviceId ?? "reader"}";
    switch (entry.Kind)
    {
        case "device" when entry.Device is { } device:
            var reports = device.Layout is { } layout
                ? $"{layout.ReportLength} bytes per report, contact report IDs {string.Join(", ", layout.Reports.Select(r => $"0x{r.ReportId:X2}"))}"
                : "no decodable layout";
            Console.WriteLine($"{prefix} VID={device.VendorId:X4} PID={device.ProductId:X4} version={device.Version:X4} {reports}");
            Console.WriteLine(device.Path);
            break;
        case "frame" when entry.Frame is { } frame:
            var contacts = frame.Contacts.Select(contact => string.Create(CultureInfo.InvariantCulture,
                $"id={contact.Id} x={contact.X:F4} y={contact.Y:F4} tip={(contact.IsTipDown ? "down" : "up")} confidence={contact.IsConfident}"));
            Console.WriteLine($"{prefix} {frame.Contacts.Count} contact(s) | {string.Join(" | ", contacts)}");
            break;
        case "removed":
            Console.WriteLine($"{prefix} disconnected.");
            break;
        case "diagnostic":
        case "loss":
            Console.Error.WriteLine($"{prefix} {entry.Message}");
            break;
    }
}

static void PrintUsage()
{
#if WINDOWS
    Console.WriteLine("PadX.Reader capture [capture.jsonl]");
#endif
    Console.WriteLine("PadX.Reader replay <capture.jsonl>");
}
