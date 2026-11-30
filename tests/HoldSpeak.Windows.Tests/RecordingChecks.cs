using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using HoldSpeak.Core;
using HoldSpeak.Windows;
using K = HoldSpeak.Core.Key;
using WKey = System.Windows.Input.Key;

namespace HoldSpeak.Windows.Tests;

internal static class RecordingChecks
{
    internal static async Task Run(Action<bool,string> check)
    {
        var old = new CaptureStream(70,"call");
        var voice = new CaptureStream(35,"dictation");
        var other = new CaptureStream(80,"unrelated");
        HashSet<CaptureStream> current = [old];
        using var watch = new RecordingWatch([old], () => current, pid => pid == 35 || pid == 70, 0);
        current.Add(other);
        check(watch.Check(100,true)==RecordingActivity.Waiting,"existing calls and another application's new microphone stream do not arm a stop");
        current.Add(voice);
        check(watch.Check(300,true)==RecordingActivity.Active,"a new capture session belonging to the input provider is followed");
        current.Remove(voice);
        check(watch.Check(480,true)==RecordingActivity.Finished,"the other microphone user cannot prolong dictation");

        if (uint.TryParse(Environment.GetEnvironmentVariable("HOLDSPEAK_TEST_IME_PID"), out uint provider))
            check(InputProviders.Owns(provider), "installed input method identified from the registered input service and its executable");
        var editor = new TextBox { Text="local recording fixture" };
        var button = new Button { Content="local focus fixture" };
        var a = new Window { Title="HoldSpeak input test",Width=275,Height=85,Content=editor,ShowInTaskbar=false,Left=70,Top=85 };
        var b = new Window { Title="HoldSpeak focus test",Width=275,Height=85,Content=button,ShowInTaskbar=false,Left=370,Top=85 };
        using var mic = new MicrophoneSession();
        int commands = 0;
        void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key != WKey.F21) return;
            commands++;
            if (mic.Active) mic.Stop(); else if (editor.IsKeyboardFocused) mic.Start();
        }
        a.PreviewKeyUp += OnKey; b.PreviewKeyUp += OnKey;
        a.Show(); b.Show();
        using var native = new WindowsPlatform();
        var route = new PortableChecks.Adapter(native) { Live=true };
        var settings = Settings.WindowsDefaults() with { MouseBindings=[new(MouseKey.F13, Keys:[K.F21])] };
        await using var engine = new EngineHost(route,settings);
        engine.Start();
        async Task Click(Control control)
        {
            var hwnd = new WindowInteropHelper(Window.GetWindow(control)).Handle;
            if (Native.GetForegroundWindow()!=hwnd) throw new Exception("Test window lost the foreground");
            var at=control.PointToScreen(new Point(10,10));var point = new Native.Point { X=(int)at.X,Y=(int)at.Y };
            native.RouteButton(MouseKey.F13,true,point,Environment.TickCount64,false,hwnd,hwnd);
            native.RouteButton(MouseKey.F13,false,point,Environment.TickCount64,false,hwnd,hwnd);
            await Task.Delay(330);
        }
        try
        {
            await Program.FocusFixtureAsync(button); await Click(button);
            check(commands==0,"non-editable native control receives no dictation command");
            await Program.FocusFixtureAsync(editor); await Click(editor);
            check(commands==1 && mic.Active && CaptureSessions.Read()?.Any(s => s.Process==Environment.ProcessId)==true,
                  "focused Windows editor starts a real WASAPI capture session");
            await Program.FocusFixtureAsync(button);
            check(mic.Active && button.IsKeyboardFocused,"capture stays active while a second native window has focus");
            await Click(button);
            check(commands==2 && !mic.Active,"original mapping stops the capture from a non-editable second window");
            check(editor.IsKeyboardFocused && a.IsActive,"the finishing shortcut reaches the original editor");
            await Program.FocusFixtureAsync(button); await Click(button);
            check(commands==2,"after the capture closes, later taps outside are native");
            await Program.FocusFixtureAsync(editor); await Click(editor);
            check(mic.Active && commands==3,"the editor can start a new independent session");
            mic.Stop();
            await Program.FocusFixtureAsync(button); await Click(button);
            check(commands==3 && !mic.Active,"self-terminated dictation cannot be restarted from another window");
        }
        finally { a.Close(); b.Close(); }
    }

    // Open a shared capture session without requesting a capture buffer or reading any samples.
    private sealed class MicrophoneSession : IDisposable
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class Devices { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevices { void EnumAudioEndpoints(); void GetDefaultAudioEndpoint(int flow,int role,out IDevice device); }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevice { void Activate(in Guid id,uint context,nint parameters,[MarshalAs(UnmanagedType.Interface)] out IClient client); }
        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IClient
        {
            void Initialize(int mode,uint flags,long duration,long period,nint format,in Guid session);
            void GetBufferSize(); void GetStreamLatency(); void GetCurrentPadding(); void IsFormatSupported();
            void GetMixFormat(out nint format); void GetDevicePeriod(); void Start(); void Stop();
        }
        private readonly IClient client;
        internal bool Active { get; private set; }
        internal MicrophoneSession()
        {
            var devices=(IDevices)new Devices();
            try
            {
                devices.GetDefaultAudioEndpoint(1,1,out var device);
                try { device.Activate(typeof(IClient).GUID,23,0,out client); }
                finally { Marshal.ReleaseComObject(device); }
                client.GetMixFormat(out var format);
                try { client.Initialize(0,0,2000000,0,format,Guid.NewGuid()); }
                finally { Marshal.FreeCoTaskMem(format); }
            }
            finally { Marshal.ReleaseComObject(devices); }
        }
        internal void Start() { client.Start(); Active=true; }
        internal void Stop() { client.Stop(); Active=false; }
        public void Dispose() { if (Active) Stop(); Marshal.ReleaseComObject(client); }
    }
}
