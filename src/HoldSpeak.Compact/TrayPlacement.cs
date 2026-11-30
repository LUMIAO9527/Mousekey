using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Forms = System.Windows.Forms;

namespace HoldSpeak.Compact;

internal static class TrayPlacement
{
    // WPF sizes the window in DIPs when the destination monitor changes.
    private const uint MoveOnly = 0x0001 | 0x0004 | 0x0010; // SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE
    internal static Rectangle IconBounds()
    {
        var pointer = Forms.Cursor.Position;
        try
        {
            var item = AutomationElement.FromPoint(new System.Windows.Point(pointer.X, pointer.Y));
            for (int i = 0; item != null && i < 5; i++, item = TreeWalker.ControlViewWalker.GetParent(item))
            {
                if (item.Current.Name != "HoldSpeak") continue;
                var box = item.Current.BoundingRectangle;
                if (box.Width > 0 && box.Height > 0 && box.Width <= 192 && box.Height <= 192)
                    return Rectangle.FromLTRB((int)box.Left, (int)box.Top, (int)box.Right, (int)box.Bottom);
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException) { }
        return new Rectangle(pointer.X, pointer.Y, 1, 1);
    }

    internal static Point Origin(Rectangle monitor, Rectangle work, Rectangle anchor, Size size, int gap)
    {
        int cx = anchor.Left + anchor.Width / 2, cy = anchor.Top + anchor.Height / 2;
        int x = cx - size.Width / 2, y = anchor.Top - gap - size.Height;
        if (work.Left > monitor.Left && cx < work.Left) { x = work.Left + gap; y = cy - size.Height / 2; }
        else if (work.Right < monitor.Right && cx >= work.Right) { x = work.Right - size.Width - gap; y = cy - size.Height / 2; }
        else if (work.Top > monitor.Top && cy < work.Top || y < work.Top && cy < work.Top + work.Height / 2)
            y = Math.Max(work.Top, anchor.Bottom) + gap;
        else y = Math.Min(work.Bottom, anchor.Top) - gap - size.Height;
        return new(Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - size.Width)),
            Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - size.Height)));
    }

    internal static void Center(nint window, Point pointer, double width, double height)
    {
        var work = Forms.Screen.FromPoint(pointer).WorkingArea;
        uint dpi = GetDpiForMonitor(MonitorFromPoint(pointer, 2), 0, out uint scale, out _) == 0 ? scale : 96;
        int w = (int)Math.Round(width*dpi/96), h = (int)Math.Round(height*dpi/96);
        SetWindowPos(window,0,work.Left+(work.Width-w)/2,work.Top+(work.Height-h)/2,0,0,MoveOnly);
    }

    internal static void Position(nint window, Rectangle anchor, double width, double height)
    {
        var center = new Point(anchor.Left + anchor.Width / 2, anchor.Top + anchor.Height / 2);
        var screen = Forms.Screen.FromPoint(center);
        uint dpi = GetDpiForMonitor(MonitorFromPoint(center, 2), 0, out uint xDpi, out _) == 0 ? xDpi : 96;
        var size = new Size((int)Math.Round(width * dpi / 96), (int)Math.Round(height * dpi / 96));
        var at = Origin(screen.Bounds, screen.WorkingArea, anchor, size, Math.Max(4, (int)Math.Round(6 * dpi / 96.0)));
        SetWindowPos(window, 0, at.X, at.Y, 0, 0, MoveOnly);
    }

    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int kind, out uint x, out uint y);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
