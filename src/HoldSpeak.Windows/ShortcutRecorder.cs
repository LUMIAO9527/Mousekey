using System.Runtime.InteropServices;

namespace HoldSpeak.Windows;

// Only the explicit recording session of the foreground settings window consumes keys.
public sealed class ShortcutRecorder : IDisposable
{
    private readonly nint owner;
    private readonly Action<int,bool> dispatch;
    private readonly Func<int,bool,bool>? accepts;
    private readonly Native.HookProc callback;
    private nint hook;

    public ShortcutRecorder(nint window, Action<int,bool> dispatch, Func<int,bool,bool>? accepts = null)
    {
        owner=window; this.dispatch=dispatch; this.accepts=accepts; callback=OnKey;
        hook=Native.SetWindowsHookEx(13,callback,Native.GetModuleHandle(null),0);
    }
    private nint OnKey(int code,nuint message,nint data)
    {
        if (code>=0 && Native.GetForegroundWindow()==owner && message is 0x100 or 0x101 or 0x104 or 0x105)
        {
            var key=Marshal.PtrToStructure<Native.Keyboard>(data);
            if (key.Extra!=Native.Marker && accepts?.Invoke((int)key.Key,(key.Flags & 0x10) != 0) != false)
            {
                dispatch((int)key.Key,message is 0x100 or 0x104);
                return 1;
            }
        }
        return Native.CallNextHookEx(hook,code,message,data);
    }
    public void Dispose()
    {
        var handle=Interlocked.Exchange(ref hook,0);
        if(handle!=0) Native.UnhookWindowsHookEx(handle);
    }
}
