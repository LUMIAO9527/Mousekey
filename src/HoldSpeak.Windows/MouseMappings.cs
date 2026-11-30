using System.Collections.Concurrent;
using System.Diagnostics;
using HoldSpeak.Core;

namespace HoldSpeak.Windows;

public sealed partial class WindowsPlatform
{
    private Settings? mappingSettings;
    private Key[]? recordingShortcut;
    public CommitFocus FocusForCommit(TargetSnapshot target, long fromWindow)
    {
        using var limit = new CancellationTokenSource(750);
        try
        {
            var result = probe.FocusForCommit(target,fromWindow,limit.Token).GetAwaiter().GetResult();
            return result.Editability == Editability.Editable && result.ControlId == target.ControlId &&
                ForegroundWindowId == target.WindowId ? CommitFocus.Restored : CommitFocus.Unavailable;
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.IO.IOException or InvalidOperationException)
        { return CommitFocus.Unavailable; }
    }
    public IRecordingWatch? WatchForRecording() => RecordingWatch.Open();
    public void SetRecordingShortcut(Key[]? keys) => Volatile.Write(ref recordingShortcut, keys);
    public bool IsStrokeDown(PointerEvent stroke) => stroke.Stroke == 0 ? IsDown(stroke.Button) :
        activeStrokes.TryGetValue(stroke.Source, out var active) && active == stroke.Stroke;
    private int mappedDown;
    private readonly ConcurrentDictionary<MouseSource, long> activeStrokes = new();
    private readonly Dictionary<MouseSource, (long Time, Native.Point Point)> lastPresses = [];
    private long nextStroke;
    private readonly ConcurrentDictionary<long, CapturedStroke> captured = new();

    private sealed class CapturedStroke(MouseSource source)
    {
        internal readonly MouseSource Source = source;
        internal int Decision, Released;
        internal bool DownForwarded;
    }

    public bool IsDown(MouseKey button) => button == MouseKey.Left ? PhysicalLeftDown :
        activeStrokes.ContainsKey(new(button));

    public void SetMappings(Settings settings) => Volatile.Write(ref mappingSettings, settings);

    private bool IsExternalStop(uint key)
    {
        var chord = Volatile.Read(ref recordingShortcut);
        if (chord == null) return false;
        bool matched = false;
        foreach (var part in chord)
        {
            if (!KeyCatalog.TryWindows(part, out var vk, out _)) return false;
            if (vk == key) matched = true;
            else if (Native.GetAsyncKeyState(vk) >= 0) return false;
        }
        return matched;
    }

    internal nint MappedMouse(int code, nuint message, nint data, Native.Mouse e)
    {
        nint Pass() => Native.CallNextHookEx(mouseHook, code, message, data);
        long now = Environment.TickCount64;
        if (message == 0x200)
        {
            if (mappedDown != 0) Pointer?.Invoke(new(PointerKind.Move, e.Point.X, e.Point.Y, now));
            return Pass();
        }
        MouseKey? match = message switch
        {
            0x201 or 0x202 => MouseKey.Left,
            0x204 or 0x205 => MouseKey.Right,
            0x207 or 0x208 => MouseKey.Middle,
            0x20B or 0x20C when e.Data >> 16 == 1 => MouseKey.Back,
            0x20B or 0x20C when e.Data >> 16 == 2 => MouseKey.Forward,
            _ => null
        };
        if (match is not { } button)
        {
            if (mappedDown != 0 && message is 0x20A or 0x20E)
                Pointer?.Invoke(new(PointerKind.Cancel, 0, 0, now));
            return Pass();
        }
        bool down = message is 0x201 or 0x204 or 0x207 or 0x20B;
        return MappedButton(button, down, e.Point, now) ? 1 : Pass();
    }

    private bool MappedButton(MouseKey button, bool down, Native.Point point, long now, string code = "")
    {
        nint foreground = Native.ForegroundRoot();
        nint control = Native.WindowFromPoint(point);
        nint root = Native.RootWindow(control);
        Native.GetWindowThreadProcessId(button >= MouseKey.F13 ? foreground : control, out uint pid);
        var gui = new Native.GuiThread { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.GuiThread>() };
        if (down) Native.GetGUIThreadInfo(Native.GetWindowThreadProcessId(foreground, out _), ref gui);
        return RouteButton(button, down, point, now, pid == Environment.ProcessId, root, foreground, gui.Focus, control, code);
    }

    internal bool RouteButton(MouseKey button, bool down, Native.Point point, long now, bool settingsWindow,
        long window = 0, long foreground = 0, long focus = 0, long control = 0, string sourceCode = "")
    {
        var source = new MouseSource(button, sourceCode);
        bool capturesNative = button != MouseKey.Left && (button != MouseKey.Extra || MouseSourceCode.TryVirtualKey(sourceCode, out _));
        if (button == MouseKey.Left) Volatile.Write(ref leftDown, down ? 1 : 0);
        if (down)
        {
            var settings = Volatile.Read(ref mappingSettings);
            var rule = settings is { Enabled: true } ? settings.MouseBindings?.FirstOrDefault(b => b.Source == source) : null;
            if (rule == null || settingsWindow)
            {
                if (button == MouseKey.Left && Volatile.Read(ref recordingShortcut) != null)
                    Pointer?.Invoke(new(PointerKind.FocusChange, 0, 0, now));
                if (mappedDown != 0) Pointer?.Invoke(new(PointerKind.Cancel, 0, 0, now));
                return false;
            }
            if (activeStrokes.ContainsKey(source)) return capturesNative;
            long id = ++nextStroke;
            activeStrokes[source] = id;
            Interlocked.Increment(ref mappedDown);
            bool multi = lastPresses.TryGetValue(source, out var last) && now - last.Time <= Native.GetDoubleClickTime() &&
                Math.Abs(point.X - last.Point.X) <= Native.GetSystemMetrics(36) &&
                Math.Abs(point.Y - last.Point.Y) <= Native.GetSystemMetrics(37);
            lastPresses[source] = (now, point);
            if (capturesNative) captured[id] = new(source);
            double scale = Math.Max(96u, Native.GetDpiForWindow(Native.GetForegroundWindow())) / 96.0;
            Pointer?.Invoke(new(PointerKind.Down, point.X, point.Y, now, scale, multi, button, id, window, foreground, focus, control, sourceCode));
            return capturesNative;
        }
        if (!activeStrokes.TryRemove(source, out var stroke)) return false;
        Interlocked.Decrement(ref mappedDown);
        var wasCaptured = captured.TryGetValue(stroke, out var item);
        if (wasCaptured) Volatile.Write(ref item!.Released, 1);
        Pointer?.Invoke(new(PointerKind.Up, point.X, point.Y, now, Button: button, Stroke: stroke, SourceCode: sourceCode));
        if (wasCaptured)
        {
            ThreadPool.QueueUserWorkItem(_ => FlushStroke(stroke, item!));
            return true;
        }
        if (button == MouseKey.Left && Interlocked.Exchange(ref suppressUp, 0) == 1) return true;
        return false;
    }

    public void ResolveStroke(PointerEvent press, bool consumed)
    {
        if (!captured.TryGetValue(press.Stroke, out var stroke)) return;
        Interlocked.CompareExchange(ref stroke.Decision, consumed ? 2 : 1, 0);
        FlushStroke(press.Stroke, stroke);
    }

    private void FlushStroke(long id, CapturedStroke stroke)
    {
        lock (stroke)
        {
            if (stroke.Decision == 0 || !captured.ContainsKey(id)) return;
            try
            {
                if (stroke.Decision == 1 && !stroke.DownForwarded)
                { deliver([MouseInput(stroke.Source, false)]); stroke.DownForwarded = true; }
                if (Volatile.Read(ref stroke.Released) == 0) return;
                if (stroke.DownForwarded) deliver([MouseInput(stroke.Source, true)]);
                captured.TryRemove(id, out _);
            }
            catch (System.ComponentModel.Win32Exception) { captured.TryRemove(id, out _); }
        }
    }

    private static Native.Input MouseInput(MouseSource source, bool up)
    {
        var button = source.Button;
        if (MouseSourceCode.TryVirtualKey(source.Code, out var vk))
            return new() { Type = 1, Union = new() { Keyboard = new() { Key = (ushort)vk,
                Flags = (up ? 2u : 0u) | (vk is >= 0xA6 and <= 0xB7 ? 1u : 0u), Extra = Native.Marker } } };
        if (button is >= MouseKey.F13 and <= MouseKey.F24) return KeyInput(Key.F13 + (button - MouseKey.F13), up);
        uint flags = button switch
        {
            MouseKey.Right => up ? 0x10u : 0x08u,
            MouseKey.Middle => up ? 0x40u : 0x20u,
            _ => up ? 0x100u : 0x80u
        };
        uint data = button == MouseKey.Back ? 1u : button == MouseKey.Forward ? 2u : 0u;
        return new() { Type = 0, Union = new() { Mouse = new() { Flags = flags, Data = data, Extra = Native.Marker } } };
    }
}
