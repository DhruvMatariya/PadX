using System.Text.Json;
using PadX.Core;

namespace PadX.Input.Processing;

public sealed record TouchpadDevice(string Path, uint VendorId, uint ProductId, uint Version,
    ushort UsagePage, ushort Usage, DeviceLayout? Layout);

public sealed record RawHidReport(int PacketIndex, int PacketCount, int ReportLength, byte[] Bytes);

/// <summary>One event in the versioned JSON Lines capture.</summary>
public sealed record CaptureEvent(
    string Kind,
    DateTimeOffset Timestamp,
    string? DeviceId = null,
    TouchpadDevice? Device = null,
    RawHidReport? Report = null,
    ContactFrame? Frame = null,
    string? Message = null,
    int? Version = null);

public static class CaptureLog
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        MaxDepth = 32,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };
    public const int Version = 1;

    public static void Write(TextWriter output, CaptureEvent entry) =>
        output.WriteLine(JsonSerializer.Serialize(entry, Json));

    private static IEnumerable<string> ReadRecords(TextReader input)
    {
        const int limit = 4 * 1024 * 1024;
        var line = new System.Text.StringBuilder();
        var chunk = new char[4096];
        int read;
        while ((read = input.Read(chunk, 0, chunk.Length)) > 0)
        {
            int start = 0;
            while (start < read)
            {
                var end = Array.IndexOf(chunk, '\n', start, read - start);
                int length = (end < 0 ? read : end) - start;
                if (length > limit - line.Length)
                    throw new InvalidDataException("Capture record exceeds 4 MiB of text.");
                line.Append(chunk, start, length);
                if (end < 0) break;
                yield return line.ToString();
                line.Clear();
                start = end + 1;
            }
        }
        if (line.Length > 0) yield return line.ToString();
    }

    /// <summary>Decodes recorded bytes and rebuilds frames. Previously logged frames are ignored.</summary>
    public static void Replay(TextReader input, Action<CaptureEvent> emit)
    {
        var devices = new Dictionary<string, TouchpadReportReader?>(StringComparer.Ordinal);
        var lineNumber = 0;
        DateTimeOffset timestamp = default;
        foreach (var line in ReadRecords(input))
        {
            lineNumber++;
            CaptureEvent entry;
            try
            {
                entry = JsonSerializer.Deserialize<CaptureEvent>(line, Json)
                    ?? throw new InvalidDataException("Empty event.");
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                throw new InvalidDataException($"Invalid capture event on line {lineNumber}: {ex.Message}", ex);
            }

            if (lineNumber == 1)
            {
                if (entry.Kind != "capture" || entry.Version != Version)
                    throw new InvalidDataException($"Expected a PadX capture header with version {Version}.");
                continue;
            }
            timestamp = entry.Timestamp;
            var id = entry.DeviceId;
            if (id is { Length: > 256 } || id?.Any(char.IsControl) == true)
                throw new InvalidDataException($"Invalid capture device identifier on line {lineNumber}.");
            switch (entry.Kind)
            {
                case "device" when !string.IsNullOrEmpty(id) && entry.Device is not null:
                    if (devices.Remove(id, out var previous))
                        previous?.Reset("the device was registered again");
                    if (devices.Count >= 128)
                        throw new InvalidDataException("Too many simultaneous capture devices.");
                    var layout = entry.Device.Layout;
                    devices[id] = layout is null ? null : new TouchpadReportReader(layout,
                        message => emit(new CaptureEvent("diagnostic", timestamp, id, Message: message)));
                    emit(entry);
                    break;
                case "raw" when !string.IsNullOrEmpty(id) && entry.Report is { Bytes: not null } raw &&
                                devices.TryGetValue(id, out var reader):
                    if (raw.PacketCount < 1 || raw.PacketIndex < 0 || raw.PacketIndex >= raw.PacketCount ||
                        raw.ReportLength != raw.Bytes.Length)
                    {
                        reader?.Reset("invalid raw report metadata");
                        emit(new CaptureEvent("diagnostic", timestamp, id, Message: $"Invalid report metadata on line {lineNumber}."));
                        break;
                    }
                    if (reader?.Process(timestamp, raw.Bytes) is { } frame)
                        emit(new CaptureEvent("frame", frame.Timestamp, id, Frame: frame));
                    break;
                case "loss":
                    foreach (var device in devices)
                    {
                        if (id is null || device.Key == id)
                            device.Value?.Reset(entry.Message ?? "report loss");
                    }
                    emit(entry);
                    break;
                case "removed" when !string.IsNullOrEmpty(id):
                    if (devices.Remove(id, out var removed))
                        removed?.Reset("the device was removed");
                    emit(entry);
                    break;
                case "frame":
                case "diagnostic":
                    break;
                default:
                    throw new InvalidDataException($"Unexpected or incomplete '{entry.Kind}' event on line {lineNumber}.");
            }
        }
        if (lineNumber == 0)
            throw new InvalidDataException("The capture file is empty.");
        foreach (var device in devices.Values)
            device?.Reset("the capture ended");
    }
}
