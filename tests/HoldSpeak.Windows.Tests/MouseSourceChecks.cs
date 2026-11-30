using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using HoldSpeak.Compact;
using HoldSpeak.Windows;

namespace HoldSpeak.Windows.Tests;

internal static class MouseSourceChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var monitor = new Rectangle(-1920, -200, 1920, 1200);
        var work = new Rectangle(-1920, -200, 1920, 1150);
        var size = new Size(294, 294);
        var p = TrayPlacement.Origin(monitor, work, new(-84,950,44,50), size, 10);
        check(p.X == -294 && p.Y + size.Height == 940, "tray popup stays above the icon on a negative-origin high-DPI monitor");
        foreach (var (area, icon) in new[] {
            (new Rectangle(50,0,950,800),new Rectangle(0,690,50,42)),
            (new Rectangle(0,0,950,800),new Rectangle(950,30,50,42)),
            (new Rectangle(0,50,1000,750),new Rectangle(500,0,42,50)) })
        {
            p = TrayPlacement.Origin(new(0,0,1000,800),area,icon,new(168,168),6);
            check(area.Contains(new Rectangle(p,new(168,168))) &&
                (p.X == area.Left + 6 || p.X + 168 == area.Right - 6 || p.Y == area.Top + 6), "side/top taskbar positions popup beside the icon");
        }

        var edges = new List<(string, SourceEdge)>();
        var state = new RawButtonState((c,e) => edges.Add((c,e)));
        state.Update(101, 1, ["btn:7"]); state.Update(101, 1, ["btn:7"]);
        state.Update(202, 1, ["btn:7"]); state.Update(101, 2, ["btn:8"]);
        state.Update(101, 1, []); state.Remove(101); state.Update(202, 1, []);
        check(edges.SequenceEqual(new[]{("btn:7",SourceEdge.Down),("btn:8",SourceEdge.Down),
            ("btn:8",SourceEdge.Removed),("btn:7",SourceEdge.Up)}),"independent report IDs, repeated packets, unplug, and identical buttons on two mice");
        check(MouseKeyboardSource.TryMatch(0xB3,false,out var media) && media.Code=="key:B3" &&
            !MouseKeyboardSource.TryMatch(0x41,false,out _) && MouseKeyboardSource.TryMatch(0x41,true,out _),
            "media and driver-generated sources preserve physical printable keys");

        string? descriptor = Environment.GetEnvironmentVariable("HOLDSPEAK_TEST_HID_DESCRIPTOR");
        if (descriptor == null) return;
        var bytes = File.ReadAllBytes(descriptor);
        var parser = new RawHidButtons(bytes, 0x046D, 0xC547);
        var caps = new ushort[32];
        check(HidP_GetCaps(bytes,caps)>=0 && parser.HasButtons,"attached mouse consumer descriptor is accepted by the product parser");
        var report = Marshal.AllocHGlobal(caps[2]);
        try
        {
            ushort[] usage = [0xE9]; uint count = 1;
            int init = HidP_InitializeReportForID(0,3,bytes,report,caps[2]);
            int set = HidP_SetUsages(0,12,0,usage,ref count,bytes,report,caps[2]);
            check(init>=0 && set>=0 && parser.Read(report,caps[2])?.SetEquals(["hid:000C:00E9"])==true,
                "Windows HID parser decodes a generated press using the attached receiver descriptor");
            HidP_InitializeReportForID(0,3,bytes,report,caps[2]);
            check(parser.Read(report,caps[2])?.Count==0,"empty consumer report releases the same control");
        }
        finally { Marshal.FreeHGlobal(report); }
    }

    [DllImport("hid.dll")] private static extern int HidP_GetCaps(byte[] pre, [Out] ushort[] caps);
    [DllImport("hid.dll")] private static extern int HidP_InitializeReportForID(int type, byte id, byte[] pre, nint report, int size);
    [DllImport("hid.dll")] private static extern int HidP_SetUsages(int type, ushort page, ushort link, ushort[] usages, ref uint length, byte[] pre, nint report, int size);
}
