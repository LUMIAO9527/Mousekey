using System.Globalization;

namespace HoldSpeak.Core;

public static class MouseSourceCode
{
    public static string VirtualKey(int key) => $"key:{key:X2}";
    public static string Button(int button) => $"btn:{button}";
    public static string Hid(ushort page, ushort usage, ushort vendor, ushort product, ushort collectionPage, ushort collection)
    {
        if (page == 9) return Button(usage);
        return page >= 0xFF00
            ? $"hid:{page:X4}:{usage:X4}:{vendor:X4}:{product:X4}:{collectionPage:X4}:{collection:X4}"
            : $"hid:{page:X4}:{usage:X4}";
    }

    public static bool TryVirtualKey(string? code, out int key)
    {
        key = 0;
        return code is { Length: 6 } && code.StartsWith("key:", StringComparison.Ordinal) &&
            int.TryParse(code.AsSpan(4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out key) &&
            key is > 0 and < 255 && code == VirtualKey(key);
    }

    public static bool Valid(MouseSource source)
    {
        string code = source.Code;
        if (source.Button != MouseKey.Extra) return code == "";
        if (string.IsNullOrEmpty(code) || code.Length > 40) return false;
        if (TryVirtualKey(code, out _)) return true;
        if (code.StartsWith("btn:", StringComparison.Ordinal))
            return ushort.TryParse(code.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index > 0 && code == Button(index);
        var fields = code.Split(':');
        if (fields.Length is not (3 or 7) || fields[0] != "hid") return false;
        ushort[] values = new ushort[6];
        for (int i = 1; i < fields.Length; i++)
            if (fields[i].Length != 4 || !ushort.TryParse(fields[i], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out values[i - 1]))
                return false;
        return values[1] > 0 && code == Hid(values[0], values[1], values[2], values[3], values[4], values[5]);
    }
}
