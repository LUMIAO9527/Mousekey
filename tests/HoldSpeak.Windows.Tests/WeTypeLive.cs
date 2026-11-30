using System.Diagnostics;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using HoldSpeak.Core;
using HoldSpeak.Windows;
using Microsoft.Win32;
using K = HoldSpeak.Core.Key;

namespace HoldSpeak.Windows.Tests;

// Opt-in desktop acceptance test. Only the installed IME can put text in these controls.
internal static class WeTypeLive
{
    private static readonly Guid Service = new("86598fb9-66a2-463e-b9c2-aeb906d477ad");
    [ComImport, Guid("71c6e74c-0f28-11d8-a82a-00065b84435c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IProfiles
    {
        [PreserveSig] int Activate(uint type, ushort language, in Guid service, in Guid profile, nint layout, uint flags);
    }
    [DllImport("msctf.dll")] private static extern int TF_CreateInputProcessorProfiles([MarshalAs(UnmanagedType.IUnknown)] out object profiles);
    [DllImport("user32.dll", SetLastError=true)] private static extern bool SetCursorPos(int x,int y);
    private static void SelectLocalIme()
    {
        using var profiles = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\CTF\TIP\{{{Service:D}}}\LanguageProfile\0x00000804");
        string? registered = profiles?.GetSubKeyNames().FirstOrDefault();
        if (!Guid.TryParse(registered,out var profile)) throw new InvalidOperationException("WeType profile unavailable");
        Marshal.ThrowExceptionForHR(TF_CreateInputProcessorProfiles(out var manager));
        try { Marshal.ThrowExceptionForHR(((IProfiles)manager).Activate(1,0x0804,Service,profile,0,0x10000000)); }
        finally { Marshal.ReleaseComObject(manager); }
    }
    private static HashSet<CaptureStream> WeTypeStreams()
    {
        var streams=CaptureSessions.Read() ?? throw new InvalidOperationException("Microphone session inventory unavailable");
        return streams.Where(s => Path.GetFileNameWithoutExtension(Native.ProcessImage(s.Process))?.StartsWith("wetype",StringComparison.OrdinalIgnoreCase)==true).ToHashSet();
    }
    private static async Task<bool> Wait(Func<bool> condition,int ms)
    {
        var timer=Stopwatch.StartNew();
        do { if(condition())return true; await Task.Delay(90); } while(timer.ElapsedMilliseconds<ms);
        return condition();
    }
    internal static async Task Click(Control control)
    {
        var dest=control.PointToScreen(new Point(control.ActualWidth/2,control.ActualHeight/2));
        var expected=new WindowInteropHelper(Window.GetWindow(control)).Handle;
        if (Environment.GetEnvironmentVariable("HOLDSPEAK_LIVE_POINTER")=="parent")
        {
            Console.WriteLine($"click requested at {Environment.TickCount64}");
            Console.WriteLine($"POINTER {Environment.ProcessId} {expected} {(int)Math.Round(dest.X)} {(int)Math.Round(dest.Y)}");
            Console.Out.Flush();
            var ack=await Task.Run(Console.ReadLine).WaitAsync(TimeSpan.FromSeconds(6));
            if(ack!="clicked")throw new InvalidOperationException("Native test click did not reach the selected control");
            return;
        }
        await Task.Run(()=>CompactIntegration.Move(dest));
        await Task.Delay(65);
        Native.GetCursorPos(out var p);
        if(Native.GetAncestor(Native.WindowFromPoint(p),2)!=expected)throw new InvalidOperationException("The target control is covered");
        CompactIntegration.Mouse(2);await Task.Delay(70);CompactIntegration.Mouse(4);
    }

    internal static int Run(string settingsPath,string audioFile)
    {
        var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        int result=1;
        var editor=new TextBox {AcceptsReturn=true,FontSize=18,Margin=new(12),VerticalContentAlignment=VerticalAlignment.Center};
        var away=new Button {Content="测试窗口",Margin=new(12)};
        var other=new TextBox {Height=24,Margin=new(12,0,12,6)};
        var awayPanel=new DockPanel();DockPanel.SetDock(other,Dock.Bottom);awayPanel.Children.Add(other);awayPanel.Children.Add(away);
        var area=SystemParameters.WorkArea;
        var original=new Window {Title="HoldSpeak · 原输入框",Content=editor,Width=278,Height=122,Left=area.Left+35,Top=area.Top+60,ShowInTaskbar=false,Topmost=true};
        var second=new Window {Title="HoldSpeak · 另一个窗口",Content=awayPanel,Width=220,Height=125,Left=area.Left+325,Top=area.Top+60,ShowInTaskbar=false,Topmost=true};
        Native.GetCursorPos(out var oldPointer);
        static bool Matches(string text) => new[]{"公园","桃花","开了"}.Count(text.Contains)>=2;
        app.Dispatcher.BeginInvoke(new Action(async () => {
            Process? host=null;bool began=false;
            try
            {
                var prefs=File.Exists(settingsPath)||File.Exists(settingsPath+".bak") ? ConfigurationStore.Load(settingsPath,out _) : Settings.WindowsDefaults();
                var rules=(prefs.MouseBindings??[]).ToList();var index=rules.FindIndex(r=>r.Button==MouseKey.Left);
                var left=(index<0 ? new MouseBinding(MouseKey.Left) : rules[index]) with {Keys=[K.LAlt,K.Z],EditableOnly=true};
                if(index<0)rules.Insert(0,left);else rules[index]=left;
                if(index<0 || !prefs.KeysFor(prefs.MouseBindings![index]).SequenceEqual(left.Keys!) || !prefs.MouseBindings[index].EditableOnly)
                    ConfigurationStore.Save(settingsPath,prefs with {MouseBindings=rules.ToArray()});
                Console.WriteLine("mapping=left -> LAlt+Z; source="+Path.GetFullPath(settingsPath));
                if(WeTypeStreams().Count!=0)throw new InvalidOperationException("WeType was recording before the test");
                bool liveSpeech = audioFile == "--speak";
                using var sound = liveSpeech ? null : new SoundPlayer(audioFile);
                sound?.Load();
                var psi=ProcessProbe.ChildStartInfo("--marked-gesture-host");
                psi.RedirectStandardInput=psi.RedirectStandardOutput=true;
                psi.ArgumentList.Add(settingsPath);
                host=Process.Start(psi)!;
                if(await host.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10))!="ready")throw new Exception("Input listener failed to start");
                second.Show();original.Show();Program.FocusFixture(editor);await Task.Delay(180);
                SelectLocalIme();await Task.Delay(300);
                Console.WriteLine("editor IME="+WindowsInputMethods.Current()?.Name+", targetForeground="+(Native.GetForegroundWindow()==new WindowInteropHelper(original).Handle));
                await Click(editor);
                began=await Wait(()=>WeTypeStreams().Count>0,5000);
                Console.WriteLine($"capture after mapped start={began}");
                if(!began)throw new InvalidOperationException("WeType did not open a microphone session");
                if (sound != null)
                    await Task.Run(sound.PlaySync);
                else
                {
                    original.Title = "请读：今天公园里的桃花开了";
                    Console.WriteLine("Microphone ready for the spoken test phrase (12 seconds).");
                    await Task.Delay(TimeSpan.FromSeconds(12));
                }
                await Task.Delay(650);
                if(Environment.GetEnvironmentVariable("HOLDSPEAK_LIVE_CONTROL")=="1")
                {
                    await Click(editor);
                    bool idle=await Wait(()=>WeTypeStreams().Count==0,4500);
                    await Wait(()=>Matches(editor.Text),4000);
                    Console.WriteLine($"same-editor control: stopped={idle}, originalLength={editor.Text.Length}, phrase={Matches(editor.Text)}");
                    if(idle && Matches(editor.Text)) result=0;
                    return;
                }
                Console.WriteLine($"before switching: mic={WeTypeStreams().Count}, originalLength={editor.Text.Length}");
                await Click(away);
                bool awayFocused=await Wait(()=>new WindowInteropHelper(second).Handle==Native.GetForegroundWindow(),900);
                await Task.Delay(180);
                bool continued=WeTypeStreams().Count>0;
                Console.WriteLine($"second window foreground={awayFocused}, capture after focus change={continued}, originalLength={editor.Text.Length}");
                if(!awayFocused)throw new InvalidOperationException("Focus change was not observed");
                if(continued)
                {
                    await Click(away);
                    bool ended=await Wait(()=>WeTypeStreams().Count==0,4500);
                    Console.WriteLine($"capture ended after second outside click={ended}, originalForeground={Native.GetForegroundWindow()==new WindowInteropHelper(original).Handle}, editorFocused={editor.IsKeyboardFocused}");
                    if(!ended)throw new InvalidOperationException("WeType was still recording after the outside click");
                }
                await Wait(()=>Matches(editor.Text)||Matches(other.Text),4200);
                Console.WriteLine($"transcript originalLength={editor.Text.Length}, matchesSpokenPhrase={Matches(editor.Text)}, otherLength={other.Text.Length}");
                if(Matches(editor.Text) && other.Text.Length==0)result=0;
            }
            catch(Exception e){ Console.WriteLine("LIVE TEST: "+e.Message); }
            finally
            {
                if(began && WeTypeStreams().Count>0)
                {
                    Program.FocusFixture(editor);await Task.Delay(100);
                    if(Native.GetForegroundWindow()==new WindowInteropHelper(original).Handle)
                    {
                        using var output=new WindowsPlatform();
                        using var escape=output.BeginMapping(new(){WindowsKeys=[K.Escape]},new(PointerKind.Down,0,0,0),false,false);
                        escape.End();await Wait(()=>WeTypeStreams().Count==0,1800);
                    }
                    Console.WriteLine("cleanup capture active="+(WeTypeStreams().Count>0));
                }
                if(host!=null)
                {
                    if(!host.HasExited){host.StandardInput.WriteLine();host.StandardInput.Flush();try{await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));}catch(TimeoutException){host.Kill(true);}}
                    host.Dispose();
                }
                Native.GetCursorPos(out var current);
                Native.GetWindowThreadProcessId(Native.WindowFromPoint(current),out var owner);
                if(owner==(uint)Environment.ProcessId)SetCursorPos(oldPointer.X,oldPointer.Y);
                original.Close();second.Close();app.Shutdown();
            }
        }));
        app.Run();
        return result;
    }
}
