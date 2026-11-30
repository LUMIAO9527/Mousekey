using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Interop;
using System.Windows.Threading;
using HoldSpeak.Core;

namespace HoldSpeak.Windows;

public enum SourceEdge { Down, Up, Removed }

internal sealed class RawButtonState(Action<string, SourceEdge> emit)
{
    private readonly Dictionary<(nint Device, byte Report), HashSet<string>> pressed = [];
    private readonly Dictionary<string, int> owners = [];

    internal void Update(nint device, byte report, HashSet<string> next)
    {
        var key = (device, report);
        pressed.TryGetValue(key, out var previous);
        if (previous != null)
            foreach (var code in previous)
                if (!next.Contains(code)) Release(code, SourceEdge.Up);
        foreach (var code in next)
        {
            if (previous?.Contains(code) == true) continue;
            int count = owners.GetValueOrDefault(code);
            owners[code] = count + 1;
            if (count == 0) emit(code, SourceEdge.Down);
        }
        if (next.Count == 0) pressed.Remove(key);
        else pressed[key] = next;
    }

    private void Release(string code, SourceEdge edge)
    {
        if (--owners[code] != 0) return;
        owners.Remove(code); emit(code, edge);
    }

    internal void Remove(nint device)
    {
        foreach (var key in pressed.Keys.Where(k => k.Device == device).ToArray())
        {
            var old = pressed[key]; pressed.Remove(key);
            foreach (var code in old) Release(code, SourceEdge.Removed);
        }
    }
}

// Raw input supplements the five Windows mouse messages with capabilities advertised by
// the mouse or its companion HID collections. Registrations are local to this process.
public sealed class RawMouseSources : IDisposable
{
    private const uint Mouse = 0, Hid = 2, Info = 0x2000000B, Name = 0x20000007, Preparsed = 0x20000005;
    private static readonly uint Header = (uint)(8 + 2 * IntPtr.Size);
    private readonly HwndSource sink;
    private readonly RawButtonState state;
    private readonly DispatcherTimer scan;
    private readonly Dictionary<nint, int> mice = [];
    private readonly Dictionary<nint, uint> masks = [];
    private readonly Dictionary<nint, RawHidButtons> parsers = [];
    private readonly HashSet<(ushort Page, ushort Usage)> registered = [];
    private nint buffer;
    private uint capacity;
    private bool disposed;

    [StructLayout(LayoutKind.Sequential)] private struct Device { public nint Handle; public uint Type; }
    [StructLayout(LayoutKind.Sequential)] private struct Registration { public ushort Page, Usage; public uint Flags; public nint Target; }
    private sealed record Collection(nint Handle, ushort Vendor, ushort Product, ushort Page, ushort Usage);

    public RawMouseSources(Action<string, SourceEdge, long> dispatch)
    {
        state = new((code, edge) => dispatch(code, edge, Environment.TickCount64));
        sink = new HwndSource(new HwndSourceParameters("HoldSpeak mouse input") { ParentWindow = -3, WindowStyle = 0 });
        scan = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(350) };
        scan.Tick += (_, _) => { scan.Stop(); Refresh(); };
        sink.AddHook(Message);
        Refresh();
    }

    private nint Message(nint hwnd, int message, nint w, nint l, ref bool handled)
    {
        if (disposed) return 0;
        if (message == 0x00FE)
        {
            if (w == 2) { state.Remove(l); masks.Remove(l); parsers.Remove(l); mice.Remove(l); }
            scan.Stop(); scan.Start();
        }
        else if (message == 0x00FF) Read(l);
        return 0;
    }

    private void Refresh()
    {
        uint count = 0, unit = (uint)Marshal.SizeOf<Device>();
        if (GetRawInputDeviceList(null, ref count, unit) == uint.MaxValue || count > 4096) return;
        var list = new Device[count];
        uint n = GetRawInputDeviceList(list, ref count, unit);
        if (n == uint.MaxValue) { scan.Start(); return; }
        var models = new HashSet<(ushort, ushort)>();
        var collections = new List<Collection>();
        var present = new HashSet<nint>();
        foreach (var d in list.Take((int)n))
        {
            present.Add(d.Handle);
            if (d.Type is not (Mouse or Hid)) continue;
            var info = new byte[32]; info[0] = 32; uint length = 32;
            if (GetRawInputDeviceInfo(d.Handle, Info, info, ref length) == uint.MaxValue) continue;
            if (d.Type == Mouse)
            {
                mice[d.Handle] = Math.Min(32, (int)BitConverter.ToUInt32(info, 12));
                length = 0;
                GetRawInputDeviceInfo(d.Handle, Name, null, ref length);
                if (length is 0 or > 4096) continue;
                var name = new StringBuilder((int)length);
                if (DeviceName(d.Handle, Name, name, ref length) == uint.MaxValue) continue;
                var match = Regex.Match(name.ToString(), @"VID[_&](?:[0-9a-f]{2})?([0-9a-f]{4}).*?PID[_&]([0-9a-f]{4})", RegexOptions.IgnoreCase);
                if (match.Success) models.Add((Convert.ToUInt16(match.Groups[1].Value, 16), Convert.ToUInt16(match.Groups[2].Value, 16)));
            }
            else collections.Add(new(d.Handle, (ushort)BitConverter.ToUInt32(info, 8), (ushort)BitConverter.ToUInt32(info, 12),
                BitConverter.ToUInt16(info, 20), BitConverter.ToUInt16(info, 22)));
        }
        foreach (nint gone in mice.Keys.Concat(parsers.Keys).Where(h => !present.Contains(h)).ToArray())
        { state.Remove(gone); mice.Remove(gone); masks.Remove(gone); parsers.Remove(gone); }
        var desired = new HashSet<(ushort Page, ushort Usage)> { (1, 2), (12, 1) };
        foreach (var c in collections)
        {
            if (!models.Contains((c.Vendor, c.Product)) || !(c.Page is 9 or 12 || c.Page >= 0xFF00)) continue;
            if (!parsers.TryGetValue(c.Handle, out var parser))
            {
                uint len = 0;
                GetRawInputDeviceInfo(c.Handle, Preparsed, null, ref len);
                if (len is 0 or > 1048576) continue;
                var data = new byte[len];
                if (GetRawInputDeviceInfo(c.Handle, Preparsed, data, ref len) == uint.MaxValue) continue;
                parser = parsers[c.Handle] = new(data, c.Vendor, c.Product);
            }
            if (parser.HasButtons) desired.Add((c.Page, c.Usage));
        }
        foreach (var key in desired.Except(registered).ToArray())
        {
            uint flags = 0x2100u | (key.Usage == 0 ? 0x20u : 0);
            if (Register(key, flags, sink.Handle)) registered.Add(key);
        }
        foreach (var key in registered.Except(desired).ToArray())
            if (Register(key, 1, 0)) registered.Remove(key);
    }

    private static bool Register((ushort Page, ushort Usage) key, uint flags, nint target) =>
        RegisterRawInputDevices([new() { Page = key.Page, Usage = key.Usage, Flags = flags, Target = target }], 1, (uint)Marshal.SizeOf<Registration>());

    private void Read(nint handle)
    {
        if (buffer == 0) { capacity = 1024; buffer = Marshal.AllocHGlobal((int)capacity); }
        uint size = capacity;
        uint got = GetRawInputData(handle, 0x10000003, buffer, ref size, Header);
        if (got == uint.MaxValue)
        {
            size = 0;
            if (GetRawInputData(handle, 0x10000003, 0, ref size, Header) == uint.MaxValue || size <= capacity || size > 1048576) return;
            buffer = Marshal.ReAllocHGlobal(buffer, (nint)size); capacity = size;
            got = GetRawInputData(handle, 0x10000003, buffer, ref size, Header);
        }
        if (got == uint.MaxValue || got < Header + 8) return;
        nint device = Marshal.ReadIntPtr(buffer, 8);
        nint data = buffer + (int)Header;
        switch ((uint)Marshal.ReadInt32(buffer))
        {
            case Mouse when got >= Header + 24 && mice.TryGetValue(device, out int buttons) && buttons > 5:
                uint mask = (uint)Marshal.ReadInt32(data, 8) & ~31u;
                if (buttons < 32) mask &= (1u << buttons) - 1;
                if (masks.GetValueOrDefault(device) == mask) break;
                masks[device] = mask;
                var current = new HashSet<string>();
                for (int i = 5; i < buttons; i++)
                    if ((mask & (1u << i)) != 0) current.Add(MouseSourceCode.Button(i + 1));
                state.Update(device, 0, current);
                break;
            case Hid when parsers.TryGetValue(device, out var parser) && parser.HasButtons:
                int width = Marshal.ReadInt32(data), reports = Marshal.ReadInt32(data, 4);
                if (width <= 0 || reports <= 0 || (long)width * reports > got - Header - 8) break;
                for (int j = 0; j < reports; j++)
                {
                    nint packet = data + 8 + j * width;
                    var keys = parser.Read(packet, width);
                    if (keys != null) state.Update(device, Marshal.ReadByte(packet), keys);
                }
                break;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true; scan.Stop();
        foreach (var key in registered) Register(key, 1, 0);
        foreach (var device in mice.Keys.Concat(parsers.Keys).Distinct()) state.Remove(device);
        sink.RemoveHook(Message); sink.Dispose();
        if (buffer != 0) Marshal.FreeHGlobal(buffer);
    }

    [DllImport("user32.dll")] private static extern uint GetRawInputDeviceList([Out] Device[]? devices, ref uint count, uint size);
    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW")] private static extern uint GetRawInputDeviceInfo(nint device, uint kind, [In, Out] byte[]? data, ref uint size);
    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", CharSet = CharSet.Unicode)] private static extern uint DeviceName(nint device, uint kind, StringBuilder data, ref uint size);
    [DllImport("user32.dll")] private static extern bool RegisterRawInputDevices(Registration[] devices, uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(nint handle, uint command, nint data, ref uint size, uint headerSize);
}
