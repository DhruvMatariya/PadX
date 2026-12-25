using PadX.Core;
using PadX.Input.Processing;
using Xunit;

namespace PadX.Core.Tests;

public sealed class TouchpadReportTests
{
    private static readonly DateTimeOffset Captured = DateTimeOffset.Parse("2026-01-01T12:00:00Z");

    [Fact]
    public void ParallelReportUsesTheCountAndPreservesTipAndConfidence()
    {
        var diagnostics = new List<string>();
        var reader = Reader(diagnostics);
        var frame = reader.Process(Captured, Report(2, 123,
            (2, -1000, 1000, true, true), (4, 1000, 500, false, false)));

        Assert.NotNull(frame);
        Assert.Equal(Captured, frame.Timestamp);
        Assert.Equal(new Contact(2, 0, 1, true, true), frame.Contacts[0]);
        Assert.Equal(new Contact(4, 1, 0.5, false, false), frame.Contacts[1]);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void HybridFrameWaitsForAllContactsAndSkipsFinalPadding()
    {
        var diagnostics = new List<string>();
        var reader = Reader(diagnostics);
        Assert.Null(reader.Process(Captured, Report(5, 65535,
            (0, 0, 0, true, true), (1, 0, 0, true, true))));
        Assert.Null(reader.Process(Captured.AddMilliseconds(1), Report(0, 65535,
            (2, 0, 0, true, true), (3, 0, 0, true, true))));
        var frame = reader.Process(Captured.AddMilliseconds(2), Report(0, 65535,
            (4, 0, 0, false, true), (4, 0, 4095, true, true)));

        Assert.NotNull(frame);
        Assert.Equal(Captured, frame.Timestamp);
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, frame.Contacts.Select(contact => contact.Id));
        Assert.False(frame.Contacts[4].IsTipDown);
        Assert.Empty(diagnostics);
        Assert.NotNull(reader.Process(Captured.AddMilliseconds(3), Report(1, 0, (1, 0, 0, true, true))));
    }

    [Theory]
    [InlineData(8, 1)]
    [InlineData(7, 251)]
    public void DifferentScanOrLateContinuationCannotCompleteAFrame(int scan, int elapsed)
    {
        var diagnostics = new List<string>();
        var reader = Reader(diagnostics);
        Assert.Null(reader.Process(Captured, Report(3, 7, (1, 0, 0, true, true), (2, 0, 0, true, true))));
        Assert.Null(reader.Process(Captured.AddMilliseconds(elapsed), Report(0, scan, (3, 0, 0, true, true))));
        Assert.Contains("2/3", Assert.Single(diagnostics));
    }

    [Fact]
    public void ANewStartReplacesAnIncompleteFrame()
    {
        var diagnostics = new List<string>();
        var reader = Reader(diagnostics);
        Assert.Null(reader.Process(Captured, Report(3, 7, (1, 0, 0, true, true), (2, 0, 0, true, true))));
        var frame = reader.Process(Captured.AddMilliseconds(1), Report(1, 8, (4, 0, 0, true, true)));
        Assert.NotNull(frame);
        Assert.Equal(4, Assert.Single(frame.Contacts).Id);
        Assert.Contains("new contact count", Assert.Single(diagnostics));
    }

    [Fact]
    public void ZeroCountAloneDoesNotEmitAFrame()
    {
        var diagnostics = new List<string>();
        var reader = Reader(diagnostics);
        Assert.Null(reader.Process(Captured, Report(0, 7)));
        Assert.Empty(diagnostics);
        Assert.Null(reader.Process(Captured, Report(0, 7, (1, 0, 0, true, true))));
        Assert.Contains("no matching frame start", Assert.Single(diagnostics));
    }

    [Theory]
    [InlineData("length")]
    [InlineData("report ID")]
    [InlineData("count")]
    [InlineData("coordinate")]
    [InlineData("duplicate")]
    public void MalformedReportsDiscardThePendingFrame(string error)
    {
        var diagnostics = new List<string>();
        var reader = Reader(diagnostics);
        Assert.Null(reader.Process(Captured, Report(3, 7, (1, 0, 0, true, true), (2, 0, 0, true, true))));
        var bytes = error switch
        {
            "length" => Report(0, 7)[..^1],
            "report ID" => new byte[12],
            "count" => Report(6, 7),
            "coordinate" => Report(0, 7, (3, 0, 1100, true, true)),
            _ => Report(0, 7, (2, 0, 0, true, true))
        };
        Assert.Null(reader.Process(Captured, bytes));
        Assert.Null(reader.Process(Captured, Report(0, 7, (3, 0, 0, true, true))));
        Assert.Equal(3, diagnostics.Count);
        Assert.Contains("2/3", diagnostics[0]);
    }

    [Fact]
    public void ReplayDecodesCapturedBytesAndKeepsDevicesSeparate()
    {
        // Synthetic wire-format fixture. It verifies replay, not Windows hardware support.
        using var log = new StringWriter();
        var device = new TouchpadDevice("synthetic-test", 0, 0, 0, 0x0D, 0x05, Layout());
        CaptureLog.Write(log, new CaptureEvent("capture", Captured, Version: CaptureLog.Version));
        CaptureLog.Write(log, new CaptureEvent("device", Captured, "a", Device: device));
        CaptureLog.Write(log, new CaptureEvent("device", Captured, "b", Device: device));
        WriteReport("a", Report(3, 9, (1, 0, 500, true, true), (2, 0, 0, true, true)));
        WriteReport("b", Report(1, 9, (4, 0, 0, false, false)));
        CaptureLog.Write(log, new CaptureEvent("frame", Captured, "a", Frame: new ContactFrame(Captured, [])));
        WriteReport("a", Report(0, 9, (3, 0, 0, true, true)));
        WriteReport("b", Report(3, 10, (5, 0, 0, true, true), (6, 0, 0, true, true)));
        CaptureLog.Write(log, new CaptureEvent("removed", Captured, "b"));
        WriteReport("a", Report(3, 10, (5, 0, 0, true, true), (6, 0, 0, true, true)));

        var entries = new List<CaptureEvent>();
        CaptureLog.Replay(new StringReader(log.ToString()), entries.Add);
        var frames = entries.Where(entry => entry.Kind == "frame").ToArray();
        Assert.Equal(new[] { "b", "a" }, frames.Select(entry => entry.DeviceId));
        Assert.Equal(new Contact(4, 0.5, 0, false, false), Assert.Single(frames[0].Frame!.Contacts));
        Assert.Equal(new[] { 1, 2, 3 }, frames[1].Frame!.Contacts.Select(c => c.Id));
        Assert.Contains(entries, entry => entry.Kind == "diagnostic" && entry.Message!.Contains("device was removed"));
        Assert.Contains(entries, entry => entry.Kind == "diagnostic" && entry.Message!.Contains("capture ended"));

        void WriteReport(string id, byte[] bytes) => CaptureLog.Write(log, new CaptureEvent("raw",
            Captured, id, Report: new RawHidReport(0, 1, bytes.Length, bytes)));
    }

    [Fact]
    public void RebuiltFramesCanDriveTheGestureRecognizer()
    {
        using var log = new StringWriter();
        var device = new TouchpadDevice("synthetic-test", 0, 0, 0, 0x0D, 0x05, Layout());
        CaptureLog.Write(log, new CaptureEvent("capture", Captured, Version: CaptureLog.Version));
        CaptureLog.Write(log, new CaptureEvent("device", Captured, "a", Device: device));
        WriteReport(0, Report(1, 1, (4, -800, 100, true, true)));
        WriteReport(20, Report(1, 2, (4, -680, 100, true, true)));
        WriteReport(40, Report(1, 3, (4, -680, 100, false, true)));

        var recognizer = new GestureRecognizer([new Zone("top", 0, 0, 1, 0.2)]);
        var gestures = new List<GestureEvent>();
        CaptureLog.Replay(new StringReader(log.ToString()), entry =>
        {
            if (entry.Frame is { } frame)
                gestures.AddRange(recognizer.ProcessFrame(frame));
        });

        var slide = Assert.Single(gestures);
        Assert.Equal(GestureKind.Slide, slide.Gesture);
        Assert.Equal(GestureDirection.Right, slide.Direction);
        Assert.Equal("top", slide.ZoneId);
        Assert.Equal(4, slide.ContactId);
        Assert.Equal(0.06, slide.Delta, 10);
        Assert.Equal(Captured.AddMilliseconds(20), slide.EndedAt);

        void WriteReport(int milliseconds, byte[] bytes) => CaptureLog.Write(log, new CaptureEvent("raw",
            Captured.AddMilliseconds(milliseconds), "a", Report: new RawHidReport(0, 1, bytes.Length, bytes)));
    }

    [Fact]
    public void ReplayRejectsInvalidCaptureFiles()
    {
        Assert.Throws<InvalidDataException>(() => CaptureLog.Replay(new StringReader(""), _ => { }));
        Assert.Throws<InvalidDataException>(() => CaptureLog.Replay(new StringReader("{\"kind\":\"capture\",\"version\":99}"), _ => { }));
    }

    private static TouchpadReportReader Reader(List<string> diagnostics) => new(Layout(), diagnostics.Add);

    private static DeviceLayout Layout() =>
        new(12, [new ReportLayout(8, new HidField(8, 8, 0, 5),
            new HidField(16, 16, 0, 65535), [Finger(32), Finger(64)])]);

    private static FingerLayout Finger(int start) => new(
        new HidField(start, 5, 0, 31), new HidField(start + 7, 12, -1000, 1000),
        new HidField(start + 19, 12, 0, 1000), new HidField(start + 5, 1, 0, 1),
        new HidField(start + 6, 1, 0, 1));

    private static byte[] Report(int count, int scan, params (int Id, int X, int Y, bool Tip, bool Confidence)[] slots)
    {
        var bytes = new byte[12];
        bytes[0] = 8;
        bytes[1] = (byte)count;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)scan);
        for (var index = 0; index < slots.Length; index++)
        {
            var (id, x, y, tip, confidence) = slots[index];
            var word = (uint)(id | (tip ? 32 : 0) | (confidence ? 64 : 0) |
                ((x & 0xFFF) << 7) | (y << 19));
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4 + index * 4), word);
        }
        return bytes;
    }
}
