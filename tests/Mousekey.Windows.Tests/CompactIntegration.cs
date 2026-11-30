using Mousekey.Core;
using Mousekey.Windows;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using K = Mousekey.Core.Key;
using WKey = System.Windows.Input.Key;

namespace Mousekey.Windows.Tests;

internal static class CompactIntegration
{
    private const uint Mark = 0x48535141;
    private static int passes, failures;
    private static string scratch = "";
    private static readonly HashSet<uint> fixtureProcesses = [(uint)Environment.ProcessId];
    private static string Exe => Environment.GetEnvironmentVariable("MOUSEKEY_TEST_APP") ?? throw new Exception("Set MOUSEKEY_TEST_APP to the published exe");
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint hwnd, uint msg,nint w,nint l);

    internal static int MarkedHost(string? settings = null)
    {
        var p=new WindowsPlatform();
        var host=new EngineHost(p,settings != null ? ConfigurationStore.Load(settings,out _) : Settings.WindowsDefaults() with {MouseBindings=[
            new(MouseKey.Left, Keys:[K.F22]),new(MouseKey.Middle, Keys:[K.F21])]});
        var logDirectory=Path.Combine(Environment.GetEnvironmentVariable("MOUSEKEY_TEST_ARTIFACTS")!,settings == null ? "compact" : "wetype");
        Directory.CreateDirectory(logDirectory);
        var log=Path.Combine(logDirectory,"input.log");
        using var writer=TextWriter.Synchronized(new StreamWriter(log) { AutoFlush=true });
        p.Pointer+=e=>{ writer.WriteLine($"{e.TimeMs} {e.Kind} {e.Button} {e.Stroke} at {e.X},{e.Y}"); };
        host.Changed+=s=>writer.WriteLine($"{Environment.TickCount64} {s.Code} {s.Target?.Reason} {s.Message}");
        var dispatcher=Dispatcher.CurrentDispatcher;
        try
        {
            host.Start();
            Console.WriteLine("ready"); Console.Out.Flush();
            _=Task.Run(()=>{Console.ReadLine();dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);});
            Dispatcher.Run(); return 0;
        }
        finally { host.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
    internal static int Run()
    {
        scratch=Path.Combine(Environment.GetEnvironmentVariable("MOUSEKEY_TEST_ARTIFACTS") ?? Environment.CurrentDirectory,"compact");
        Directory.CreateDirectory(scratch);
        var app=new Application();
        var edit=new TextBox {Text="abcdefghijklmnopqrstuvwxyz 0123456789",FontSize=18,Height=42,Margin=new(8)};
        var read=new TextBox {Text="Read only",IsReadOnly=true,Height=32,Margin=new(8)};
        var file=new Button {Content="Fixture file",Height=40,Margin=new(8),AllowDrop=true};
        var drop=new Border {Height=48,Margin=new(8),Background=System.Windows.Media.Brushes.Silver,AllowDrop=true,Child=new TextBlock {Text="Drop here"}};
        var panel=new StackPanel();foreach(UIElement item in new UIElement[]{edit,read,file,drop}) panel.Children.Add(item);
        var w=new Window{Title="Mousekey local test",Width=420,Height=310,Content=panel,WindowStartupLocation=WindowStartupLocation.Manual,Left=45,Top=45,Topmost=true};
        var downs=new List<WKey>();var ups=new List<WKey>();
        Native.HookProc outputMonitor = (code, message, data) => {
            if (code >= 0 && message is 0x100 or 0x101 or 0x104 or 0x105)
            {
                var packet=Marshal.PtrToStructure<Native.Keyboard>(data);
                Native.GetWindowThreadProcessId(Native.GetForegroundWindow(),out uint pid);
                if (packet.Extra==Native.Marker && pid==Environment.ProcessId)
                    (message is 0x100 or 0x104 ? downs : ups).Add(System.Windows.Input.KeyInterop.KeyFromVirtualKey((int)packet.Key));
            }
            return Native.CallNextHookEx(0,code,message,data);
        };
        var outputHook=Native.SetWindowsHookEx(13,outputMonitor,Native.GetModuleHandle(null),0);
        if(outputHook==0)throw new System.ComponentModel.Win32Exception();
        bool dropped=false, dragging=false; System.Windows.Point press=default;
        string testFile=Path.Combine(scratch,"sample.txt");File.WriteAllText(testFile,"Mousekey");
        file.PreviewMouseLeftButtonDown+=(_,e)=>press=e.GetPosition(file);
        file.PreviewMouseMove+=(_,e)=>{
            if(dragging || e.LeftButton!=System.Windows.Input.MouseButtonState.Pressed || Math.Abs(e.GetPosition(file).X-press.X)<SystemParameters.MinimumHorizontalDragDistance)return;
            dragging=true; var payload=new DataObject(DataFormats.FileDrop,new[]{testFile});DragDrop.DoDragDrop(file,payload,DragDropEffects.Copy);dragging=false;
        };
        drop.DragOver+=(_,e)=>{e.Effects=DragDropEffects.Copy;e.Handled=true;};
        drop.Drop+=(_,e)=>{dropped=e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Contains(testFile);e.Handled=true;};
        Native.GetCursorPos(out var original);
        w.Loaded+=async(_,_)=>{
            try
            {
                var hwnd=new WindowInteropHelper(w).Handle;
                void Foreground(){Program.FocusFixture(edit);}
                await Program.FocusFixtureAsync(edit);
                var ep=edit.PointToScreen(new Point(8,18));var end=edit.PointToScreen(new Point(125,18));
                var fixtureHost = ProcessProbe.ChildStartInfo("--marked-gesture-host");
                fixtureHost.RedirectStandardInput = fixtureHost.RedirectStandardOutput = true;
                using(var engine=Process.Start(fixtureHost)!)
                {
                    try
                    {
                        if(await engine.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(9))!="ready")throw new Exception("Test listener failed to start");
                        Foreground(); await Task.Delay(120); if(RootAt(ep)!=hwnd)throw new Exception("Fixture is covered"); Console.WriteLine($"fixture expected={hwnd}, foreground={Native.GetForegroundWindow()} ({WindowsPlatform.AppId(Native.GetForegroundWindow())}), editor={ep}");Move(ep); await Task.Delay(70); Mouse(2);await WaitForInput(()=>downs.Contains(WKey.F22));Mouse(4);await WaitForInput(()=>ups.Contains(WKey.F22));
                        Console.WriteLine($"left packets {downs.Count(k=>k==WKey.F22)} down / {ups.Count(k=>k==WKey.F22)} up");
                        Check(downs.Count(k=>k==WKey.F22)==1 && ups.Count(k=>k==WKey.F22)==1,"editable left hold sends one start and one end");
                        Mouse(2);await Task.Delay(40);Mouse(4);await WaitForInput(()=>ups.Count(k=>k==WKey.F22)==2);
                        Check(downs.Count(k=>k==WKey.F22)==2 && ups.Count(k=>k==WKey.F22)==2,
                            "tapping the same mouse button sends one complete press of the same key");
                        int starts=downs.Count(k=>k==WKey.F22);
                        await Task.Delay(550);edit.Select(0,0);Move(ep);Mouse(2);await Task.Delay(40);Move(end);await Task.Delay(650);Mouse(4);await Task.Delay(100);
                        Check(edit.SelectionLength>0 && downs.Count(k=>k==WKey.F22)==starts,
                            $"normal left drag selects real textbox text with no shortcut ({edit.SelectionLength} characters, {downs.Count(k=>k==WKey.F22)-starts} shortcuts)");
                        var fp=file.PointToScreen(new Point(20,18));var dp=drop.PointToScreen(new Point(40,18));
                        await Task.Run(async () => {
                            Move(fp);Mouse(2);
                            try { await Task.Delay(700);Move(new Point(fp.X+12,fp.Y));await Task.Delay(150);Move(dp);await Task.Delay(180); }
                            finally {Mouse(4);}
                        });await Task.Delay(140);
                        Check(dropped && downs.Count(k=>k==WKey.F22)==starts,"stationary hold and drag transfers a real FileDrop payload without voice");
                        Move(read.PointToScreen(new Point(10,14)));Mouse(2);await Task.Delay(720);Mouse(4);await Task.Delay(100);
                        Check(downs.Count(k=>k==WKey.F22)==starts,"read-only field preserves long press");
                        Foreground();Move(ep);Mouse(0x20);Mouse(0x40);await WaitForInput(()=>ups.Contains(WKey.F21));
                        Check(downs.Contains(WKey.F21) && ups.Contains(WKey.F21),"first middle click delivers one complete chord");
                        Mouse(0x20);Mouse(0x40);await WaitForInput(()=>ups.Count(k=>k==WKey.F21)>=2);
                        Check(ups.Count(k=>k==WKey.F21)==2,"second middle click delivers a second chord");
                        int beforeReplay = downs.Count(k => k == WKey.F22);
                        Mouse(2, Native.Marker); Mouse(4, Native.Marker);
                        await Task.Delay(320);
                        Check(downs.Count(k => k == WKey.F22) == beforeReplay, "Mousekey's own replay cannot activate the same mapping");
                    }
                    finally {if(!engine.HasExited){engine.StandardInput.WriteLine();engine.StandardInput.Flush();}await EndProcess(engine);}
                }
                w.Topmost=false;
                string cfg=Path.Combine(scratch,"portable");Directory.CreateDirectory(cfg);var json=Path.Combine(cfg,"settings.json");
                ConfigurationStore.Save(json,Settings.WindowsDefaults() with {ShowTrayIcon=false,MouseBindings=[
                    new(MouseKey.Left),new(MouseKey.F13, Keys:[K.F22]),new(MouseKey.F14, Keys:[K.F21]),
                    new(MouseKey.Extra,Keys:[K.F19],Trigger:MouseTrigger.Tap,SourceCode:"key:76")]});
                using var product=Start(Exe,"--autostart","--config-dir",cfg);
                fixtureProcesses.Add((uint)product.Id);
                try
                {
                    await Task.Delay(1150);product.Refresh();
                    Check(!product.HasExited && VisiblePopup(product.Id)==0,"portable starts with settings and tray hidden by saved preference");
                    using(var second=Start(Exe,"--config-dir",cfg)){await second.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(7));Check(second.ExitCode==0,"second invocation exits after wake request");}
                    await Until(()=>{product.Refresh();return VisiblePopup(product.Id)!=0;});
                    var main=VisiblePopup(product.Id);
                    var ui=AutomationElement.FromHandle(main);
                    Check(ui.Current.Name=="Mousekey" && Math.Abs(ui.Current.BoundingRectangle.Height*1.4-ui.Current.BoundingRectangle.Width)<4,"same process opens the compact landscape settings");
                    async Task<AutomationElement> Find(string id)
                    {
                        var condition = new PropertyCondition(AutomationElement.AutomationIdProperty, id);
                        AutomationElement? visible = null;
                        try
                        {
                            await Until(() => {
                                if (VisiblePopup(product.Id) != main) return false;
                                ui = AutomationElement.FromHandle(main);
                                var frame = ui.Current.BoundingRectangle;
                                visible = ui.FindAll(TreeScope.Descendants, condition).Cast<AutomationElement>().FirstOrDefault(el => {
                                    var bounds = el.Current.BoundingRectangle;
                                    return !el.Current.IsOffscreen && !bounds.IsEmpty &&
                                        frame.Contains(new Point(bounds.Left+bounds.Width/2,bounds.Top+bounds.Height/2));
                                });
                                return visible != null;
                            });
                        }
                        catch (TimeoutException)
                        {
                            var items=ui.FindAll(TreeScope.Descendants,condition).Cast<AutomationElement>();
                            Console.WriteLine($"UIA {id}: frame={ui.Current.BoundingRectangle}, visible={VisiblePopup(product.Id)}, candidates=" +
                                string.Join(" | ",items.Select(a=>$"{a.Current.BoundingRectangle} off={a.Current.IsOffscreen}")));
                            Console.WriteLine($"UIA framework={ui.Current.FrameworkId}; descendants=" +
                                string.Join(",",ui.FindAll(TreeScope.Descendants,System.Windows.Automation.Condition.TrueCondition).Cast<AutomationElement>()
                                    .Select(e=>e.Current.AutomationId).Where(id=>id.Length>0).Take(20)));
                            throw;
                        }
                        return visible!;
                    }
                    await Task.Delay(180); Capture(main,Path.Combine(scratch,"window.png"));
                    var left=(await Find("Shortcut")).Current.BoundingRectangle;
                    var right=(await Find("Source")).Current.BoundingRectangle;
                    Check(left.Right<right.Left,"the keyboard recording control is on the left and mouse recording is on the right");
                    var middle=new Point((left.Right+right.Left)/2,left.Top+left.Height/2);
                    foreach(var (at,state) in new[]{
                        (middle,"idle"),(new Point(left.Left+left.Width/2,middle.Y),"key"),(new Point(right.Left+right.Width/2,middle.Y),"mouse")})
                    {
                        Move(at);await Task.Delay(210);
                        Capture(main,Path.Combine(scratch,"hover-"+state+".png"));
                    }
                    Move(new Point(left.Left+left.Width/2,left.Top+left.Height/2));Mouse(2);await Task.Delay(45);Mouse(4);
                    await Task.Delay(140);
                    Check((await Find("Shortcut")).Current.Name=="按快捷键","clicking the left-hand keycap starts shortcut recording");
                    async Task PointerClick(string id,uint down=2,uint up=4)
                    {
                        var rect=(await Find(id)).Current.BoundingRectangle;
                        Move(new Point(rect.Left+rect.Width/2,rect.Top+rect.Height/2));
                        Mouse(down);await Task.Delay(55);Mouse(up);
                    }
                    await PointerClick("CancelRecording");await Task.Delay(140);
                    Move(new Point(right.Left+right.Width/2,right.Top+right.Height/2));Mouse(2);await Task.Delay(45);Mouse(4);
                    await Task.Delay(150);
                    Check((await Find("Source")).Current.Name=="按鼠标键","clicking the right-hand mouse starts gesture recording");
                    await PointerClick("CancelRecording");await Task.Delay(140);
                    var swipe=new Point(right.Left+right.Width/2,right.Top+right.Height/2);
                    double travel = ui.Current.BoundingRectangle.Width * .32;
                    Move(swipe);Mouse(2);await Task.Delay(60);
                    Move(new Point(swipe.X-travel/2,swipe.Y));await Task.Delay(60);
                    Move(new Point(swipe.X-travel,swipe.Y));await Task.Delay(50);
                    Mouse(4);await Task.Delay(285);
                    Check((await Find("Source")).Current.Name.Contains("F13"),"swiping across a record button changes card without entering recording");
                    Check(ConfigurationStore.Load(json,out _).MouseBindings!.Length == 4,"card navigation preserves saved rules");
                    w.Topmost=true;Foreground();Move(ep);Mouse(2);Mouse(4);await Task.Delay(260);product.Refresh();
                    Check(!product.HasExited && VisiblePopup(product.Id)==0,"losing focus keeps the same background instance");
                    Foreground();Move(ep);Mouse(2);Mouse(4);await Task.Delay(260);downs.Clear();ups.Clear();
                    Key(0x7C,false);await Task.Delay(820);Key(0x7C,true);await Task.Delay(150);
                    Check(downs.Count(k=>k==WKey.F22)==1 && ups.Count(k=>k==WKey.F22)==1,"published exe receives driver F13 and sends one complete chord to a native text field");
                    Key(0x7D,false);Key(0x7D,true);await Task.Delay(250);bool firstTap=downs.Contains(WKey.F21)&&ups.Contains(WKey.F21);
                    Key(0x7D,false);Key(0x7D,true);await Task.Delay(210);
                    Check(firstTap && ups.Count(k=>k==WKey.F21)==2,"published exe handles two driver F14 clicks");
                    Key(0x76,false);Key(0x76,true);await WaitForInput(()=>ups.Contains(WKey.F19));
                    Check(downs.Count(k=>k==WKey.F19)==1 && ups.Count(k=>k==WKey.F19)==1,"published exe maps a dedicated driver key outside the legacy F13–F24 range");
                    w.Topmost=false;using(var reopen=Start(Exe,"--config-dir",cfg)){await reopen.WaitForExitAsync();}
                    await Until(()=>{product.Refresh();return VisiblePopup(product.Id)!=0;});
                    Check(VisiblePopup(product.Id)!=0,"hidden-tray settings reopen after closing");
                    await Task.Delay(160);
                    async Task Invoke(string id) =>
                        ((InvokePattern)(await Find(id)).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                    Check((await Find("Source")).Current.Name=="录制鼠标键 左键","reopening after leaving the second card starts on the first mapping");
                    async Task OpenDraft()
                    {
                        PostMessage(main,0x020E,(nint)(480L<<16),0);
                        await Task.Delay(330);
                        await PointerClick("NewMapping");
                        await Find("CancelRecording");
                        await Task.Delay(480);
                    }
                    var beforeDraft=File.ReadAllText(json);
                    await OpenDraft();
                    Key(0x1B,false);Key(0x1B,true);await Task.Delay(100);
                    Check((await Find("Source")).Current.Name=="按鼠标键" && File.ReadAllText(json)==beforeDraft,
                        "Esc leaves mouse-button recording ready for its source");
                    await PointerClick("CancelRecording");await Task.Delay(480);
                    Check((await Find("Source")).Current.Name=="录制鼠标键 左键" && File.ReadAllText(json)==beforeDraft,
                        "a physical click on Back cancels mouse recording without binding the click");
                    await OpenDraft();
                    await PointerClick("Source",8,16);await Task.Delay(120);
                    Check((await Find("Shortcut")).Current.Name=="按快捷键","recording a free mouse button enters the keyboard step");
                    await PointerClick("CancelRecording");await Task.Delay(480);
                    Check((await Find("Source")).Current.Name=="录制鼠标键 左键" && File.ReadAllText(json)==beforeDraft,
                        "Back from keyboard recording discards the partial mapping and keeps the popup open");
                    await Invoke("More"); await Task.Delay(370); await Invoke("EditMappings"); await Task.Delay(330);
                    var frame=ui.Current.BoundingRectangle;
                    var mask=(await Find("RemoveMapping")).Current.BoundingRectangle;
                    var center=new Point(mask.Left+mask.Width/2,mask.Top+mask.Height/2);
                    var swatch=new Point(frame.Left+frame.Width*.17,frame.Top+frame.Height*.80);
                    (int red,int green,int blue) Sample(Point point)
                    {
                        if(RootAt(point)!=main) throw new InvalidOperationException("Edit card is covered");
                        var dc=GetDC(0);
                        try { uint color=GetPixel(dc,(int)point.X,(int)point.Y);return ((int)(color&255),(int)((color>>8)&255),(int)((color>>16)&255)); }
                        finally {ReleaseDC(0,dc);}
                    }
                    Move(new Point(frame.Left+frame.Width*.31,frame.Top+frame.Height*.13));await Task.Delay(230);
                    var normalTone=Sample(swatch);
                    var ovalCorner=new Point(mask.Left+mask.Width*.12,mask.Top+mask.Height*.12);
                    var ovalInside=new Point(mask.Left+mask.Width*.22,center.Y);
                    Move(swatch);await Task.Delay(230);
                    var cornerBefore=Sample(ovalCorner);
                    var insideBefore=Sample(ovalInside);
                    Move(center);await Task.Delay(240);var hoverTone=Sample(swatch);
                    Check(Sample(ovalCorner)==cornerBefore && Sample(ovalInside)==insideBefore,
                        "moving from the card to the delete label preserves the same glass surface");
                    int spread((int red,int green,int blue) tone) =>
                        Math.Max(tone.red,Math.Max(tone.green,tone.blue))-Math.Min(tone.red,Math.Min(tone.green,tone.blue));
                    Check(hoverTone.red<normalTone.red-3 && hoverTone.green<normalTone.green-3 &&
                        hoverTone.blue<normalTone.blue-3 && spread(hoverTone)<=spread(normalTone)+1,
                        "hover deepens all colour channels together across the card");
                    Move(ovalCorner);Mouse(2);await Task.Delay(45);Mouse(4);
                    Check((await Find("RemoveMapping")).Current.Name.StartsWith("删除"),"a click inside the bounding box but outside the oval does not arm deletion");
                    Move(center);
                    Mouse(2);await Task.Delay(55);Move(new Point(center.X-travel/2,center.Y));await Task.Delay(65);
                    Move(new Point(center.X-travel,center.Y));await Task.Delay(50);Mouse(4);await Task.Delay(270);
                    Check(ConfigurationStore.Load(json,out _).MouseBindings!.Length==4 && (await Find("RemoveMapping")).Current.Name.Contains("F13"),
                        "dragging the delete overlay changes card without deleting");
                    var saved=File.ReadAllText(json);
                    var action=await Find("RemoveMapping");
                    var actionBounds=action.Current.BoundingRectangle;
                    Move(swatch);Mouse(2);await Task.Delay(60);Mouse(4);await Task.Delay(120);
                    Check(action.Current.Name.StartsWith("删除") && File.ReadAllText(json)==saved,
                        "clicking the shaded area outside the button keeps the card unarmed");
                    Move(center);await Task.Delay(175);var beforePress=Sample(swatch);
                    Mouse(2);await Task.Delay(180);var pressed=Sample(swatch);Mouse(4);
                    Check(pressed.red<beforePress.red-3 && pressed.green<beforePress.green-3 &&
                        pressed.blue<beforePress.blue-3,"press feedback reaches the far edge of the same card");
                    await Until(()=>action.Current.Name.StartsWith("确认删除"));
                    Check(action.Current.BoundingRectangle==actionBounds && File.ReadAllText(json)==saved,
                        "first click renames the same button in place without deleting");
                    Key(0x1B,false);Key(0x1B,true);
                    await Until(()=>action.Current.Name.StartsWith("删除"));
                    Check(File.ReadAllText(json)==saved,"Escape preserves the mapping");
                    Move(center);Mouse(2);await Task.Delay(65);Mouse(4);await Task.Delay(85);
                    Mouse(2);await Task.Delay(65);Mouse(4);
                    await Until(()=>ConfigurationStore.Load(json,out _).MouseBindings!.Length==3);
                    Check(!ConfigurationStore.Load(json,out _).MouseBindings!.Any(binding=>binding.Button==MouseKey.F13),
                        "two complete clicks at the identical position remove exactly the chosen fixture mapping");
                    await Invoke("DoneEditing");await Task.Delay(500);
                    await OpenDraft();
                    await PointerClick("Source",8,16);await Task.Delay(140);
                    Key(0xA0,false);
                    try { w.Topmost=true;Foreground();await Until(()=>Native.GetForegroundWindow()==hwnd); }
                    finally { Key(0xA0,true); }
                    string external=edit.Text;
                    Key(0x51,false);Key(0x51,true);await Until(()=>edit.Text!=external);
                    Check(VisiblePopup(product.Id)==main && (await Find("Shortcut")).Current.Name=="按快捷键" &&
                        ConfigurationStore.Load(json,out _).MouseBindings!.Length==3,
                        "the keyboard draft survives loss of focus while an external editor receives its own input");
                    w.Topmost=false;
                    using(var wake=Start(Exe,"--config-dir",cfg)){await wake.WaitForExitAsync();}
                    await Until(()=>Native.GetForegroundWindow()==main);
                    Check((await Find("Shortcut")).Current.Name=="按快捷键","reopening a live recording resumes the same step");
                    Key(0x1B,false);Key(0x1B,true);
                    await Until(()=>ConfigurationStore.Load(json,out _).MouseBindings!.Length==4);
                    var escaped=ConfigurationStore.Load(json,out _).MouseBindings!.Last();
                    Check(escaped.Button==MouseKey.Right && escaped.Keys!.SequenceEqual(new[]{K.Escape}),
                        "physical Esc saves the recorded shortcut with the pending source and no stale modifier");
                    Key(0x1B,false);Key(0x1B,true);await Task.Delay(150);product.Refresh();
                    Check(!product.HasExited && VisiblePopup(product.Id)==0,"Escape dismisses popup to background");
                    int escapePresses=ups.Count(k=>k==WKey.Escape);
                    w.Topmost=true;Foreground();Move(ep);Mouse(8);await Task.Delay(80);Mouse(16);
                    await WaitForInput(()=>ups.Count(k=>k==WKey.Escape)>escapePresses);
                    Check(ups.Count(k=>k==WKey.Escape)==escapePresses+1,"the new mouse mapping delivers Esc to a native editor");
                }
                finally{if(!product.HasExited)product.Kill(true);await EndProcess(product);}
            }
            catch(Exception ex){failures++;Console.WriteLine("FAIL "+ex);}
            finally {
                if(Native.GetCursorPos(out var point) && RootAt(new Point(point.X,point.Y))==new WindowInteropHelper(w).Handle)
                { Mouse(4);Mouse(0x40);SetCursorPos(original.X,original.Y); }
                w.Close();
            }
        };
        try { app.Run(w); } finally { Native.UnhookWindowsHookEx(outputHook); GC.KeepAlive(outputMonitor); }
        Console.WriteLine($"Compact integration {passes} passed, {failures} failed");return failures==0?0:1;
    }
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Native.Point p);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd,uint flags);
    private static nint RootAt(Point p)=>GetAncestor(WindowFromPoint(new Native.Point {X=(int)p.X,Y=(int)p.Y}),2);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback,nint data);
    private delegate bool EnumWindowsProc(nint hwnd,nint data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(nint hwnd,System.Text.StringBuilder text,int capacity);
    internal static nint VisiblePopup(int processId)
    {
        nint found=0;
        EnumWindows((hwnd,_)=>{
            Native.GetWindowThreadProcessId(hwnd,out uint id);
            if(id!=processId || !IsWindowVisible(hwnd))return true;
            var title=new System.Text.StringBuilder(64);GetWindowText(hwnd,title,title.Capacity);
            if(title.ToString()!="Mousekey")return true;found=hwnd;return false;
        },0);return found;
    }
    private static void Check(bool test,string name){if(test)passes++;else failures++;Console.WriteLine((test?"PASS ":"FAIL ")+name);}
    private static async Task WaitForInput(Func<bool> condition)
    { for (int i=0; i<35 && !condition(); i++) await Task.Delay(65); }
    private static async Task Until(Func<bool> predicate)
    {for(int i=0;i<65;i++){if(predicate())return;await Task.Delay(80);}throw new TimeoutException("Expected native window/process state");}
    private static Process Start(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        return Process.Start(psi)!;
    }
    private static async Task EndProcess(Process p)
    {try{await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));}catch(TimeoutException){p.Kill(true);await p.WaitForExitAsync();}}
    internal static void Mouse(uint flags, nuint marker = Mark)
    {
        if (!Native.GetCursorPos(out var point)) throw new InvalidOperationException("Test pointer unavailable");
        Native.GetWindowThreadProcessId(Native.WindowFromPoint(point),out uint pid);
        if (!fixtureProcesses.Contains(pid)) throw new InvalidOperationException("Pointer left the test windows");
        Send(new(){Type=0,Union=new(){Mouse=new(){Flags=flags,Extra=marker}}});
    }
    private static void Key(ushort key,bool up)
    {
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(),out uint pid);
        if (!fixtureProcesses.Contains(pid)) throw new InvalidOperationException("Test window lost keyboard focus");
        Send(new(){Type=1,Union=new(){Keyboard=new(){Key=key,Flags=up?2u:0u,Extra=Mark}}});
    }
    internal static void Move(Point p)
    {
        var destination=new Native.Point {X=(int)Math.Round(p.X),Y=(int)Math.Round(p.Y)};
        Native.GetWindowThreadProcessId(Native.WindowFromPoint(destination),out uint pid);
        if(!fixtureProcesses.Contains(pid))throw new InvalidOperationException("Test window is covered");
        if(!SetCursorPos(destination.X,destination.Y) || !Native.GetCursorPos(out var current) ||
            Math.Abs(current.X-p.X)>2 || Math.Abs(current.Y-p.Y)>2)
            throw new InvalidOperationException("Test pointer did not reach the fixture");
        Send(new(){Type=0,Union=new(){Mouse=new(){X=1,Flags=0x2001,Extra=Mark}}});

    }
    private static void Send(Native.Input input)
    {if(Native.SendInput(1,[input],Marshal.SizeOf<Native.Input>())!=1)throw new System.ComponentModel.Win32Exception();}
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint hwnd,nint hdc,uint flags);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd,nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc,int x,int y);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint source);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint source,int w,int h);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    internal static void Capture(nint hwnd,string file)
    {
        var rect=AutomationElement.FromHandle(hwnd).Current.BoundingRectangle;var dc=GetDC(hwnd);var copy=CreateCompatibleDC(dc);
        var bmp=CreateCompatibleBitmap(dc,(int)rect.Width,(int)rect.Height);var old=SelectObject(copy,bmp);
        try
        {
            if(!PrintWindow(hwnd,copy,2))throw new IOException("Window image unavailable");
            var image=Imaging.CreateBitmapSourceFromHBitmap(bmp,0,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));using var stream=File.Create(file);png.Save(stream);
        }
        finally{SelectObject(copy,old);DeleteObject(bmp);DeleteDC(copy);ReleaseDC(hwnd,dc);}
    }
}
