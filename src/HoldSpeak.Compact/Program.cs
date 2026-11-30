using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.Threading;
using System.Windows;
using HoldSpeak.Core;
using HoldSpeak.Windows;

namespace HoldSpeak.Compact;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--apply-update",var parent,var config,var digest]) return PortableUpdate.Apply(parent,config,digest);
        if (args.Contains("--recovery-stdio")) return InputWorkers.Recover(WindowsPlatform.RecoverKeys);
        if (args.Contains("--probe-stdio"))
        {
            var worker = new Thread(() => InputWorkers.Probe(WindowsProbe.Warmup, WindowsProbe.Inspect, WindowsProbe.FocusForCommit));
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start(); worker.Join();
            return 0;
        }
        var at = Array.IndexOf(args, "--config-dir");
        if (at >= 0 && at + 1 >= args.Length) return 2;
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(at >= 0 ? args[at + 1] : Path.Combine(AppContext.BaseDirectory, "data")));
        bool background = args.Contains("--autostart");
        try
        {
            if (IsBelowDesktopIntegrity())
            {
                if (!background)
                    MessageBox.Show("请把 HoldSpeak 复制到普通应用目录后运行，以便向输入框发送快捷键。",
                        "HoldSpeak", MessageBoxButton.OK, MessageBoxImage.Information);
                return 5;
            }
            Directory.CreateDirectory(directory);
            string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory.ToUpperInvariant())))[..24];
            using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\HoldSpeak.Show." + id);
            var lockPath = Path.Combine(directory, "instance.lock");
            FileStream instance;
            try { instance = new(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read); }
            catch (IOException) when (File.Exists(lockPath))
            {
                if (!background)
                {
                    using var reader = new StreamReader(new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                    if (uint.TryParse(reader.ReadToEnd(), out var pid)) AllowSetForegroundWindow(pid);
                    show.Set();
                }
                return 0;
            }
            using (instance)
            {
                instance.SetLength(0); instance.Write(Encoding.ASCII.GetBytes(Environment.ProcessId.ToString())); instance.Flush();
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                using var runtime = new Runtime(Path.Combine(directory, "settings.json"), app.Dispatcher);
                var window = new MainWindow(runtime);
                app.MainWindow = window;
                var registration = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => app.Dispatcher.BeginInvoke(window.OpenSettings), null, Timeout.Infinite, false);
                try
                {
                    runtime.OpenFromTray = window.OpenFromTray;
                    runtime.Quit = () => { window.AllowClose = true; app.Shutdown(); };
                    runtime.InitializeTray();
                    int status=Array.FindIndex(args,arg=>arg is "--updated" or "--update-restored");
                    if (status>=0 && status+2<args.Length)
                    {
                        bool updated=args[status]=="--updated";
                        window.ShowUpdateResult(updated);
                        PortableUpdate.Complete(args[status+1],args[status+2],updated);
                    }
                    else if (!background) window.OpenSettings();
                    app.Dispatcher.BeginInvoke(new Action(runtime.Start));
                    return app.Run();
                }
                finally { registration.Unregister(null); window.AllowClose = true; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or Win32Exception)
        {
            if (!background) MessageBox.Show(ex.Message, "HoldSpeak", MessageBoxButton.OK, MessageBoxImage.Information);
            return 1;
        }
    }
    private static bool IsBelowDesktopIntegrity()
    {
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
        // TOKEN_MANDATORY_LABEL contains a SID_AND_ATTRIBUTES followed by its integrity SID.
        int capacity = 2 * IntPtr.Size + SecurityIdentifier.MaxBinaryLength;
        var buffer = Marshal.AllocHGlobal(capacity);
        try
        {
            const int tokenIntegrityLevel = 25;
            if (!GetTokenInformation(identity.AccessToken, tokenIntegrityLevel, buffer, capacity, out _))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var sid = Marshal.ReadIntPtr(buffer);
            const int mediumIntegrity = 0x2000;
            return Marshal.ReadInt32(GetSidSubAuthority(sid, 0)) < mediumIntegrity;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, nint buffer, int size, out int length);
    [DllImport("advapi32.dll")]
    private static extern nint GetSidSubAuthority(nint sid, uint index);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint pid);
}
