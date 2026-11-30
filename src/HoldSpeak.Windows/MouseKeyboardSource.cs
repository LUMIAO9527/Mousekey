using HoldSpeak.Core;

namespace HoldSpeak.Windows;

public static class MouseKeyboardSource
{
    public static bool TryMatch(int vk, bool driverGenerated, out MouseSource source)
    {
        if (vk is >= 0x7C and <= 0x87)
        {
            source = new(MouseKey.F13 + vk - 0x7C);
            return true;
        }
        // Dedicated function, browser and media keys have the same identity on each mouse.
        // Printable keys emitted by a software driver are distinct from ordinary physical typing.
        if (vk is >= 0x70 and <= 0x7B or >= 0xA6 and <= 0xB7 ||
            driverGenerated && vk is >= 0x20 and < 0xFF && vk is not (>= 0xA0 and <= 0xA5))
        {
            source = new(MouseKey.Extra, MouseSourceCode.VirtualKey(vk));
            return true;
        }
        source = default;
        return false;
    }
}
