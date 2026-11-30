using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using HoldSpeak.Core;
using Microsoft.Win32;

namespace HoldSpeak.Windows;

internal readonly record struct CaptureStream(uint Process, string Instance);

internal sealed class RecordingWatch(HashSet<CaptureStream> baseline, Func<HashSet<CaptureStream>?> sample,
    Func<uint, bool> belongsToInput, long started) : IRecordingWatch
{
    private CaptureStream? tracked;
    private long nextRead;
    private RecordingActivity state = RecordingActivity.Waiting;

    internal static IRecordingWatch? Open()
    {
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out uint editor);
        var before = CaptureSessions.Read();
        return before == null ? null : new RecordingWatch(before, CaptureSessions.Read,
            pid => pid == editor || InputProviders.Owns(pid), Environment.TickCount64);
    }

    public RecordingActivity Check(long now, bool refresh = false)
    {
        if (state == RecordingActivity.Finished || (!refresh && now < nextRead)) return state;
        nextRead = now + (tracked.HasValue ? 400 : 120);
        if (!tracked.HasValue && now - started >= 2800) return state = RecordingActivity.Finished;
        var current = sample();
        if (current == null) return state = RecordingActivity.Finished;
        if (tracked is { } active)
            return state = current.Contains(active) ? RecordingActivity.Active : RecordingActivity.Finished;
        foreach (var stream in current)
        {
            if (!baseline.Contains(stream) && belongsToInput(stream.Process))
            { tracked = stream; return state = RecordingActivity.Active; }
        }
        return state = RecordingActivity.Waiting;
    }

    public void Dispose() => state = RecordingActivity.Finished;
}

internal static class InputProviders
{
    private sealed record Product(string Vendor, string Name);
    private static readonly Lazy<Product[]> products = new(ReadProducts);

    private static Product[] ReadProducts()
    {
        var found = new HashSet<Product>();
        foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            using var tips = root.OpenSubKey(@"SOFTWARE\Microsoft\CTF\TIP");
            foreach (var id in tips?.GetSubKeyNames() ?? [])
            {
                using var server = Registry.ClassesRoot.OpenSubKey($@"CLSID\{id}\InprocServer32");
                if (server?.GetValue("") is not string path) continue;
                path = Environment.ExpandEnvironmentVariables(path.Trim('"'));
                if (!File.Exists(path)) continue;
                var file = FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(file.CompanyName) && !string.IsNullOrWhiteSpace(file.ProductName) &&
                    !file.CompanyName.Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
                    found.Add(new(file.CompanyName.Trim(), file.ProductName.Trim()));
            }
        }
        return found.ToArray();
    }

    internal static bool Owns(uint pid)
    {
        try
        {
            if (Native.ProcessImage(pid) is not string path) return false;
            if (path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase))
                return Path.GetFileNameWithoutExtension(path).ToLowerInvariant() is "textinputhost" or "speechruntime" or "voiceaccess" or "ctfmon" or "sapisvr";
            var file = FileVersionInfo.GetVersionInfo(path);
            return products.Value.Any(p => string.Equals(file.CompanyName?.Trim(), p.Vendor, StringComparison.OrdinalIgnoreCase) &&
                file.ProductName?.Contains(p.Name, StringComparison.OrdinalIgnoreCase) == true);
        }
        catch (Exception ex) when (ex is Win32Exception or ArgumentException or InvalidOperationException or IOException or
            UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }
}

// WASAPI session inventory for capture endpoints. Only active session IDs and process IDs are read.
internal static class CaptureSessions
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class Devices { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevices { void EnumAudioEndpoints(int flow, uint mask, out IEndpoints endpoints); }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpoints { void GetCount(out uint count); void Item(uint index, out IEndpoint endpoint); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpoint { void Activate(in Guid id, uint context, nint parameters, [MarshalAs(UnmanagedType.Interface)] out IManager manager); }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IManager { void GetAudioSessionControl(); void GetSimpleAudioVolume(); void GetSessionEnumerator(out ISessions sessions); }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessions { void GetCount(out int count); void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session); }
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISession
    {
        void GetState(out int state); void GetDisplayName(); void SetDisplayName(); void GetIconPath(); void SetIconPath();
        void GetGroupingParam(); void SetGroupingParam(); void RegisterAudioSessionNotification(); void UnregisterAudioSessionNotification();
        void GetSessionIdentifier(); void GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
    }

    internal static HashSet<CaptureStream>? Read()
    {
        IDevices? devices = null; IEndpoints? endpoints = null;
        try
        {
            var result = new HashSet<CaptureStream>();
            devices = (IDevices)new Devices();
            devices.EnumAudioEndpoints(1, 1, out endpoints);
            endpoints.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                IEndpoint? endpoint = null; IManager? manager = null; ISessions? sessions = null;
                try
                {
                    endpoints.Item(i, out endpoint);
                    endpoint.Activate(typeof(IManager).GUID, 23, 0, out manager);
                    manager.GetSessionEnumerator(out sessions); sessions.GetCount(out int size);
                    for (int index = 0; index < size; index++)
                    {
                        object? item = null;
                        try
                        {
                            sessions.GetSession(index, out item);
                            var session = (ISession)item;
                            session.GetState(out int state);
                            if (state == 1 && session.GetProcessId(out uint pid) >= 0 && pid != 0)
                            {
                                session.GetSessionInstanceIdentifier(out string id);
                                result.Add(new(pid, id));
                            }
                        }
                        finally { Release(item); }
                    }
                }
                finally { Release(sessions); Release(manager); Release(endpoint); }
            }
            return result;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException) { return null; }
        finally { Release(endpoints); Release(devices); }
    }

    private static void Release(object? value) { if (value != null) Marshal.ReleaseComObject(value); }
}
