using System.Text;
using System.Text.Json;
using Avalonia;
using HoldSpeak.Core;
using HoldSpeak.Mac;
#if WINDOWS
using HoldSpeak.Windows;
#endif

namespace HoldSpeak.App;

internal static class Program
{
    internal static bool SmokeTest;
    internal static bool UiSmokeTest;
    internal static bool AutoStarted;
    internal static InputMethodInfo[] ListInputMethods()
    {
#if WINDOWS
        return WindowsInputMethods.List();
#else
        return MacInputMethods.List();
#endif
    }
    internal static InputMethodInfo? CurrentInputMethod()
    {
#if WINDOWS
        return WindowsInputMethods.Current();
#else
        return MacInputMethods.Current();
#endif
    }
    [STAThread]
    public static int Main(string[] args)
    {
        UiSmokeTest = args.Contains("--smoke-autostart-ui");
        SmokeTest = args.Contains("--smoke-test") || UiSmokeTest;
        AutoStarted = args.Contains("--autostart");
        int configIndex = Array.IndexOf(args, "--config-dir");
        if (configIndex >= 0)
        {
            if (configIndex + 1 >= args.Length || string.IsNullOrWhiteSpace(args[configIndex + 1])) return 1;
            Environment.SetEnvironmentVariable("HOLDSPEAK_CONFIG_DIR", Path.GetFullPath(args[configIndex + 1]));
        }
#if WINDOWS
        if (args.Contains("--benchmark-input-method"))
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            var samples = new List<double>(); InputMethodInfo? input = null;
            for (int i = 0; i < 21; i++)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew(); input = WindowsInputMethods.Current();
                if (i > 0) samples.Add(watch.Elapsed.TotalMilliseconds);
            }
            samples.Sort(); Console.WriteLine(JsonSerializer.Serialize(new { input, samples = samples.Count, medianMs = samples[10], p95Ms = samples[18], maxMs = samples[19] }, ConfigurationStore.Json)); return 0;
        }
        if (args.Contains("--inspect-input-method"))
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.WriteLine(JsonSerializer.Serialize(WindowsInputMethods.Inspect(), ConfigurationStore.Json)); return 0;
        }
#endif
        if (args.Contains("--benchmark-startup"))
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using var probe = new ProcessProbe(); using var timeout = new CancellationTokenSource(5000);
            var recoveryTask = Task.Run(() => new RecoveryClient());
            bool detection = args.Contains("--with-detection");
            var probeTask = detection ? probe.WarmupAsync(timeout.Token) : Task.CompletedTask;
            try
            {
                Task.WhenAll(recoveryTask, probeTask).GetAwaiter().GetResult();
                using var guardian = recoveryTask.Result;
                Console.WriteLine(JsonSerializer.Serialize(new { readyMs = watch.ElapsedMilliseconds, scope = "background prerequisites ready; excludes UI rendering", detectionEnabled = detection }));
                return 0;
            }
            catch { if (recoveryTask.IsCompletedSuccessfully) recoveryTask.Result.Dispose(); throw; }
        }
        if (args.Contains("--list-applications"))
        {
            Console.WriteLine(JsonSerializer.Serialize(ListApplications(), ConfigurationStore.Json)); return 0;
        }
#if WINDOWS
        if (args.Contains("--inspect-desktop"))
        {
            string? report = null; Exception? error = null;
            string? onlyApp = args.SkipWhile(a => a != "--only-app").Skip(1).FirstOrDefault();
            var inspect = new Thread(() => { try { report = JsonSerializer.Serialize(DesktopInspector.InspectKnownApplications(onlyApp), ConfigurationStore.Json); } catch (Exception ex) { error = ex; } }) { IsBackground = true };
            inspect.SetApartmentState(ApartmentState.MTA); inspect.Start();
            if (!inspect.Join(20000)) return 3;
            if (error != null) return 4;
            Console.WriteLine(report); return 0;
        }
#endif
        if (args.Contains("--recovery-stdio")) return RecoveryWorker();
        if (args.Contains("--probe-stdio"))
        {
            if (OperatingSystem.IsMacOS()) { ProbeWorker(); return 0; }
            var thread = new Thread(ProbeWorker) { IsBackground = false };
            if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.MTA);
            thread.Start(); thread.Join(); return 0;
        }
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) { Console.Error.WriteLine("HoldSpeak supports Windows and macOS."); return 1; }
        // A second engine could duplicate global shortcuts. Lock only this user's configuration directory.
        Directory.CreateDirectory(AppPaths.Directory);
        FileStream instance;
        try { instance = new(Path.Combine(AppPaths.Directory, "instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return 2; }
        using (instance) BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<DesktopApp>().UsePlatformDetect();
#if WINDOWS
    private static int RecoveryWorker() => InputWorkers.Recover(WindowsPlatform.RecoverKeys);
    private static void ProbeWorker() => InputWorkers.Probe(WindowsProbe.Warmup, WindowsProbe.Inspect, WindowsProbe.FocusForCommit);
#else
    private static int RecoveryWorker() => InputWorkers.Recover(MacPlatform.RecoverKeys);
    private static void ProbeWorker() => InputWorkers.Probe(MacProbe.Warmup, MacProbe.Inspect);
#endif
    internal static IDesktopPlatform CreatePlatform()
    {
#if WINDOWS
        return new WindowsPlatform();
#else
        return new MacPlatform();
#endif
    }
    internal static ApplicationOption[] ListApplications()
    {
#if WINDOWS
        return WindowsApplications.List();
#else
        return MacApplications.List();
#endif
    }
}

internal static class AppPaths
{
    static AppPaths() { } // Initialize only after Main has applied --config-dir.
    internal static readonly string Directory = Path.GetFullPath(Environment.GetEnvironmentVariable("HOLDSPEAK_CONFIG_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HoldSpeak"));
    internal static string Settings => Path.Combine(Directory, "settings.json");
}
