namespace PadX.Input.Processing;

/// <summary>A HID field discovered on Windows and stored with a capture for portable replay.</summary>
public sealed record HidField(int BitOffset, int BitSize, long LogicalMin, long LogicalMax)
{
    /// <summary>Extracts the unsigned bit pattern from a Windows HID input report.</summary>
    public uint ReadBits(byte[] report)
    {
        uint bits = 0;
        for (var bit = 0; bit < BitSize; bit++)
        {
            var offset = BitOffset + bit;
            bits |= (uint)((report[offset / 8] >> (offset % 8)) & 1) << bit;
        }
        return bits;
    }

    internal long ReadValue(byte[] report, Func<HidField, byte[], uint> read)
    {
        var bits = (long)read(this, report);
        if (LogicalMin < 0 && (bits & (1L << (BitSize - 1))) != 0)
        {
            bits -= 1L << BitSize;
        }

        if (bits < LogicalMin || bits > LogicalMax)
        {
            throw new InvalidDataException($"Value {bits} at bit {BitOffset} is outside [{LogicalMin}, {LogicalMax}].");
        }
        return bits;
    }

    internal bool Fits(int reportLength) =>
        BitOffset >= 8 && BitSize is >= 1 and <= 32 &&
        (long)BitOffset + BitSize <= reportLength * 8L &&
        LogicalMin <= LogicalMax &&
        (LogicalMin >= 0
            ? LogicalMax < (1L << BitSize)
            : LogicalMin >= -(1L << (BitSize - 1)) && LogicalMax < (1L << (BitSize - 1)));
}

public sealed record FingerLayout(HidField Id, HidField X, HidField Y, HidField Tip, HidField Confidence)
{
    internal IEnumerable<HidField> Fields => [Id, X, Y, Tip, Confidence];
}

/// <summary>The contact-bearing fields of one input report ID, in wire order.</summary>
public sealed record ReportLayout(byte ReportId, HidField Count, HidField ScanTime, FingerLayout[] Fingers);

/// <summary>The Windows input report length includes its leading report ID byte, even for ID zero.</summary>
public sealed record DeviceLayout(int ReportLength, ReportLayout[] Reports, byte[]? OtherReportIds = null);
