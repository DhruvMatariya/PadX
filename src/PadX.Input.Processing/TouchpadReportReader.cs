using PadX.Core;

namespace PadX.Input.Processing;

/// <summary>Decodes and assembles reports from one touchpad collection.</summary>
public sealed class TouchpadReportReader
{
    private static readonly TimeSpan ContinuationLimit = TimeSpan.FromMilliseconds(250);
    private readonly DeviceLayout layout;
    private readonly Dictionary<byte, ReportLayout> reports = [];
    private readonly Func<HidField, byte[], uint> read;
    private readonly Action<string> diagnostic;
    private PendingFrame? pending;

    public TouchpadReportReader(DeviceLayout layout, Action<string> diagnostic,
        Func<HidField, byte[], uint>? read = null)
    {
        this.layout = layout;
        this.diagnostic = diagnostic;
        this.read = read ?? ((field, bytes) => field.ReadBits(bytes));
        if (layout.ReportLength is < 2 or > ushort.MaxValue || layout.Reports is not { Length: > 0 })
        {
            throw new InvalidDataException("Invalid touchpad report length or missing report layouts.");
        }

        foreach (var report in layout.Reports)
        {
            if (report is null || report.Fingers is not { Length: > 0 } ||
                report.Fingers.Any(finger => finger is null) ||
                !reports.TryAdd(report.ReportId, report))
            {
                throw new InvalidDataException("Invalid report layout or duplicate report ID.");
            }

            var fields = report.Fingers.SelectMany(finger => finger.Fields)
                .Append(report.Count).Append(report.ScanTime).OrderBy(field => field?.BitOffset).ToArray();
            var end = 8;
            foreach (var field in fields)
            {
                if (field is null || !field.Fits(layout.ReportLength) || field.BitOffset < end)
                {
                    throw new InvalidDataException($"Invalid or overlapping fields in report ID {report.ReportId}.");
                }
                end = field.BitOffset + field.BitSize;
            }

            if (report.Count.LogicalMin != 0 || report.Count.LogicalMax is < 1 or > ushort.MaxValue ||
                report.ScanTime.LogicalMin != 0 ||
                report.Fingers.Any(f => f.Id.LogicalMin < 0 || f.Id.LogicalMax > int.MaxValue ||
                    f.X.LogicalMin == f.X.LogicalMax || f.Y.LogicalMin == f.Y.LogicalMax ||
                    f.Tip.LogicalMin != 0 || f.Tip.LogicalMax != 1 ||
                    f.Confidence.LogicalMin != 0 || f.Confidence.LogicalMax != 1))
            {
                throw new InvalidDataException($"Unsupported logical bounds in report ID {report.ReportId}.");
            }
        }
    }

    public ContactFrame? Process(DateTimeOffset timestamp, byte[] bytes)
    {
        try
        {
            if (bytes.Length != layout.ReportLength)
            {
                throw new InvalidDataException($"Expected {layout.ReportLength} HID report bytes, got {bytes.Length}.");
            }
            if (!reports.TryGetValue(bytes[0], out var report))
            {
                // A collection can have other input IDs alongside its contact report.
                if (layout.OtherReportIds?.Contains(bytes[0]) == true)
                    return null;
                throw new InvalidDataException($"Unknown HID input report ID 0x{bytes[0]:X2}.");
            }

            var count = (int)report.Count.ReadValue(bytes, read);
            var scan = report.ScanTime.ReadValue(bytes, read);
            if (count > 0)
            {
                Reset("a new contact count arrived");
                pending = new PendingFrame(timestamp, scan, count);
            }
            else if (pending is null)
            {
                // A standalone zero can be a button-only report or an orphaned continuation.
                if (report.Fingers.Any(finger => finger.Tip.ReadValue(bytes, read) != 0))
                {
                    diagnostic("Zero-count report with a tip down and no matching frame start.");
                }
                return null;
            }
            else if (pending.ScanTime != scan || timestamp < pending.Timestamp ||
                     timestamp - pending.Timestamp > ContinuationLimit)
            {
                Reset("the continuation had a different scan time or arrived too late");
                return null;
            }

            var take = Math.Min(pending.Count - pending.Contacts.Count, report.Fingers.Length);
            for (var i = 0; i < take; i++)
            {
                var finger = report.Fingers[i];
                var id = (int)finger.Id.ReadValue(bytes, read);
                if (!pending.AddId(id))
                {
                    throw new InvalidDataException($"Duplicate contact ID {id} in one frame.");
                }
                pending.Contacts.Add(new Contact(id,
                    Normalize(finger.X, bytes), Normalize(finger.Y, bytes),
                    finger.Tip.ReadValue(bytes, read) != 0, finger.Confidence.ReadValue(bytes, read) != 0));
            }

            if (pending.Contacts.Count != pending.Count)
            {
                return null;
            }
            var frame = new ContactFrame(pending.Timestamp, pending.Contacts.AsReadOnly());
            pending = null;
            return frame;
        }
        catch (InvalidDataException ex)
        {
            Reset("a malformed report arrived");
            diagnostic(ex.Message);
            return null;
        }
    }

    /// <summary>Discards a pending frame after loss, disconnection, or end of capture.</summary>
    public void Reset(string reason)
    {
        if (pending is not { } frame)
        {
            return;
        }
        pending = null;
        diagnostic($"Discarded incomplete frame (scan {frame.ScanTime}, {frame.Contacts.Count}/{frame.Count} contacts): {reason}.");
    }

    private double Normalize(HidField field, byte[] bytes) =>
        (double)(field.ReadValue(bytes, read) - field.LogicalMin) / (field.LogicalMax - field.LogicalMin);

    private sealed record PendingFrame(DateTimeOffset Timestamp, long ScanTime, int Count)
    {
        public List<Contact> Contacts { get; } = [];
        private ulong ids;
        private HashSet<int>? largerIds;

        public bool AddId(int id)
        {
            if ((uint)id >= 64)
                return (largerIds ??= []).Add(id);
            ulong bit = 1UL << id;
            if ((ids & bit) != 0)
                return false;
            ids |= bit;
            return true;
        }
    }
}
