using System;
using System.Drawing;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Mousekey.Core;
using Mousekey.Windows;
using Forms = System.Windows.Forms;

namespace Mousekey.Compact;

internal sealed class Runtime : IDisposable
{
    private readonly string path;
    private readonly Dispatcher ui;
    private readonly SemaphoreSlim serial = new(1);
    private Settings prefs;
    private EngineHost? engine;
    private WindowsPlatform? platform;
    private RawMouseSources? raw;
    private bool recordingMouse;
    internal event Action<MouseSource, SourceEdge, long>? SourceRecorded;
    internal void SetSourceRecording(bool value)
    {
        recordingMouse = value;
        UpdateRawSources();
    }

    private void UpdateRawSources()
    {
        bool needed = recordingMouse || Prefs.MouseBindings!.Any(b => b.Button == MouseKey.Extra && !MouseSourceCode.TryVirtualKey(b.SourceCode, out _));
        if (needed && raw == null)
            raw = new RawMouseSources((code, edge, time) =>
            {
                if (recordingMouse) SourceRecorded?.Invoke(new(MouseKey.Extra, code), edge, time);
                else Volatile.Read(ref platform)?.ReceiveRawButton(code, edge, time);
            });
        else if (!needed && raw != null) { raw.Dispose(); raw = null; }
    }
    private Forms.NotifyIcon? tray;
    private Forms.ContextMenuStrip? menu;
    private Icon? icon;
    private volatile bool closing, started;
    internal ILoginItem LoginItem { get; }
    internal string ConfigDirectory => Path.GetDirectoryName(Path.GetFullPath(path))!;
    internal Settings Prefs => Volatile.Read(ref prefs);
    internal Action<Rectangle>? OpenFromTray;
    internal Action? Quit;

    internal Runtime(string path, Dispatcher ui, ILoginItem? loginItem = null)
    {
        this.path = path; this.ui = ui;
        LoginItem = loginItem ?? new WindowsLoginItem(Environment.ProcessPath!, Path.GetDirectoryName(Path.GetFullPath(path))!);
        if (LoginItem is WindowsLoginItem windowsLogin)
        {
            try { windowsLogin.MigratePreviousName(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        prefs = File.Exists(path) || File.Exists(path + ".bak") ? ConfigurationStore.Load(path, out _) : Settings.WindowsDefaults();
        var bindings = prefs.MouseBindings ?? [new MouseBinding(MouseKey.Left)];
        prefs = prefs with { Enabled = true, MouseBindings = bindings.Select(b=>b with { EditableOnly=true }).ToArray() };
    }
    internal void InitializeTray()
    {
        using var resource = Application.GetResourceStream(new Uri("pack://application:,,,/mousekey.ico"))!.Stream;
        using var original = new Icon(resource, Forms.SystemInformation.SmallIconSize);
        icon = (Icon)original.Clone(); menu = new Forms.ContextMenuStrip();
        Rectangle anchor = default;
        menu.Opening += (_, _) => anchor = TrayPlacement.IconBounds();
        menu.Items.Add("打开设置", null, (_, _) => OpenFromTray?.Invoke(anchor));
        menu.Items.Add("隐藏托盘图标", null, (_, _) => Save(Prefs with { ShowTrayIcon = false }));
        tray = new Forms.NotifyIcon { Text = "Mousekey", Icon = icon, ContextMenuStrip = menu, Visible = prefs.ShowTrayIcon };
        tray.MouseClick += (_,e) => { if(e.Button == Forms.MouseButtons.Left) OpenFromTray?.Invoke(TrayPlacement.IconBounds()); };
    }
    internal void SetPopupVisible(bool visible)
    {
        if (tray != null) tray.Text = visible ? "" : "Mousekey";
    }
    internal void Start() { started = true; UpdateRawSources(); _ = Reconcile(); }
    internal void Save(Settings next)
    {
        var old = Prefs;
        ConfigurationStore.Save(path, next);
        Volatile.Write(ref prefs, next);
        UpdateRawSources();
        if (tray != null) tray.Visible = next.ShowTrayIcon;
        if (started && (old with { ShowTrayIcon = next.ShowTrayIcon }) != next) _ = Reconcile();
    }
    private async Task Reconcile()
    {
        await serial.WaitAsync().ConfigureAwait(false);
        try
        {
            if (closing) return;
            var next = Prefs;
            if (next.MouseBindings is { Length: 0 })
            {
                if (engine != null) { Volatile.Write(ref platform, null); await engine.DisposeAsync().ConfigureAwait(false); engine = null; }
                return;
            }
            if (engine == null)
            {
                var input = new WindowsPlatform();
                var host = new EngineHost(input, next);
                Volatile.Write(ref platform, input);
                engine = host;
                host.Changed += status => { if (status.State == GestureState.Suspended) ExitWhenUnavailable(); };
                await Task.Run(host.Start).ConfigureAwait(false);
            }
            else engine.Configure(next);
        }
        catch
        {
            if (engine != null) { Volatile.Write(ref platform, null); await engine.DisposeAsync().ConfigureAwait(false); engine = null; }
            ExitWhenUnavailable();
        }
        finally { serial.Release(); }
    }
    private void ExitWhenUnavailable()
    {
        if (!closing && !ui.HasShutdownStarted) ui.BeginInvoke(() => Quit?.Invoke());
    }
    public void Dispose()
    {
        closing = true;
        raw?.Dispose(); raw = null;
        if (tray != null) { tray.Visible = false; tray.Dispose(); }
        menu?.Dispose(); icon?.Dispose();
        serial.Wait();
        try { engine?.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        finally { serial.Release(); }
    }
}
