using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Mousekey.Compact;
using Mousekey.Core;
using Mousekey.Windows;
using K = Mousekey.Core.Key;

namespace Mousekey.Windows.Tests;

internal static class PortableChecks
{
    private static int passed;
    private static void Check(bool value,string name)
    { if(!value)throw new InvalidOperationException(name);passed++;Console.WriteLine("PASS "+name); }
    private static async Task Until(Func<bool> test)
    { for(int i=0;i<70;i++){if(test())return;await Task.Delay(70);}throw new TimeoutException("Timed out waiting for the fixture"); }
    [DllImport("user32.dll")] private static extern bool PostMessage(nint hwnd,uint message,nint w,nint l);
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd,int key,out int value,int size);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int l,int t,int r,int b);
    [DllImport("user32.dll")] private static extern int GetWindowRgn(nint hwnd,nint region);
    [DllImport("gdi32.dll")] private static extern bool PtInRegion(nint region,int x,int y);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint region);

    private static Int32Rect InkBounds(byte[] content,byte[] background,Int32Rect area)
    {
        int left=area.Width,top=area.Height,right=-1,bottom=-1;
        for (int y=0;y<area.Height;y++)
        for (int x=0;x<area.Width;x++)
        {
            int p=4*(y*area.Width+x);
            if (Math.Abs(content[p]-background[p])<18 && Math.Abs(content[p+1]-background[p+1])<18 &&
                Math.Abs(content[p+2]-background[p+2])<18) continue;
            left=Math.Min(left,x);top=Math.Min(top,y);right=Math.Max(right,x);bottom=Math.Max(bottom,y);
        }
        if (right<left) throw new InvalidOperationException("No visible mapping artwork");
        return new(area.X+left,area.Y+top,right-left+1,bottom-top+1);
    }

    private static void SaveFrame(System.Windows.Media.Imaging.BitmapSource frame,string path)
    {
        var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(frame));
        using var output=File.Create(path);png.Save(output);
    }

    private static void CheckBrandIcon(MainWindow window)
    {
        var frames = ((BitmapFrame)window.Icon).Decoder!.Frames;
        int[] traySizes = [16, 20, 24, 28, 32, 36, 40, 48, 64];
        Check(traySizes.All(size => frames.Any(f => f.PixelWidth == size && f.PixelHeight == size)),
            "the Windows icon has native tray frames from 100% through 400% scaling");

        var mark = (BitmapSource)window.BrandMark.Source;
        var matching = frames.Single(f => f.PixelWidth == mark.PixelWidth && f.PixelHeight == mark.PixelHeight);
        static byte[] Pixels(BitmapSource image)
        {
            var converted = new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
            int stride = converted.PixelWidth * 4;
            var pixels = new byte[stride * converted.PixelHeight];
            converted.CopyPixels(pixels, stride, 0);
            return pixels;
        }
        Check(Pixels(mark).SequenceEqual(Pixels(matching)), "the header and Windows icon use identical artwork");

        static bool FillsTrayFrame(BitmapSource frame)
        {
            int size = frame.PixelWidth;
            var pixels = Pixels(frame);
            bool Visible(int x, int y) => pixels[(y * size + x) * 4 + 3] >= 128;
            var span = Enumerable.Range(0, size);
            return span.Any(i => Visible(i, 0)) && span.Any(i => Visible(i, size - 1))
                && span.Any(i => Visible(0, i)) && span.Any(i => Visible(size - 1, i));
        }
        Check(traySizes.All(size => FillsTrayFrame(frames.Single(f => f.PixelWidth == size))),
            "the keycap fills each tray frame in both dimensions");
    }

    private sealed class TestLoginItem : ILoginItem
    {
        private bool enabled;
        public bool IsEnabled() => enabled;
        public void SetEnabled(bool value) => enabled = value;
    }

    internal static int Run()
    {
        // A direct dotnet invocation can use a host manifest different from the portable executable.
        if (!SetProcessDpiAwarenessContext(-4)) SetThreadDpiAwarenessContext(-4);
        var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        int error=0;
        app.Dispatcher.BeginInvoke(new Action(async ()=>{
            try
            {
                string dir=Path.Combine(Environment.GetEnvironmentVariable("MOUSEKEY_TEST_ARTIFACTS")!, "portable-checks");
                Directory.CreateDirectory(dir);var path=Path.Combine(dir,"settings.json");
                ConfigurationStore.Save(path,Settings.WindowsDefaults());
                var legacy=Path.Combine(dir,"old","settings.json");
                ConfigurationStore.Save(legacy,Settings.WindowsDefaults() with { MouseBindings=[
                    new(MouseKey.Left,Keys:[K.RAlt],Trigger:MouseTrigger.Hold),new(MouseKey.Left,Keys:[K.Z],Trigger:MouseTrigger.Tap),
                    new(MouseKey.Middle,Keys:[K.Z],Trigger:MouseTrigger.Tap)]});
                var oldBytes=File.ReadAllBytes(legacy);
                using(var migrated=new Runtime(legacy,app.Dispatcher))
                {
                    var rules=migrated.Prefs.MouseBindings!;
                    Check(rules.Length==2 && rules.All(b=>b.Trigger==MouseTrigger.Follow) && rules[0].Keys!.SequenceEqual(new[]{K.RAlt})
                        && rules[1].Button==MouseKey.Middle && File.ReadAllBytes(legacy).SequenceEqual(oldBytes),"legacy mappings keep button order and open without rewriting the profile");
                    migrated.Save(migrated.Prefs);
                    Check(File.ReadAllBytes(Path.Combine(migrated.ConfigDirectory,"settings.before-button-mapping.json")).SequenceEqual(oldBytes),
                        "a saved legacy split retains a restorable copy of both original targets");
                }
                var login=new TestLoginItem();
                using(var runtime=new Runtime(path,app.Dispatcher,login))
                {
                    var w=new MainWindow(runtime,UpdateChecks.CurrentFeed());w.OpenHome();await Task.Delay(160);
                    var hwnd=new WindowInteropHelper(w).Handle;
                    void CheckPopupSize(string entry)
                    {
                        var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(w);
                        var box=System.Windows.Automation.AutomationElement.FromHandle(hwnd).Current.BoundingRectangle;
                        Check(Math.Abs(w.PageHost.ActualWidth-168)<1 && Math.Abs(w.PageHost.ActualHeight-120)<1 &&
                            Math.Abs(box.Width-168*dpi.DpiScaleX)<=1 && Math.Abs(box.Height-120*dpi.DpiScaleY)<=1,
                            $"{entry} opens at {box.Width:F0}x{box.Height:F0} pixels, {dpi.DpiScaleX:P0} scale");
                    }
                    CheckPopupSize("first settings launch");
                    CheckBrandIcon(w);
                    Button Btn(string id) => (Button)(w.FindName(id) ?? w.CurrentCard.FindName(id));
                    string Label(string id) => ((TextBlock)w.CurrentCard.FindName(id)).Text;
                    string Legend() => w.CurrentCard.KeyLegend.Text + w.CurrentCard.KeyContinuation.Text;
                    void Click(string id) => Btn(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(w.Width==168 && w.Height==120 && w.Title=="Mousekey" && !w.ShowInTaskbar,"compact landscape glass settings window");
                    Check(Legend()=="右 Alt" && !w.CurrentCard.SourceCaption.IsVisible && w.CurrentCard.LeftFace.Fill==MappingCard.Accent,
                        "the default mapping shows a single named keycap and highlights the left mouse button");
                    Check(MappingCard.SourceName(new(MouseKey.Extra,"key:AC"))=="首页" &&
                        MappingCard.SourceName(new(MouseKey.Extra,"hid:000C:0223"))=="首页" &&
                        MappingCard.SourceName(new(MouseKey.Extra,"btn:7"))=="扩展键 7" &&
                        MappingCard.SourceName(new(MouseKey.Extra,"key:AD"))=="静音" &&
                        MappingCard.SourceName(new(MouseKey.F16))=="F16","mouse labels cover driver, HID, numbered and media buttons");
                    Check(KeyCatalog.ForPlatform(false).All(k => MappingCard.KeyLabel(k).Face.Length > 0) &&
                        MappingCard.KeyLabel(K.D2).Face != MappingCard.KeyLabel(K.NumPad2).Face &&
                        MappingCard.KeyLabel(K.LCtrl).Face != MappingCard.KeyLabel(K.RCtrl).Face,
                        "every accepted keyboard key has a legend, preserving keypad and left or right modifiers");
                    Check(((CornerRadius)w.FindResource("FrameRadius")).TopLeft==24 && ((CornerRadius)w.FindResource("ActionRadius")).TopLeft==8,"coordinated rounded window and controls");
                    var region=CreateRectRgn(0,0,1,1);
                    try { Check(GetWindowRgn(hwnd,region)>0 && !PtInRegion(region,1,1) && PtInRegion(region,40,40),"native window has rounded corner clipping"); }
                    finally{DeleteObject(region);}
                    int hr=DwmGetWindowAttribute(hwnd,38,out int material,4);
                    Console.WriteLine($"DWM backdrop query result {hr:X}, type {material} (1 = application material)");
                    var brush=(System.Windows.Media.DrawingBrush)w.HomeSurface.Background;
                    var layers=(System.Windows.Media.DrawingGroup)brush.Drawing;
                    Check(layers.Children.OfType<System.Windows.Media.GeometryDrawing>().Any(d=>d.Brush is System.Windows.Media.LinearGradientBrush grad &&
                        grad.GradientStops.All(g=>g.Color.A is >150 and <205)),"rounded surface carries the translucent tint over the softened backdrop");
                    System.Windows.Media.Imaging.RenderTargetBitmap RenderPanel(double scale=2)
                    {
                        w.PageHost.UpdateLayout();
                        var frame=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Round(w.Width*scale),(int)Math.Round(w.Height*scale),
                            96*scale,96*scale,System.Windows.Media.PixelFormats.Pbgra32);
                        frame.Render(w.PageHost);
                        return frame;
                    }
                    void Snapshot(string name)
                    {
                        var frame=RenderPanel();
                        var pixels=new int[frame.PixelWidth*frame.PixelHeight];frame.CopyPixels(pixels,frame.PixelWidth*4,0);
                        Check(pixels.Distinct().Count()>100 && (pixels[0]>>24)==0, "rendered live glass card " + name);
                        SaveFrame(frame,Path.Combine(dir,name+".png"));
                    }
                    Task Settled() => Until(() => w.Deck.OpacityMask==null && Math.Abs(w.CurrentCard.Surface.TranslatePoint(new Point(),w.Deck).X)<.6);
                    void MouseStroke(System.Windows.Input.MouseButton button)
                    {
                        foreach (bool down in new[]{true,false})
                            w.Deck.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,button) {
                                RoutedEvent=down?System.Windows.Input.Mouse.PreviewMouseDownEvent:System.Windows.Input.Mouse.PreviewMouseUpEvent });
                    }
                    void Key(System.Windows.Input.Key key,bool down=true)
                    {
                        w.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,PresentationSource.FromVisual(w)!,0,key) {
                            RoutedEvent=down?System.Windows.Input.Keyboard.PreviewKeyDownEvent:System.Windows.Input.Keyboard.PreviewKeyUpEvent });
                    }
                    void Wheel(int delta) => w.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,delta) {
                        RoutedEvent=System.Windows.Input.Mouse.PreviewMouseWheelEvent });
                    void Chord()
                    {
                        Key(System.Windows.Input.Key.LeftAlt);Key(System.Windows.Input.Key.Z);
                        Key(System.Windows.Input.Key.Z,false);Key(System.Windows.Input.Key.LeftAlt,false);
                    }
                    void DeleteMapping()
                    {
                        if (!w.Editing) { Click("More"); Click("EditMappings"); }
                        Check(!w.SettingsOpen && w.Editing && w.CurrentCard.Remove.IsHitTestVisible,"editing returns to the deck and exposes the selected card delete action");
                        w.UpdateLayout();
                        var card=w.CurrentCard;
                        var layer=card.EditLayer;
                        var origin=layer.TranslatePoint(new Point(),w.CurrentCard.Surface);
                        var corner=layer.TranslatePoint(new Point(layer.ActualWidth,layer.ActualHeight),w.CurrentCard.Surface);
                        var button=card.Remove;
                        Point ButtonCenter() => button.TranslatePoint(new Point(button.ActualWidth/2,button.ActualHeight/2),w.CurrentCard.Surface);
                        var center=ButtonCenter();
                        Check(origin.X*origin.X+origin.Y*origin.Y<4 && Math.Abs(corner.X-w.CurrentCard.Surface.ActualWidth)<2 &&
                            Math.Abs(corner.Y-w.CurrentCard.Surface.ActualHeight)<2 && Math.Abs(center.X-w.CurrentCard.Surface.ActualWidth/2)<1 &&
                            Math.Abs(center.Y-w.CurrentCard.Surface.ActualHeight/2)<1 && button.ActualWidth<layer.ActualWidth/2,
                            "thin scrim fills the card while its single delete button sits at the centre");
                        var saved=File.ReadAllText(path);
                        int selected=w.PageIndex;
                        Click("Remove");w.UpdateLayout();
                        Check(w.Confirming && card.ConfirmLabel.Text=="确认删除" && card.ConfirmLabel.Visibility==Visibility.Visible && ReferenceEquals(button,w.CurrentCard.Remove) &&
                            center==ButtonCenter() && File.ReadAllText(path)==saved,"first click changes the same centred button label without saving");
                        Key(System.Windows.Input.Key.Escape);
                        Check(!w.Confirming && w.Editing && card.DeleteLabel.Text=="删除" && card.DeleteLabel.Visibility==Visibility.Visible && File.ReadAllText(path)==saved,
                            "Escape disarms the button without leaving edit mode");
                        Click("Remove");Wheel(120);
                        Check(!w.Confirming && File.ReadAllText(path)==saved,"scrolling clears a pending confirmation");
                        if(w.PageIndex!=selected) Key(System.Windows.Input.Key.Right);
                        Click("Remove");Click("Remove");
                    }
                    void Toggle(string id, bool value)
                    {
                        var box=(CheckBox)w.FindName(id); box.IsChecked=value; box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    }
                    var first=w.CurrentCard;
                    Rect Bounds(FrameworkElement element) => new(element.TranslatePoint(new Point(),w.PageHost),element.RenderSize);
                    Rect LinkBounds(MappingCard card) =>
                        card.Connector.TransformToAncestor(w.PageHost).TransformBounds(card.Connector.RenderedGeometry.Bounds);
                    void CheckLinkSpacing(MappingCard card)
                    {
                        var link=LinkBounds(card);var surface=Bounds(card.Surface);
                        double left=link.Left-Bounds(card.Shortcut).Right,right=Bounds(card.Source).Left-link.Right;
                        double scale=System.Windows.Media.VisualTreeHelper.GetDpi(card).DpiScaleX;
                        double offset=(link.Left+link.Right-surface.Left-surface.Right)*scale/2;
                        Check(left is >=3 and <=5.5 && right is >=3 and <=5.5 &&
                            Math.Abs(left-right)*scale<=1.05 && Math.Abs(offset)<=.65 &&
                            card.Shortcut.ActualWidth>=45 && card.Source.ActualWidth>=45,
                            $"{card.KeyLegend.Text} has balanced button gutters at {scale:P0} ({left:F2}/{right:F2} DIP, centre offset {offset:F2} px)");
                    }
                    async Task CheckEndpointHovers(string sample)
                    {
                        var card=w.CurrentCard;
                        CheckLinkSpacing(card);
                        double scale=System.Windows.Media.VisualTreeHelper.GetDpi(card).DpiScaleX;
                        Int32Rect Pixels(Rect rect)
                        {
                            int x=(int)Math.Floor(rect.Left*scale),y=(int)Math.Floor(rect.Top*scale);
                            return new(x,y,(int)Math.Ceiling(rect.Right*scale)-x,(int)Math.Ceiling(rect.Bottom*scale)-y);
                        }
                        var link=LinkBounds(card);
                        Border Feedback(Button button) => (Border)button.Template.FindName("Feedback",button);
                        var keyPlate=Feedback(card.Shortcut);var mousePlate=Feedback(card.Source);
                        var cardBounds=Bounds(card.Surface);
                        var leftBounds=Bounds(card.Shortcut);var rightBounds=Bounds(card.Source);
                        double inset=card.Surface.CornerRadius.TopLeft-keyPlate.CornerRadius.TopLeft;
                        double[] insets=[leftBounds.Left-cardBounds.Left,cardBounds.Right-rightBounds.Right,
                            leftBounds.Top-cardBounds.Top,cardBounds.Bottom-leftBounds.Bottom,
                            rightBounds.Top-cardBounds.Top,cardBounds.Bottom-rightBounds.Bottom];
                        Check(keyPlate.CornerRadius==mousePlate.CornerRadius && inset==4 &&
                            insets.All(value=>Math.Abs(value-inset)*scale<=1) &&
                            Motion.GetRadius(card.Shortcut)==keyPlate.CornerRadius && Motion.GetRadius(card.Source)==mousePlate.CornerRadius,
                            $"{sample} hover corners follow the card at {scale:P0} (radius {keyPlate.CornerRadius.TopLeft:F1}/{mousePlate.CornerRadius.TopLeft:F1}, insets {string.Join("/",insets.Select(n=>n.ToString("F2")))})");
                        Motion.SetLevel(keyPlate,0);Motion.SetLevel(mousePlate,0);
                        await Until(()=>keyPlate.Opacity<.001 && mousePlate.Opacity<.001);
                        string prefix=Path.Combine(dir,$"hover-{Math.Round(scale*100)}-{sample}-");
                        var idle=RenderPanel(scale);SaveFrame(idle,prefix+"idle.png");
                        card.ShortcutGroup.Opacity=card.SourceGroup.Opacity=0;
                        var blank=RenderPanel(scale);
                        card.ShortcutGroup.Opacity=card.SourceGroup.Opacity=1;

                        link.Inflate(1/scale,1/scale);
                        var region=Pixels(link);var idleInk=Patch(idle,region);
                        int top=int.MaxValue,bottom=0;
                        foreach (var (button,other,name) in new[]{(card.Shortcut,card.Source,"key"),(card.Source,card.Shortcut,"mouse")})
                        {
                            var target=Pixels(Bounds(button));
                            var visible=InkBounds(Patch(idle,target),Patch(blank,target),target);
                            int insideLeft=visible.X-target.X,insideRight=target.X+target.Width-visible.X-visible.Width;
                            Check(Math.Min(insideLeft,insideRight)>=Math.Floor(5*scale) && Math.Abs(insideLeft-insideRight)<=2,
                                $"{sample} {name} content has balanced inner padding at {scale:P0} ({insideLeft}/{insideRight} px)");
                            top=Math.Min(top,visible.Y);bottom=Math.Max(bottom,visible.Y+visible.Height);
                            var plate=Feedback(button);
                            Motion.SetLevel(Feedback(other),0);Motion.SetLevel(plate,.14);
                            await Until(()=>Math.Abs(plate.Opacity-.14)<.001 && Feedback(other).Opacity<.001);
                            var hover=RenderPanel(scale);SaveFrame(hover,prefix+name+".png");
                            var bounds=Bounds(button);
                            Int32Rect CornerPixel(double insetX) => new((int)Math.Floor(scale*(button==card.Shortcut
                                ? bounds.Left+insetX : bounds.Right-insetX)),(int)Math.Floor(scale*(bounds.Top+1.5)),1,1);
                            bool PixelChanges(Int32Rect pixel) => !Patch(idle,pixel).SequenceEqual(Patch(hover,pixel));
                            Check(Bounds(plate)==Bounds(button) && idleInk.SequenceEqual(Patch(hover,region)) &&
                                !PixelChanges(CornerPixel(1.5)) && PixelChanges(CornerPixel(plate.CornerRadius.TopLeft)),
                                $"{sample} {name} hover follows its outer arc and keeps the link clear at {scale:P0}");
                        }
                        var surface=Pixels(Bounds(card.Surface));
                        int above=top-surface.Y,below=surface.Y+surface.Height-bottom;
                        Check(Math.Abs(above-below)<=1,
                            $"{sample} silhouette and captions are vertically centred at {scale:P0} ({above}/{below} px)");
                        keyPlate.ClearValue(Motion.LevelProperty);mousePlate.ClearValue(Motion.LevelProperty);
                    }
                    var keyGroup=Bounds(first.ShortcutGroup);
                    var mouseGroup=Bounds(first.SourceGroup);
                    var connector=Bounds(first.Direction);
                    var block=Rect.Union(keyGroup,mouseGroup);
                    double connectorY=connector.Top+connector.Height/2;
                    double blockY=block.Top+block.Height/2;
                    Check(Math.Abs(connectorY-blockY)<1.1 && Math.Abs(connectorY-(Bounds(first.MouseIcon).Top+first.MouseIcon.ActualHeight/2))<1.1,
                        $"the connector and both illustrations share a centreline ({connectorY:F1}/{blockY:F1} DIP)");
                    CheckLinkSpacing(first);
                    Check(first.Connector.Fill is System.Windows.Media.LinearGradientBrush && first.Connector.Stroke==null &&
                        first.Connector.Data.GetArea()>46,"the binding symbol is a filled directional icon");
                    var contour=first.Connector.RenderedGeometry;
                    var outline=contour.Bounds;
                    bool Filled(double x,double y) => contour.FillContains(new Point(outline.Left+x*outline.Width,outline.Top+y*outline.Height));
                    Check(Filled(.10,.82) && !Filled(.10,.22) && Filled(.85,.22) && !Filled(.85,.82) &&
                        Filled(.97,.23) && !Filled(.97,.43),"the mapping link joins a lower contact to a five-sided arrowhead");
                    var deckBounds=Bounds(w.Deck);
                    var shell=Bounds(w.HomeSurface);
                    var headerBounds=Bounds(w.Header);
                    Check(shell==new Rect(w.PageHost.RenderSize) && Bounds(first.Surface)==deckBounds &&
                        deckBounds.Left>8 && deckBounds.Right<shell.Right-8 && deckBounds.Top>headerBounds.Bottom &&
                        deckBounds.Bottom<Bounds(w.Pagination).Top && first.Clip is System.Windows.Media.RectangleGeometry {RadiusX:16,RadiusY:16},
                        "the fixed homepage surrounds a separately rounded mapping card between its header and page indicator");
                    var morePlate=(Border)w.More.Template.FindName("Feedback",w.More);
                    Check(morePlate.CornerRadius==Motion.GetRadius(w.More) && morePlate.ActualWidth>morePlate.ActualHeight &&
                        morePlate.ActualHeight>2*morePlate.CornerRadius.TopLeft &&
                        w.More.InputHitTest(new Point(.2,.2))==null && w.More.InputHitTest(new Point(5,8))!=null,
                        "the header hover and its hit target form the same rounded rectangle");
                    var brandOrigin=w.Brand.TranslatePoint(new Point(),w);
                    var actionControls=new System.Windows.Controls.Primitives.ButtonBase[]{w.More,w.EditMappings,w.HideTray,w.LoginStart,
                        w.CurrentCard.Source,w.CurrentCard.Shortcut,w.CurrentCard.NewMapping};
                    var pointerFeedback=(Style)w.FindResource("PointerFeedback");
                    foreach (var action in actionControls) action.ApplyTemplate();
                    Check(actionControls.All(action=>((FrameworkElement)action.Template.FindName("Feedback",action)).Style==pointerFeedback &&
                        action.FocusVisualStyle!=null),"settings and recording controls share pointer, press and keyboard focus feedback");
                    Click("More");
                    Check(w.SettingsOpen && ((Grid)w.FindName("SettingsLayer")).IsVisible, "more opens a full settings page");
                    if (SystemParameters.ClientAreaAnimation)
                    {
                        await Task.Delay(120);
                        var reveal=(System.Windows.Media.RadialGradientBrush)w.SettingsLayer.OpacityMask;
                        var anchor=w.HeaderGlyph.TranslatePoint(new Point(w.HeaderGlyph.ActualWidth/2,w.HeaderGlyph.ActualHeight/2),w.PageHost);
                        Check((reveal.Center-anchor).Length<.5 && reveal.Center.X>w.Width*.80 && reveal.Center.Y<w.Height*.20 &&
                            reveal.GradientStops.Count==3 && reveal.RadiusX>0 && reveal.RadiusX<w.Width,
                            "feathered diagonal reveal starts at the centre of the header glyph");
                        Check(!w.SettingsLayer.Clip.FillContains(new Point(10,w.PageHost.ActualHeight-12)) &&
                            w.SettingsLayer.Clip.FillContains(anchor),"only the revealed area accepts pointer input during opening");
                        double beforeReverse=reveal.RadiusX;
                        Click("More");
                        Check(!w.SettingsOpen && Math.Abs(reveal.RadiusX-beforeReverse)<2,"early return continues from the current reveal radius");
                        await Task.Delay(38);Click("More");
                    }
                    await Task.Delay(500);
                    Check(w.Brand.Text=="Mousekey" && w.Brand.IsVisible && w.GlyphFirst.EndPoint==new Point(5.6,8) &&
                        w.SettingsLayer.OpacityMask==null && !w.MappingLayer.IsVisible,
                        "settings shares the original brand and swaps only its header action");
                    Check(shell==Bounds(w.HomeSurface) && headerBounds==Bounds(w.Header) &&
                        brandOrigin==w.Brand.TranslatePoint(new Point(),w),"shared frame and brand stay fixed between pages");
                    Snapshot("Mousekey-settings");
                    Click("OpenUpdates");
                    if (SystemParameters.ClientAreaAnimation)
                    {
                        var origin=w.OpenUpdates.TranslatePoint(new Point(w.OpenUpdates.ActualWidth/2,w.OpenUpdates.ActualHeight/2),w.PageHost);
                        await Task.Delay(110);
                        var reveal=(RadialGradientBrush)w.UpdateBody.OpacityMask;
                        Check((origin-reveal.Center).Length<1 && reveal.RadiusX>1 && !w.UpdateBody.Clip.FillContains(new Point(8,8)),
                            "the update page expands from its own action across the full shell");
                        Snapshot("Mousekey-updates-opening");
                    }
                    await Until(()=>w.UpdateAction.IsEnabled && w.UpdateStatus.Text=="已是最新版");
                    await Until(()=>w.UpdateBody.OpacityMask==null);
                    Check(w.CurrentVersion.Text=="v"+GitHubUpdates.Current.ToString(3) && w.UpdateBody.IsVisible &&
                        !w.SettingsBody.IsHitTestVisible && brandOrigin==w.Brand.TranslatePoint(new Point(),w),
                        "the compact update page shows the installed version and result under the same header");
                    Snapshot("Mousekey-updates");
                    Click("UpdateAction");
                    if (SystemParameters.ClientAreaAnimation)
                    {
                        var origin=w.UpdateAction.TranslatePoint(new Point(w.UpdateAction.ActualWidth/2,w.UpdateAction.ActualHeight/2),w.PageHost);
                        await Task.Delay(105);
                        var wave=(RadialGradientBrush)w.UpdateFeedback.OpacityMask;
                        Check((wave.Center-origin).Length<1 && wave.RadiusX>1 && w.UpdateFeedback.Opacity>.1,
                            "checking again gives immediate radial feedback from the action");
                    }
                    Key(System.Windows.Input.Key.Escape);
                    await Until(()=>!w.UpdateBody.IsVisible);
                    Check(w.SettingsOpen && w.SettingsBody.IsHitTestVisible && !w.UpdateBody.IsVisible,"Back from updates returns to the settings rows");
                    Toggle("LoginStart",true); Check(login.IsEnabled(),"login switch enables the selected startup provider");
                    Toggle("LoginStart",false); Check(!login.IsEnabled(),"login switch disables the same provider");
                    Key(System.Windows.Input.Key.Escape); await Task.Delay(410);
                    Check(!w.SettingsOpen && w.IsVisible && !((Grid)w.FindName("SettingsLayer")).IsVisible,"Escape returns to the same card");
                    Click("Shortcut");Chord();
                    Check(Legend()=="左Alt+Z" && w.CurrentCard.Shortcut.ToolTip!.ToString()=="左 Alt + Z","one keycap shows the full sided chord");
                    w.UpdateLayout();
                    var mouseFace=w.CurrentCard.MouseIcon;
                    var keyFace=w.CurrentCard.KeyGraphic;
                    double centerY(FrameworkElement icon) => icon.TranslatePoint(new Point(icon.ActualWidth/2,icon.ActualHeight/2),w).Y;
                    Check(Math.Abs(centerY(mouseFace)-centerY(keyFace))<=1.5 && Math.Abs(mouseFace.ActualHeight-keyFace.ActualHeight)<=4,
                        $"mouse and shortcut illustrations share a visual centre and height ({centerY(mouseFace):F1}/{centerY(keyFace):F1}; {mouseFace.ActualHeight:F1}/{keyFace.ActualHeight:F1})");
                    Snapshot("Mousekey");
                    foreach (var example in new[]{(new MouseSource(MouseKey.Back),"side-back","后退侧键"),
                        (new MouseSource(MouseKey.Forward),"side-forward","前进侧键"),(new MouseSource(MouseKey.Extra,"btn:7"),"button-7","扩展键 7"),
                        (new MouseSource(MouseKey.F16),"f16","F16"),(new MouseSource(MouseKey.Extra,"hid:000C:00E2"),"mute","静音"),
                        (new MouseSource(MouseKey.Extra,"hid:FF01:0002:1234:5678:FF01:0001"),"vendor","FF01·0002")})
                    {
                        var c=w.CurrentCard;
                        c.ShowMapping(example.Item1,[K.RAlt],false,false,true);w.UpdateLayout();
                        bool side=example.Item1.Button is MouseKey.Back or MouseKey.Forward;
                        Check(c.SideView.IsVisible==side && c.SourceCaption.IsVisible!=side && c.SourceText.Text==example.Item3 &&
                            (!side || (example.Item1.Button==MouseKey.Back ? c.SideBack : c.SideForward).Fill==MappingCard.Accent),
                            "source illustration "+example.Item2+" identifies the reported button");
                        Snapshot("Mousekey-source-"+example.Item2);
                    }
                    w.CurrentCard.ShowMapping(new MouseSource(MouseKey.Left),[K.LAlt,K.Z],false,false,true);
                    Wheel(-120);await Settled();
                    Check(w.PageIndex==1 && w.CurrentCard.NewMapping.IsVisible,"wheel reaches the trailing add card");
                    var viewport=(FrameworkElement)w.FindName("Deck");
                    var hit=viewport.InputHitTest(new Point(viewport.ActualWidth/2,viewport.ActualHeight/2)) as DependencyObject;
                    while(hit!=null && hit is not Button)hit=System.Windows.Media.VisualTreeHelper.GetParent(hit);
                    Check(hit==w.CurrentCard.NewMapping,"the visible centre of the last card is its add action");
                    var addCard=w.CurrentCard;
                    var addPlate=(Border)addCard.NewMapping.Template.FindName("Feedback",addCard.NewMapping);
                    Check(Bounds(addCard.Surface)==deckBounds && Bounds(addPlate)==Bounds(addCard.Surface) &&
                        addPlate.CornerRadius==addCard.Surface.CornerRadius && Bounds(first.Surface).Right<deckBounds.Left,
                        "the add action and its hover fill the inner card");
                    Snapshot("Mousekey-add");
                    Click("More");await Task.Delay(500);
                    Check(w.SettingsOpen && w.SettingsLayer.Parent==w.PageHost && w.CurrentCard==addCard,
                        "settings opens on the fixed shell and preserves the selected add card");
                    Click("More");await Task.Delay(420);
                    Click("NewMapping"); MouseStroke(System.Windows.Input.MouseButton.Left);
                    Check(runtime.Prefs.MouseBindings!.Length==1 && Label("SourceText")=="按鼠标键","a physical button has only one binding");
                    MouseStroke(System.Windows.Input.MouseButton.Right);
                    Check(Legend()=="按快捷键" && runtime.Prefs.MouseBindings.Length==1,"draft source waits for an explicit keyboard chord");
                    Click("More");
                    Check(runtime.Prefs.MouseBindings.Length==1 && w.PageIndex==0 && Label("SourceText")=="左键","Back discards the draft and returns to the first mapping");
                    Wheel(-120);
                    Click("NewMapping");MouseStroke(System.Windows.Input.MouseButton.Middle);Chord();
                    Check(runtime.Prefs.MouseBindings.Length==2 && runtime.Prefs.MouseBindings[1].Keys!.SequenceEqual(new[]{K.LAlt,K.Z}) &&
                        w.PageIndex==1,"recorded rule takes the place of its draft");
                    Click("Shortcut"); Key(System.Windows.Input.Key.LeftCtrl);Key(System.Windows.Input.Key.Escape);
                    Key(System.Windows.Input.Key.Escape,false);Key(System.Windows.Input.Key.LeftCtrl,false);
                    Check(runtime.Prefs.MouseBindings[1].Keys!.SequenceEqual(new[]{K.LCtrl,K.Escape}),"Esc can be recorded as part of a chord");
                    Click("Shortcut");
                    var tooMany=new[]{System.Windows.Input.Key.A,System.Windows.Input.Key.B,System.Windows.Input.Key.C,
                        System.Windows.Input.Key.D,System.Windows.Input.Key.E,System.Windows.Input.Key.F};
                    foreach(var key in tooMany) Key(key);
                    foreach(var key in tooMany) Key(key,false);
                    Check(Legend()=="按快捷键" && runtime.Prefs.MouseBindings[1].Keys!.SequenceEqual(new[]{K.LCtrl,K.Escape}),
                        "an oversized chord keeps recording on the same step until a valid chord is entered");
                    Chord();
                    w.UpdateLayout();
                    var paginationBounds=Bounds(w.Pagination);
                    Wheel(60);await Task.Delay(75);
                    double width=((FrameworkElement)w.FindName("Deck")).ActualWidth;
                    Check(!SystemParameters.ClientAreaAnimation || (w.PageOffset<0 && w.PageOffset> -width+1),"precision-wheel movement reveals the neighbouring page between notches");
                    var departing=Bounds(w.CurrentCard.Surface);
                    var arriving=Bounds(first.Surface);
                    double gap=departing.Left-arriving.Right;
                    Check(arriving.Size==deckBounds.Size && departing.Size==deckBounds.Size &&
                        w.Track.RenderTransform is System.Windows.Media.TranslateTransform &&
                        first.Clip is System.Windows.Media.RectangleGeometry { RadiusX:16, RadiusY:16 } &&
                        w.CurrentCard.Clip is System.Windows.Media.RectangleGeometry { RadiusX:16, RadiusY:16 } &&
                        w.Deck.ClipToBounds && w.Deck.Clip==null,
                        "moving cards retain their size and corners through a straight viewport");
                    Check(gap>6 && gap<10 && shell==Bounds(w.HomeSurface) && headerBounds==Bounds(w.Header) &&
                        brandOrigin==w.Brand.TranslatePoint(new Point(),w) && paginationBounds==Bounds(w.Pagination) &&
                        (w.MarkShift.X>0 && w.MarkShift.X<8),
                        $"only the inner cards and the active page mark move during a half swipe (gap {gap:F1}, mark {w.MarkShift.X:F1}, footer {paginationBounds} to {Bounds(w.Pagination)})");
                    Check(w.Deck.OpacityMask is System.Windows.Media.LinearGradientBrush edges && edges.GradientStops.Count==6 &&
                        edges.GradientStops[0].Color.A<40 && edges.GradientStops[5].Color.A==edges.GradientStops[0].Color.A &&
                        edges.GradientStops[1].Color.A is >90 and <200 && edges.GradientStops[2].Color.A==255 &&
                        Math.Abs(edges.GradientStops[2].Offset*width-6)<.01 &&
                        Math.Abs((1-edges.GradientStops[3].Offset)*width-6)<.01,
                        "the swipe mask reaches full opacity six DIP in from each card viewport edge");
                    if (SystemParameters.ClientAreaAnimation)
                    {
                        var frame=new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.Width*2,(int)w.Height*2,192,192,System.Windows.Media.PixelFormats.Pbgra32);
                        var background=new System.Windows.Media.Imaging.RenderTargetBitmap(frame.PixelWidth,frame.PixelHeight,192,192,System.Windows.Media.PixelFormats.Pbgra32);
                        frame.Render(w.PageHost);background.Render(w.HomeSurface);
                        var pixels=new int[frame.PixelWidth*frame.PixelHeight];frame.CopyPixels(pixels,frame.PixelWidth*4,0);
                        var glass=new int[pixels.Length];background.CopyPixels(glass,frame.PixelWidth*4,0);
                        var maskBefore=w.Deck.OpacityMask;
                        w.Deck.OpacityMask=null;
                        var unfaded=new int[pixels.Length];RenderPanel().CopyPixels(unfaded,frame.PixelWidth*4,0);
                        w.Deck.OpacityMask=maskBefore;
                        double BandContrast(double left,double right)
                        {
                            long masked=0,unmasked=0;
                            for(int y=(int)(2*(deckBounds.Top+deckBounds.Height*.28));y<2*(deckBounds.Top+deckBounds.Height*.72);y++)
                                for(int x=(int)Math.Ceiling(2*(deckBounds.Left+left));x<2*(deckBounds.Left+right);x++)
                                {
                                    int i=y*frame.PixelWidth+x;
                                    foreach(int shift in new[]{0,8,16})
                                    {
                                        int backdrop=glass[i]>>shift&255;
                                        masked+=Math.Abs((pixels[i]>>shift&255)-backdrop);
                                        unmasked+=Math.Abs((unfaded[i]>>shift&255)-backdrop);
                                    }
                                }
                            return (double)masked/Math.Max(1,unmasked);
                        }
                        double leftEdge=BandContrast(.5,2.5),rightEdge=BandContrast(width-2.5,width-.5);
                        double leftInside=BandContrast(6.5,14),rightInside=BandContrast(width-14,width-6.5);
                        double middle=BandContrast(14,width-14);
                        Check(leftEdge is >.02 and <.60 && rightEdge is >.02 and <.60 &&
                            Math.Abs(leftInside-1)<.04 && Math.Abs(rightInside-1)<.04 && Math.Abs(middle-1)<.03,
                            $"only the narrow edge strips lose contrast ({leftEdge:P0}/{rightEdge:P0} at the edges, {leftInside:P0}/{rightInside:P0} just inside, {middle:P0} across centre)");
                        int seam=(int)Math.Round(arriving.Right+departing.Left);
                        int mid=(int)(2*(deckBounds.Top+deckBounds.Height/2))*frame.PixelWidth;
                        int top=(int)Math.Ceiling(2*(deckBounds.Top+1))*frame.PixelWidth;
                        int topLeft=top+(int)Math.Ceiling(2*(deckBounds.Left+6.5));
                        int topRight=top+(int)Math.Floor(2*(deckBounds.Right-6.5));
                        Check(seam>deckBounds.Left*2+16 && seam<deckBounds.Right*2-16 &&
                            (pixels[mid+seam]>>>24)>180 && pixels[mid+seam]==glass[mid+seam],
                            "the moving gap exposes the stationary glass");
                        Check(pixels[topLeft]!=glass[topLeft] && pixels[topRight]!=glass[topRight],
                            "the moving cards' top edges continue straight into both sides of the viewport");
                        var image=new System.Windows.Media.Imaging.PngBitmapEncoder();
                        image.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(frame));
                        using var output=File.Create(Path.Combine(dir,"Mousekey-swipe.png"));image.Save(output);
                    }
                    Wheel(60);await Until(()=>w.PageIndex==0); await Settled();
                    Check(Label("SourceText")=="左键" && w.Deck.OpacityMask==null,"the settled card is crisp across its full width");
                    Snapshot("Mousekey-deck");
                    PostMessage(hwnd,0x020E,(nint)(120 << 16),0);await Until(()=>w.PageIndex==1);
                    Check(Label("SourceText")=="中键","horizontal mouse wheel navigates");
                    Click("Source");MouseStroke(System.Windows.Input.MouseButton.XButton1);
                    Check(runtime.Prefs.MouseBindings[1].Button==MouseKey.Back && Label("SourceText")=="后退侧键","direct source recording preserves card order");
                    Click("Shortcut");Key(System.Windows.Input.Key.RightAlt);Key(System.Windows.Input.Key.RightAlt,false);
                    Check(runtime.Prefs.MouseBindings[1].Keys!.SequenceEqual(new[]{K.RAlt}),"re-recording a shortcut distinguishes right Alt");
                    Key(System.Windows.Input.Key.Left);Check(w.PageIndex==0,"arrow key navigates the deck");
                    Wheel(-120);DeleteMapping();Check(runtime.Prefs.MouseBindings.Length==1 && Label("SourceText")=="左键","deleting selects the surviving neighbour");
                    DeleteMapping();Check(runtime.Prefs.MouseBindings.Length==0 && w.CurrentCard.NewMapping.IsVisible,"an empty deck contains exactly its add card");
                    using(var reopened=new Runtime(path,app.Dispatcher))
                        Check(reopened.Prefs.MouseBindings!.Length==0,"an empty deck survives a restart");
                    Check(!w.Editing && !w.CurrentCard.Remove.IsHitTestVisible,"deleting the last mapping returns to the add card");
                    Click("NewMapping");Click("More");
                    await Until(()=>w.CurrentCard.NewMapping.IsHitTestVisible && !w.CurrentCard.DiagramPage.IsVisible);
                    Check(w.PageIndex==0 && runtime.Prefs.MouseBindings.Length==0 && !w.SettingsOpen,"Back from an empty draft restores the usable add card");
                    Click("NewMapping");MouseStroke(System.Windows.Input.MouseButton.Left);Chord();
                    Check(runtime.Prefs.MouseBindings.Length==1 && runtime.Prefs.MouseBindings[0].EditableOnly,"first mapping can be recorded from the empty deck");
                    Wheel(-120); Click("NewMapping"); MouseStroke(System.Windows.Input.MouseButton.Left);
                    Check(Label("SourceText")=="按鼠标键","a previously bound source stays in capture until a different button is recorded");
                    w.Deck.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left)
                        {RoutedEvent=System.Windows.Input.Mouse.PreviewMouseDownEvent});
                    await Task.Delay(runtime.Prefs.HoldMs + 60);
                    w.Deck.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left)
                        {RoutedEvent=System.Windows.Input.Mouse.PreviewMouseUpEvent});
                    Check(Label("SourceText")=="按鼠标键" && runtime.Prefs.MouseBindings.Length==1,"holding a duplicate button cannot create a second card");
                    MouseStroke(System.Windows.Input.MouseButton.Middle);
                    Key(System.Windows.Input.Key.RightAlt); Key(System.Windows.Input.Key.RightAlt,false);
                    Check(runtime.Prefs.MouseBindings.All(b=>b.Trigger==MouseTrigger.Follow),"every recorded binding follows the physical button");
                    Key(System.Windows.Input.Key.Left);await Settled();Snapshot("Mousekey-tap");
                    CheckLinkSpacing(w.CurrentCard);
                    Key(System.Windows.Input.Key.Right);await Settled();
                    Wheel(-120); Click("NewMapping"); Key(System.Windows.Input.Key.BrowserBack);Key(System.Windows.Input.Key.BrowserBack,false);Chord();
                    Check(runtime.Prefs.MouseBindings.Last().SourceCode=="key:A6","dedicated driver keys can be recorded");
                    Click("Source"); Key(System.Windows.Input.Key.BrowserHome);Key(System.Windows.Input.Key.BrowserHome,false);
                    w.UpdateLayout();
                    Check(w.CurrentCard.SourceCaption.Visibility==Visibility.Visible && Label("SourceText")=="首页",
                        $"driver-reported browser home has a single function label ({w.CurrentCard.SourceCaption.Visibility}, {Label("SourceText")})");
                    Click("Shortcut");
                    var five=new[]{System.Windows.Input.Key.LeftCtrl,System.Windows.Input.Key.RightAlt,System.Windows.Input.Key.LeftShift,
                        System.Windows.Input.Key.F12,System.Windows.Input.Key.D3};
                    foreach(var key in five) Key(key);
                    foreach(var key in five.Reverse()) Key(key,false);
                    w.UpdateLayout();
                    Check(Legend()=="左Ctrl+右Alt+左Shift+F12+3" &&
                        w.CurrentCard.KeyGraphic.ActualWidth >= 100 && Grid.GetColumnSpan(w.CurrentCard.Shortcut)==3 &&
                        w.CurrentCard.Shortcut.ToolTip!.ToString()!.Contains("左 Shift"),
                        "a five-key chord keeps all legends and full names in recorded order");
                    var dense=w.CurrentCard;
                    double centreInCard(FrameworkElement e) => e.TranslatePoint(new Point(e.ActualWidth/2,e.ActualHeight/2),dense).Y;
                    Check(centreInCard(dense.KeyGraphic)<centreInCard(dense.Direction) && centreInCard(dense.Direction)<centreInCard(dense.SourceGroup) &&
                        Bounds(dense.KeyGraphic).Top>=deckBounds.Top && Bounds(dense.SourceGroup).Bottom<=deckBounds.Bottom,
                        "wrapped keyboard legends sit above the connector and mouse within the inner card");
                    var verticalLink=LinkBounds(dense);
                    double above=verticalLink.Top-Bounds(dense.Shortcut).Bottom,below=Bounds(dense.Source).Top-verticalLink.Bottom;
                    Check(Math.Min(above,below)>=2 && Math.Abs(above-below)*System.Windows.Media.VisualTreeHelper.GetDpi(dense).DpiScaleY<=1.05,
                        $"the vertical junction clears both recording targets ({above:F2}/{below:F2} DIP)");
                    Snapshot("Mousekey-five");
                    Wheel(240);await Settled();
                    Point Centre(FrameworkElement e) => e.TranslatePoint(new Point(e.ActualWidth/2,e.ActualHeight/2),w);
                    var arrangement=new FrameworkElement[]{w.CurrentCard.MouseIcon,w.CurrentCard.Direction,w.CurrentCard.KeyGraphic};
                    var original=arrangement.Select(Centre).ToArray();
                    Click("More");Click("EditMappings");await Task.Delay(430);Snapshot("Mousekey-edit");
                    var remove=w.CurrentCard.Remove;
                    var activeCard=w.CurrentCard;
                    var ink=(System.Windows.Media.SolidColorBrush)activeCard.EditShade.Background;
                    Check(ink.Color.R==ink.Color.G && ink.Color.G==ink.Color.B &&
                        activeCard.EditFeedback.Background==ink && activeCard.ConfirmShade.Background==ink,
                        "edit, hover, press and confirmation share the same neutral shade");
                    var labelInk=(System.Windows.Media.SolidColorBrush)activeCard.DeleteLabel.Foreground;
                    Check(labelInk.Color==System.Windows.Media.Color.FromRgb(0x88,0x36,0x4E) &&
                        activeCard.ConfirmLabel.Foreground==labelInk && remove.FocusVisualStyle!=null &&
                        remove.InputHitTest(new Point(remove.ActualWidth/2,remove.ActualHeight/2))!=null,
                        "both centred delete labels keep the original burgundy and keyboard focus cue");
                    var labels=(Grid)remove.Content;
                    labels.Opacity=0;
                    var buttonArea=Bounds(remove);
                    var buttonPixels=new Int32Rect((int)(2*buttonArea.X),(int)(2*buttonArea.Y),
                        (int)(2*buttonArea.Width),(int)(2*buttonArea.Height));
                    var unlabelled=Patch(RenderPanel(),buttonPixels);
                    remove.Visibility=Visibility.Hidden;
                    Check(unlabelled.SequenceEqual(Patch(RenderPanel(),buttonPixels)),"the central action paints only its label over the glass");
                    remove.Visibility=Visibility.Visible;labels.Opacity=1;
                    var mask=(System.Windows.Media.RadialGradientBrush)activeCard.ConfirmShade.OpacityMask;
                    var art=RenderPanel();
                    var frames=new List<(System.Windows.Media.Imaging.BitmapSource image,int time)> { (art,0) };
                    var timer=Stopwatch.StartNew();
                    Click("Remove");
                    double largestRadius=0;
                    bool partial=false, mixedText=false;
                    do
                    {
                        await Task.Delay(18);
                        double radius=mask.RadiusX;
                        partial |= radius>2 && radius<activeCard.ActualWidth*.45;
                        mixedText |= activeCard.ConfirmLabel.Opacity>.04 && activeCard.ConfirmLabel.Opacity<.96;
                        if (radius+.01<largestRadius) throw new InvalidOperationException("Confirmation wave reversed");
                        largestRadius=Math.Max(largestRadius,radius);
                        frames.Add((RenderPanel(),(int)timer.ElapsedMilliseconds));
                    } while (timer.ElapsedMilliseconds<490);
                    var centre=remove.TranslatePoint(new Point(remove.ActualWidth/2,remove.ActualHeight/2),activeCard);
                    double extent=Motion.RevealExtent(mask.Center,activeCard.RenderSize);
                    Check((mask.Center-centre).Length<=remove.ActualWidth/2+1 && Math.Abs(mask.RadiusX-extent)<1 &&
                        (!SystemParameters.ClientAreaAnimation || partial && mixedText) && activeCard.ConfirmLabel.Opacity==1 &&
                        activeCard.DeleteLabel.Visibility==Visibility.Collapsed,
                        "first click expands the graphite shade from the button and crossfades the fixed labels");
                    byte[] Patch(System.Windows.Media.Imaging.BitmapSource bitmap,Int32Rect rect)
                    {
                        var pixels=new byte[rect.Width*rect.Height*4];bitmap.CopyPixels(rect,pixels,rect.Width*4,0);return pixels;
                    }
                    var headerPatch=new Int32Rect(40,15,140,34);
                    Check(frames.All(f=>Patch(art,headerPatch).SequenceEqual(Patch(f.image,headerPatch))),
                        "confirmation never changes a pixel in the homepage header");
                    var whole=frames[^1].image;
                    var area=Bounds(activeCard.Surface);
                    foreach (var location in new[]{new Point(.20,.85),new Point(.80,.85),new Point(.50,.38)})
                    {
                        var sample=new Int32Rect((int)(2*(area.X+area.Width*location.X)),(int)(2*(area.Y+area.Height*location.Y)),1,1);
                        var idle=Patch(art,sample);var confirmed=Patch(whole,sample);
                        double alpha=activeCard.ConfirmShade.Opacity;
                        Check(Enumerable.Range(0,3).All(i=>confirmed[i]<idle[i]-5 &&
                            Math.Abs(confirmed[i]-(idle[i]*(1-alpha)+ink.Color.R*alpha))<=3),
                            "confirmation evenly blends neutral grey into the card at "+location);
                    }
                    string film=Path.Combine(dir,"confirmation-frames");Directory.CreateDirectory(film);
                    for (int i=0;i<frames.Count;i++)
                    {
                        var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
                        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(frames[i].image));
                        using var file=File.Create(Path.Combine(film,$"{i:D2}.png"));png.Save(file);
                    }
                    File.WriteAllLines(Path.Combine(film,"timing.txt"),frames.Select(f=>f.time.ToString()));
                    Snapshot("Mousekey-confirm");
                    Check(arrangement.All(e=>e.IsVisible) && original.SequenceEqual(arrangement.Select(Centre)),
                        "editing and confirming keep every mapping illustration and caption in its original place");
                    Key(System.Windows.Input.Key.Escape);
                    Click("More");
                    Click("More"); Toggle("HideTray",true);Click("More");
                    Check(!ConfigurationStore.Load(path,out _).ShowTrayIcon,"tray preference persists");
                    foreach (var display in System.Windows.Forms.Screen.AllScreens)
                    {
                        var workArea=display.WorkingArea;
                        var middle=new System.Drawing.Point(workArea.Left+workArea.Width/2,workArea.Top+workArea.Height/2);
                        TrayPlacement.Center(hwnd,middle,w.Width,w.Height);
                        await Task.Delay(140);w.UpdateLayout();
                        CheckPopupSize("centred popup on "+display.DeviceName);
                        var centred=System.Windows.Automation.AutomationElement.FromHandle(hwnd).Current.BoundingRectangle;
                        Check(Math.Abs(centred.Left+centred.Width/2-middle.X)<=2 && Math.Abs(centred.Top+centred.Height/2-middle.Y)<=2,
                            "the popup centres on the destination work area on "+display.DeviceName);
                        Wheel(w.PageIndex*120);await Task.Delay(330);await Settled();await CheckEndpointHovers("chord");
                        Wheel(-120);await Task.Delay(330);await Settled();await CheckEndpointHovers("single");
                        var anchor=new System.Drawing.Rectangle(workArea.Right-56,workArea.Bottom-12,20,10);
                        w.OpenFromTray(anchor);
                        await Task.Delay(150);w.UpdateLayout();
                        Check(w.PageIndex==0 && Math.Abs(w.PageOffset)<.1 && !w.Editing && !w.SettingsOpen,
                            "opening via the tray resets both the selected card and its visual offset");
                        CheckPopupSize("tray on "+display.DeviceName);
                        var popup=System.Windows.Automation.AutomationElement.FromHandle(hwnd).Current.BoundingRectangle;
                        Check(popup.Left>=workArea.Left && popup.Right<=workArea.Right+1 && popup.Bottom<=anchor.Top+1 &&
                            anchor.Top-popup.Bottom<22,"the popup stays beside its tray anchor on "+display.DeviceName);
                    }
                    w.AllowClose=true;w.Close();
                }
                MouseSourceChecks.Run(Check);
                await PacketChecks();
                await RecordingChecks.Run(Check);
                var cfg=Path.Combine(dir,"ipc");Directory.CreateDirectory(cfg);
                ConfigurationStore.Save(Path.Combine(cfg,"settings.json"),Settings.WindowsDefaults() with {ShowTrayIcon=false});
                string exe=Environment.GetEnvironmentVariable("MOUSEKEY_TEST_APP")!;
                Process Launch(bool quiet){
                    var psi=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true};
                    if(quiet)psi.ArgumentList.Add("--autostart");psi.ArgumentList.Add("--config-dir");psi.ArgumentList.Add(cfg);return Process.Start(psi)!;
                }
                using var process=Launch(true);
                try
                {
                    await Task.Delay(750);Check(!process.HasExited && CompactIntegration.VisiblePopup(process.Id)==0,"hidden-tray executable starts in background");
                    using(var second=Launch(false)){await second.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(7));Check(second.ExitCode==0,"second launch returns successfully");}
                    await Until(()=>CompactIntegration.VisiblePopup(process.Id)!=0);var first=CompactIntegration.VisiblePopup(process.Id);
                    Check(first!=0,"hidden-tray popup opens in original process");
                    await Task.Delay(200);CompactIntegration.Capture(first,Path.Combine(dir,"Mousekey-native.png"));
                    PostMessage(first,6,0,0);await Until(()=>CompactIntegration.VisiblePopup(process.Id)==0);
                    Check(!process.HasExited,"focus loss dismisses the popup while the listener stays alive");
                    using(var third=Launch(false)){await third.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(7));}
                    await Until(()=>CompactIntegration.VisiblePopup(process.Id)!=0);
                    Check(!process.HasExited,"relaunch restores the same background application");
                }
                finally{if(!process.HasExited)process.Kill(true);await process.WaitForExitAsync();}
            }
            catch(Exception ex){error=1;Console.WriteLine("FAIL "+ex);}
            finally{app.Shutdown();}
        }));
        app.Run();Console.WriteLine($"Portable checks {passed} passed, {error} failed");return error;
    }

    private static async Task PacketChecks()
    {
        var output=new ConcurrentQueue<Native.Input>();
        using var native=new WindowsPlatform(packets=>{foreach(var item in packets)output.Enqueue(item);});
        var adapter=new Adapter(native);
        var settings=Settings.WindowsDefaults() with {HoldMs=300,MouseBindings=[new(MouseKey.Left),
            new(MouseKey.Middle,Keys:[K.F21]),
            new(MouseKey.F13,Keys:[K.LAlt,K.Z])]};
        await using var engine=new EngineHost(adapter,settings);engine.Start();
        var pt=new Native.Point {X=20,Y=20};
        bool Button(MouseKey key,bool down)=>native.RouteButton(key,down,pt,Environment.TickCount64,false);
        int Keys(ushort vk,bool up)=>output.Count(p=>p.Type==1&&p.Union.Keyboard.Key==vk&&((p.Union.Keyboard.Flags&2)!=0)==up);
        Check(!Button(MouseKey.Left,true),"original left down passes through immediately");
        await Until(()=>Keys(0xA5,false)==1);Button(MouseKey.Left,false);await Until(()=>Keys(0xA5,true)==1);
        Check(output.Where(p=>p.Type==1).All(p=>(p.Union.Keyboard.Flags&1)!=0),"hold maps to exactly one native extended-right-Alt down and up");
        await Task.Delay(550);Button(MouseKey.Left,true);adapter.Move(85,20);adapter.Move(20,20);await Task.Delay(400);Button(MouseKey.Left,false);
        Check(Keys(0xA5,false)==1,"out-and-back drag never sends another keyboard chord");
        await Task.Delay(550);adapter.Editable=false;Button(MouseKey.Left,true);await Task.Delay(390);Button(MouseKey.Left,false);
        Check(Keys(0xA5,false)==1,"non-editable target preserves the original left gesture");
        adapter.Editable=true;Check(Button(MouseKey.Middle,true) && Button(MouseKey.Middle,false),"mapped middle clicks suppress their ordinary action");
        await Until(()=>Keys(0x84,true)==1);Check(Keys(0x84,false)==1,"first click sends a complete chosen key");
        adapter.Recording=RecordingActivity.Active;
        adapter.Editable=false;adapter.Window=99;
        Button(MouseKey.Middle,true);Button(MouseKey.Middle,false);await Until(()=>Keys(0x84,true)==2);
        Check(Keys(0x84,false)==2,"the same source finishes recording with a second complete shortcut in another window");
        adapter.Recording=RecordingActivity.Finished;
        Button(MouseKey.Middle,true);Button(MouseKey.Middle,false);await Task.Delay(130);
        Check(Keys(0x84,false)==2 && output.Any(p=>p.Type==0 && p.Union.Mouse.Flags==0x20),"after recording ends the middle button is native outside editors");
        adapter.Editable=true;adapter.Window=42;
        Button(MouseKey.F13,true);Button(MouseKey.F13,false);await Until(()=>Keys(0x5A,true)==1);
        Button(MouseKey.F13,true);Button(MouseKey.F13,false);await Until(()=>Keys(0x5A,true)==2);
        Check(Keys(0xA4,false)==2 && Keys(0xA4,true)==2,"driver F13 maps to two complete left-Alt + Z chords");
    }
    internal sealed class Adapter(WindowsPlatform native):IDesktopPlatform,ITargetProbe
    {
        internal bool Editable=true, Live;
        internal long Window=42;
        internal RecordingActivity Recording=RecordingActivity.Waiting;
        private sealed class Watch(Adapter adapter) : IRecordingWatch {
            public RecordingActivity Check(long now,bool refresh=false)=>adapter.Recording;
            public void Dispose(){}
        }
        public IRecordingWatch? WatchForRecording() { if(Live)return native.WatchForRecording(); Recording=RecordingActivity.Waiting; return new Watch(this); }
        public bool IsMac=>false;public bool PhysicalLeftDown=>native.PhysicalLeftDown;public bool IsDown(MouseKey key)=>native.IsDown(key);
        public bool IsStrokeDown(PointerEvent stroke)=>native.IsStrokeDown(stroke);
        public string ForegroundAppId=>Live?native.ForegroundAppId:"fixture.exe";public long ForegroundWindowId=>Live?native.ForegroundWindowId:Window;public string PermissionStatus=>"fixture";
        public (double X,double Y) PointerPosition=>(20,20); public ITargetProbe Probe=>this;
        public event Action<PointerEvent>? Pointer;public event Action<string>? Faulted{add{}remove{}}
        public void Start(){native.Pointer+=Forward;}public void Dispose(){native.Pointer-=Forward;}
        private void Forward(PointerEvent e)=>Pointer?.Invoke(e);internal void Move(double x,double y)=>Forward(new(PointerKind.Move,x,y,Environment.TickCount64));
        public void SetMappings(Settings s)=>native.SetMappings(s);
        public void ResolveStroke(PointerEvent press,bool consumed)=>native.ResolveStroke(press,consumed);
        public CommitFocus FocusForCommit(TargetSnapshot target,long from)=>Live?native.FocusForCommit(target,from):CommitFocus.Unchanged;
        public IInputSession Begin(VoiceProfile p,bool release)=>native.Begin(p,release);
        public IInputSession BeginMapping(VoiceProfile p,PointerEvent e,bool release,bool down)=>native.BeginMapping(p,e,release,down);
        public void EmergencyRelease()=>native.EmergencyRelease();
        public Task<TargetSnapshot> ProbeAsync(double x,double y,CancellationToken ct)=>Live ? native.Probe.ProbeAsync(x,y,ct) : Task.FromResult(new TargetSnapshot(
            Editable?Editability.Editable:Editability.NotEditable,ForegroundAppId,Window,"Edit","controlled fixture"));
    }
}
