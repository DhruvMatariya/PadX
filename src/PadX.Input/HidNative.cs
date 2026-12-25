using System.Runtime.InteropServices;

namespace PadX.Input;

internal static unsafe class HidNative
{
    private const string Hid = "hid.dll";
    private const int Input = 0;
    private const int Success = 0x00110000;

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    internal struct Caps
    {
        [FieldOffset(0)] public ushort Usage;
        [FieldOffset(2)] public ushort UsagePage;
        [FieldOffset(4)] public ushort InputLength;
        [FieldOffset(44)] public ushort LinkCount;
        [FieldOffset(46)] public ushort InputButtonCount;
        [FieldOffset(48)] public ushort InputValueCount;
    }

    // The usage/range union starts at the same offset in both native capability structures.
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    internal struct ValueCaps
    {
        [FieldOffset(0)] public ushort Page;
        [FieldOffset(2)] public byte ReportId;
        [FieldOffset(3)] public byte IsAlias;
        [FieldOffset(6)] public ushort Link;
        [FieldOffset(12)] public byte IsRange;
        [FieldOffset(18)] public ushort BitSize;
        [FieldOffset(20)] public ushort ReportCount;
        [FieldOffset(40)] public int LogicalMin;
        [FieldOffset(44)] public int LogicalMax;
        [FieldOffset(56)] public ushort UsageMin;
        [FieldOffset(58)] public ushort UsageMax;

        public readonly bool Matches(ushort page, ushort usage, ushort link, byte id) =>
            IsAlias == 0 && Page == page && Link == link && ReportId == id &&
            usage >= UsageMin && usage <= (IsRange != 0 ? UsageMax : UsageMin);
    }

    [StructLayout(LayoutKind.Explicit, Size = 72)]
    internal struct ButtonCaps
    {
        [FieldOffset(0)] public ushort Page;
        [FieldOffset(2)] public byte ReportId;
        [FieldOffset(3)] public byte IsAlias;
        [FieldOffset(6)] public ushort Link;
        [FieldOffset(12)] public byte IsRange;
        [FieldOffset(56)] public ushort UsageMin;
        [FieldOffset(58)] public ushort UsageMax;

        public readonly bool Matches(ushort page, ushort usage, ushort link, byte id) =>
            IsAlias == 0 && Page == page && Link == link && ReportId == id &&
            usage >= UsageMin && usage <= (IsRange != 0 ? UsageMax : UsageMin);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LinkNode
    {
        public ushort Usage, Page, Parent, NumberOfChildren, NextSibling, FirstChild;
        public uint Flags;
        public nint UserContext;
    }

    [DllImport(Hid)] internal static extern int HidP_GetCaps(byte* data, out Caps caps);
    [DllImport(Hid)] private static extern int HidP_GetValueCaps(int type, ValueCaps* caps, ref ushort count, byte* data);
    [DllImport(Hid)] private static extern int HidP_GetButtonCaps(int type, ButtonCaps* caps, ref ushort count, byte* data);
    [DllImport(Hid)] private static extern int HidP_GetLinkCollectionNodes(LinkNode* nodes, ref uint count, byte* data);
    [DllImport(Hid)] private static extern int HidP_InitializeReportForID(int type, byte id, byte* data, byte* report, uint length);
    [DllImport(Hid)] private static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out uint value, byte* data, byte* report, uint length);
    [DllImport(Hid)] private static extern int HidP_SetUsageValue(int type, ushort page, ushort link, ushort usage, uint value, byte* data, byte* report, uint length);
    [DllImport(Hid)] private static extern int HidP_GetUsageValueArray(int type, ushort page, ushort link, ushort usage, byte* values, ushort valuesLength, byte* data, byte* report, uint length);
    [DllImport(Hid)] private static extern int HidP_SetUsageValueArray(int type, ushort page, ushort link, ushort usage, byte* values, ushort valuesLength, byte* data, byte* report, uint length);
    [DllImport(Hid)] private static extern uint HidP_MaxUsageListLength(int type, ushort page, byte* data);
    [DllImport(Hid)] private static extern int HidP_GetUsages(int type, ushort page, ushort link, ushort* usages, ref uint count, byte* data, byte* report, uint length);
    [DllImport(Hid)] private static extern int HidP_SetUsages(int type, ushort page, ushort link, ushort* usages, ref uint count, byte* data, byte* report, uint length);

    internal static (ValueCaps[], ButtonCaps[], LinkNode[]) Describe(byte* data, Caps caps)
    {
        var valueCount = caps.InputValueCount;
        var buttonCount = caps.InputButtonCount;
        uint linkCount = caps.LinkCount;
        var values = new ValueCaps[valueCount];
        var buttons = new ButtonCaps[buttonCount];
        var nodes = new LinkNode[linkCount];
        fixed (ValueCaps* v = values)
        fixed (ButtonCaps* b = buttons)
        fixed (LinkNode* l = nodes)
        {
            if (valueCount > 0)
                Check(HidP_GetValueCaps(Input, v, ref valueCount, data), "GetValueCaps");
            if (buttonCount > 0)
                Check(HidP_GetButtonCaps(Input, b, ref buttonCount, data), "GetButtonCaps");
            if (linkCount > 0)
                Check(HidP_GetLinkCollectionNodes(l, ref linkCount, data), "GetLinkCollectionNodes");
        }
        return (values[..valueCount], buttons[..buttonCount], nodes[..(int)linkCount]);
    }

    internal static byte[] EmptyReport(byte id, int length, byte* data)
    {
        var bytes = new byte[length];
        fixed (byte* report = bytes)
        {
            Check(HidP_InitializeReportForID(Input, id, data, report, (uint)length), "InitializeReportForID");
        }
        return bytes;
    }

    internal static uint Read(Usage usage, byte[] bytes, byte* data)
    {
        fixed (byte* report = bytes)
        {
            if (usage.Button)
            {
                var count = HidP_MaxUsageListLength(Input, usage.Page, data);
                if (count == 0 || count > ushort.MaxValue)
                    throw new InvalidDataException($"Invalid button usage capacity for {usage}.");
                Span<ushort> usages = count <= 128 ? stackalloc ushort[(int)count] : new ushort[count];
                usages.Clear();
                fixed (ushort* list = usages)
                {
                    Check(HidP_GetUsages(Input, usage.Page, usage.Link, list, ref count, data, report, (uint)bytes.Length),
                        $"GetUsages ({usage})");
                }
                return usages[..(int)count].Contains(usage.Id) ? 1u : 0u;
            }

            if (usage.ArrayLength > 0)
            {
                Span<byte> values = usage.ArrayLength <= 128
                    ? stackalloc byte[usage.ArrayLength] : new byte[usage.ArrayLength];
                fixed (byte* buffer = values)
                {
                    Check(HidP_GetUsageValueArray(Input, usage.Page, usage.Link, usage.Id, buffer, usage.ArrayLength,
                        data, report, (uint)bytes.Length), $"GetUsageValueArray ({usage})");
                }
                uint first = 0;
                for (var i = 0; i < (usage.BitSize + 7) / 8; i++)
                    first |= (uint)values[i] << (i * 8);
                return first & Mask(usage.BitSize);
            }

            Check(HidP_GetUsageValue(Input, usage.Page, usage.Link, usage.Id, out var value,
                data, report, (uint)bytes.Length), $"GetUsageValue ({usage})");
            return value & Mask(usage.BitSize);
        }
    }

    internal static void SetProbe(Usage usage, byte[] bytes, uint value, byte* data)
    {
        fixed (byte* report = bytes)
        {
            if (usage.Button)
            {
                ushort id = usage.Id;
                uint count = 1;
                Check(HidP_SetUsages(Input, usage.Page, usage.Link, &id, ref count, data, report, (uint)bytes.Length),
                    $"SetUsages ({usage})");
            }
            else if (usage.ArrayLength > 0)
            {
                var values = new byte[usage.ArrayLength];
                for (var i = 0; i < (usage.BitSize + 7) / 8; i++)
                    values[i] = (byte)(value >> (8 * i));
                fixed (byte* buffer = values)
                {
                    Check(HidP_SetUsageValueArray(Input, usage.Page, usage.Link, usage.Id, buffer, usage.ArrayLength,
                        data, report, (uint)bytes.Length), $"SetUsageValueArray ({usage})");
                }
            }
            else
            {
                Check(HidP_SetUsageValue(Input, usage.Page, usage.Link, usage.Id, value, data, report, (uint)bytes.Length),
                    $"SetUsageValue ({usage})");
            }
        }
    }

    internal static uint Mask(int bitSize) => uint.MaxValue >> (32 - bitSize);

    internal static void Check(int status, string operation)
    {
        if (status != Success)
            throw new InvalidDataException($"HidP_{operation} returned 0x{status:X8}.");
    }

    internal readonly record struct Usage(ushort Page, ushort Id, ushort Link, int BitSize,
        bool Button = false, ushort ArrayLength = 0)
    {
        public override string ToString() => $"page 0x{Page:X2}, usage 0x{Id:X2}, link {Link}";
    }
}
