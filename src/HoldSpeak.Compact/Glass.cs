using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace HoldSpeak.Compact;

internal sealed class Glass(Window window)
{
    private readonly Brush tint = (Brush)window.FindResource("CardTint");
    private nint handle;
    private int regionWidth, regionHeight, regionDiameter;
    private int refreshGeneration;

    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Bounds rect);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint hwnd, nint region, bool redraw);
    [DllImport("gdi32.dll")] private static extern nint CreateRoundRectRgn(int left,int top,int right,int bottom,int width,int height);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd,int attribute,ref int value,int size);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();

    internal void Attach()
    {
        handle = new WindowInteropHelper(window).Handle;
        int square = 1, noBorder = unchecked((int)0xFFFFFFFE), noBackdrop = 1;
        DwmSetWindowAttribute(handle,33,ref square,sizeof(int));
        DwmSetWindowAttribute(handle,34,ref noBorder,sizeof(int));
        DwmSetWindowAttribute(handle,38,ref noBackdrop,sizeof(int));
        Clip();
        window.SizeChanged += (_,_) => Clip();
        window.DpiChanged += (_,_) => window.Dispatcher.BeginInvoke(Clip, DispatcherPriority.Loaded);
    }

    private void Clip()
    {
        if (!GetWindowRect(handle,out var bounds)) return;
        int w = bounds.Right - bounds.Left, h = bounds.Bottom - bounds.Top;
        var radius = (CornerRadius)window.FindResource("FrameRadius");
        int diameter = (int)Math.Round(2 * radius.TopLeft * GetDpiForWindow(handle) / 96.0);
        if (w <= 0 || h <= 0 || diameter <= 0 || (w,h,diameter) == (regionWidth,regionHeight,regionDiameter)) return;
        nint region = CreateRoundRectRgn(0,0,w+1,h+1,diameter,diameter);
        if (region == 0) return;
        if (SetWindowRgn(handle,region,true) == 0) DeleteObject(region);
        else (regionWidth,regionHeight,regionDiameter) = (w,h,diameter);
    }

    internal void CaptureBackdrop()
    {
        if (SystemParameters.HighContrast) { window.Resources["GlassMaterial"] = System.Windows.SystemColors.WindowBrush; return; }
        if (!GetWindowRect(handle,out var bounds)) return;
        int w = bounds.Right - bounds.Left, h = bounds.Bottom - bounds.Top;
        if (w < 1 || h < 1) return;
        try
        {
            using var screen = new Bitmap(w,h,PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen)) g.CopyFromScreen(bounds.Left,bounds.Top,0,0,screen.Size,CopyPixelOperation.SourceCopy);
            // Sample only the popup footprint before it becomes visible. Only the softened image stays in memory.
            int cols = Math.Max(2,(int)Math.Ceiling(window.Width / 9)), rows = Math.Max(2,(int)Math.Ceiling(window.Height / 9));
            using var small = new Bitmap(cols,rows,PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(screen,new Rectangle(0,0,cols,rows));
            }
            byte[] pixels = new byte[cols*rows*4];
            for (int y=0; y<rows; y++)
                for (int x=0; x<cols; x++)
                {
                    int r=0,g=0,b=0;
                    for (int dy=-1; dy<=1; dy++)
                        for (int dx=-1; dx<=1; dx++)
                        {
                            var color=small.GetPixel(Math.Clamp(x+dx,0,cols-1),Math.Clamp(y+dy,0,rows-1));
                            int weight=(dx==0 ? 2 : 1)*(dy==0 ? 2 : 1);
                            r+=color.R*weight; g+=color.G*weight; b+=color.B*weight;
                        }
                    int i=(y*cols+x)*4;
                    pixels[i]=(byte)(b/16); pixels[i+1]=(byte)(g/16); pixels[i+2]=(byte)(r/16); pixels[i+3]=255;
                }
            var image=BitmapSource.Create(cols,rows,96,96,PixelFormats.Bgra32,null,pixels,cols*4);
            image.Freeze();
            var frame=new Rect(0,0,1,1);
            var group=new DrawingGroup();
            using (var dc=group.Open())
            {
                dc.PushOpacity(.95); dc.DrawImage(image,frame); dc.Pop();
                dc.DrawRectangle(tint,null,frame);
            }
            var material=new DrawingBrush(group) { Stretch=Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(material,BitmapScalingMode.HighQuality);
            material.Freeze(); window.Resources["GlassMaterial"]=material;
        }
        catch (Exception ex) when (ex is Win32Exception or ExternalException) { window.Resources["GlassMaterial"]=tint; }
    }

    internal async void RefreshAfterDrag()
    {
        int version = ++refreshGeneration;
        window.Opacity=0;
        try
        {
            await window.Dispatcher.InvokeAsync(() => { },DispatcherPriority.ContextIdle);
            DwmFlush();
            if (version == refreshGeneration && window.IsVisible) CaptureBackdrop();
        }
        finally { if (version == refreshGeneration) window.Opacity=1; }
    }

    internal void Clear()
    {
        refreshGeneration++; window.Opacity=1; window.Resources["GlassMaterial"]=tint;
    }
}
