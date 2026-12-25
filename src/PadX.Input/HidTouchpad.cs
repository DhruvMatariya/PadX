using PadX.Input.Processing;
using static PadX.Input.HidNative;

namespace PadX.Input;

internal sealed unsafe class HidTouchpad
{
    internal const ushort Digitizers = 0x0D;
    internal const ushort Touchpad = 0x05;
    private const ushort Desktop = 0x01;
    private const ushort Finger = 0x22;
    private const ushort Count = 0x54;
    private const ushort ScanTime = 0x56;
    private readonly byte[] preparsedData;
    private readonly Dictionary<(byte ReportId, HidField Field), Usage> usages = [];

    internal DeviceLayout Layout { get; }

    internal HidTouchpad(byte[] preparsedData)
    {
        this.preparsedData = preparsedData;
        fixed (byte* data = preparsedData)
        {
            Check(HidP_GetCaps(data, out var caps), "GetCaps");
            if (caps.UsagePage != Digitizers || caps.Usage != Touchpad || caps.InputLength < 2)
                throw new InvalidDataException("The HID collection is not a Precision Touchpad input collection.");

            var (values, buttons, nodes) = Describe(data, caps);
            var reportIds = values.Where(v => v.IsAlias == 0 && v.Page == Digitizers &&
                v.Link == 0 && v.Matches(Digitizers, Count, 0, v.ReportId))
                .Select(v => v.ReportId).Distinct().ToArray();
            var reports = new List<ReportLayout>();
            foreach (var id in reportIds)
            {
                var links = Enumerable.Range(1, Math.Max(0, nodes.Length - 1))
                    .Where(i => nodes[i].Page == Digitizers && nodes[i].Usage == Finger &&
                        (nodes[i].Flags & 0x100) == 0)
                    .Select(i => (ushort)i)
                    .Where(link => values.Any(v => v.ReportId == id && v.Link == link) ||
                                   buttons.Any(b => b.ReportId == id && b.Link == link))
                    .ToArray();
                if (links.Length == 0)
                    continue;

                var fingers = new List<FingerLayout>();
                foreach (var link in links)
                {
                    fingers.Add(new FingerLayout(
                        Field(Digitizers, 0x51, link), Field(Desktop, 0x30, link, allowArray: true),
                        Field(Desktop, 0x31, link, allowArray: true), Field(Digitizers, 0x42, link, button: true),
                        Field(Digitizers, 0x47, link, button: true)));
                }

                reports.Add(new ReportLayout(id, Field(Digitizers, Count, 0), Field(Digitizers, ScanTime, 0),
                    fingers.OrderBy(f => f.FieldsOffset()).ToArray()));

                HidField Field(ushort page, ushort usage, ushort link, bool button = false, bool allowArray = false)
                {
                    // Local functions cannot capture a fixed pointer. The byte array remains pinned
                    // for each native call made by DiscoverField.
                    return DiscoverField(values, buttons, id, caps.InputLength, page, usage, link, button, allowArray);
                }
            }

            if (reports.Count == 0)
                throw new InvalidDataException("Missing contact-count and finger capabilities in the HID input reports.");
            var otherIds = values.Select(v => v.ReportId).Concat(buttons.Select(b => b.ReportId))
                .Distinct().Except(reports.Select(r => r.ReportId)).ToArray();
            Layout = new DeviceLayout(caps.InputLength, reports.ToArray(), otherIds);
        }
    }

    internal uint ReadField(HidField field, byte[] report)
    {
        fixed (byte* data = preparsedData)
        {
            return Read(usages[(report[0], field)], report, data);
        }
    }

    private HidField DiscoverField(ValueCaps[] values, ButtonCaps[] buttons, byte id, ushort length,
        ushort page, ushort usageId, ushort link, bool isButton, bool allowArray)
    {
        var candidates = values.Where(v => v.Matches(page, usageId, link, id)).ToArray();
        var buttonCandidates = isButton ? buttons.Count(b => b.Matches(page, usageId, link, id)) : 0;
        if (candidates.Length + buttonCandidates != 1)
            throw new InvalidDataException($"Missing or ambiguous HID field for report {id}, page 0x{page:X2}, usage 0x{usageId:X2}, link {link}.");

        var cap = candidates.SingleOrDefault();
        var size = isButton && candidates.Length == 0 ? 1 : cap.BitSize;
        var array = candidates.Length > 0 && cap.IsRange == 0 && cap.ReportCount > 1;
        var arrayLength = array ? (size * (long)cap.ReportCount + 7) / 8 : 0;
        if (size is < 1 or > 32 || (array && (!allowArray || arrayLength > length)))
            throw new InvalidDataException($"Unsupported HID field width or array for usage 0x{usageId:X2} in report {id}.");

        var usage = new Usage(page, usageId, link, size, buttonCandidates == 1, (ushort)arrayLength);
        fixed (byte* data = preparsedData)
        {
            var before = EmptyReport(id, length, data);
            var after = (byte[])before.Clone();
            if (!usage.Button)
                SetProbe(usage, before, 0, data);
            SetProbe(usage, after, Mask(size), data);

            var start = -1;
            var changed = 0;
            for (var bit = 8; bit < length * 8; bit++)
            {
                if (((before[bit / 8] ^ after[bit / 8]) & (1 << (bit % 8))) == 0)
                    continue;
                if (start < 0)
                    start = bit;
                if (bit != start + changed++)
                    throw new InvalidDataException($"Noncontiguous bit layout for {usage} in report {id}.");
            }
            if (changed != size)
                throw new InvalidDataException($"Could not locate the {size} bits for {usage} in report {id}.");

            long max = usage.Button ? 1 : cap.LogicalMax;
            if (!usage.Button && cap.LogicalMin >= 0 && cap.LogicalMax < 0)
                max = (uint)cap.LogicalMax & Mask(size);
            var field = new HidField(start, size, usage.Button ? 0 : cap.LogicalMin, max);
            usages[(id, field)] = usage;
            return field;
        }
    }
}

internal static class FingerLayoutOrder
{
    internal static int FieldsOffset(this FingerLayout finger) =>
        Math.Min(Math.Min(finger.Id.BitOffset, finger.X.BitOffset),
            Math.Min(finger.Y.BitOffset, Math.Min(finger.Tip.BitOffset, finger.Confidence.BitOffset)));
}
