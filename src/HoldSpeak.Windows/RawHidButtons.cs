using System.Runtime.InteropServices;
using HoldSpeak.Core;

namespace HoldSpeak.Windows;

// One parser per top-level collection. Each report ID updates only its own controls.
internal sealed class RawHidButtons
{
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct Cap
    {
        [FieldOffset(0)] public ushort Page;
        [FieldOffset(2)] public byte Report;
        [FieldOffset(3)] public byte Alias;
        [FieldOffset(4)] public ushort Flags;
        [FieldOffset(6)] public ushort Link;
        [FieldOffset(12)] public byte Range;
        [FieldOffset(15)] public byte Absolute;
        [FieldOffset(18)] public ushort BitSize;
        [FieldOffset(20)] public ushort Count;
        [FieldOffset(40)] public int Min;
        [FieldOffset(44)] public int Max;
        [FieldOffset(56)] public ushort First;
        [FieldOffset(58)] public ushort Last;
    }
    private readonly byte[] descriptor;
    private readonly ushort vendor, product, collectionPage, collection;
    private readonly ushort reportLength;
    private readonly Dictionary<byte, List<Cap>> buttons = [], values = [];
    internal bool HasButtons => buttons.Count + values.Count > 0;

    internal RawHidButtons(byte[] descriptor, ushort vendor, ushort product)
    {
        this.descriptor = descriptor;
        this.vendor = vendor;
        this.product = product;
        var caps = new ushort[32];
        if (HidP_GetCaps(descriptor, caps) < 0) return;
        collection = caps[0]; collectionPage = caps[1]; reportLength = caps[2];
        AddCaps(caps[23], false); AddCaps(caps[24], true);
    }

    private void AddCaps(ushort count, bool isValue)
    {
        if (count is 0 or > 2048) return;
        var caps = new Cap[count];
        int status = isValue ? HidP_GetValueCaps(0, caps, ref count, descriptor) : HidP_GetButtonCaps(0, caps, ref count, descriptor);
        if (status < 0) return;
        for (int i = 0; i < count; i++)
        {
            var cap = caps[i];
            if (cap.Alias != 0 || cap.Absolute == 0 || !(cap.Page is 9 or 12 || cap.Page >= 0xFF00)) continue;
            // Vendor byte arrays carry protocol traffic. Only declared switches can be mapped.
            if (isValue && (cap.Count != 1 || cap.Min != 0 || cap.Max != 1 || cap.BitSize > 8 || cap.Range != 0)) continue;
            if (!isValue && cap.Page >= 0xFF00 && (cap.Flags & 0x102) != 2) continue;
            var groups = isValue ? values : buttons;
            if (!groups.TryGetValue(cap.Report, out var group)) groups[cap.Report] = group = [];
            group.Add(cap);
        }
    }

    internal HashSet<string>? Read(nint report, int length)
    {
        if (length != reportLength || length < 1) return null;
        byte id = Marshal.ReadByte(report);
        bool hasButtons = buttons.TryGetValue(id, out var buttonCaps);
        bool hasValues = values.TryGetValue(id, out var valueCaps);
        if (!hasButtons && !hasValues) return null;
        var current = new HashSet<string>(StringComparer.Ordinal);
        if (buttonCaps != null)
        {
            foreach (var group in buttonCaps.GroupBy(c => (c.Page, c.Link)))
            {
                var (page, link) = group.Key;
                uint capacity = HidP_MaxUsageListLength(0, page, descriptor);
                if (capacity is 0 or > 8192) return null;
                var usages = new ushort[capacity];
                if (HidP_GetUsages(0, page, link, usages, ref capacity, descriptor, report, (uint)length) < 0) return null;
                for (int i = 0; i < capacity; i++)
                {
                    ushort usage = usages[i];
                    if (usage != 0 && group.Any(c => usage >= c.First && usage <= (c.Range == 0 ? c.First : c.Last)))
                        current.Add(MouseSourceCode.Hid(page, usage, vendor, product, collectionPage, collection));
                }
            }
        }
        if (valueCaps != null)
            foreach (var c in valueCaps)
            {
                if (HidP_GetUsageValue(0, c.Page, c.Link, c.First, out uint value, descriptor, report, (uint)length) < 0) return null;
                if (value == 1) current.Add(MouseSourceCode.Hid(c.Page, c.First, vendor, product, collectionPage, collection));
            }
        return current;
    }

    [DllImport("hid.dll")] private static extern int HidP_GetCaps(byte[] pre, [Out] ushort[] caps);
    [DllImport("hid.dll")] private static extern int HidP_GetButtonCaps(int type, [Out] Cap[] caps, ref ushort count, byte[] pre);
    [DllImport("hid.dll")] private static extern int HidP_GetValueCaps(int type, [Out] Cap[] caps, ref ushort count, byte[] pre);
    [DllImport("hid.dll")] private static extern uint HidP_MaxUsageListLength(int type, ushort page, byte[] pre);
    [DllImport("hid.dll")] private static extern int HidP_GetUsages(int type, ushort page, ushort link, [Out] ushort[] list, ref uint count, byte[] pre, nint report, uint length);
    [DllImport("hid.dll")] private static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out uint value, byte[] pre, nint report, uint length);
}
