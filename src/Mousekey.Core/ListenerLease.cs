namespace Mousekey.Core;

// Independent of the portable configuration folder. The OS releases this handle
// after process termination; the persistent file must never be deleted as cleanup.
public sealed class ListenerLease : IDisposable
{
    private IDisposable? handle;
    private ListenerLease(IDisposable handle) => this.handle = handle;

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mousekey", "runtime");

    public static ListenerLease Acquire(string? directory = null)
    {
        if (directory == null && OperatingSystem.IsWindows())
        {
            var handle = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\HoldSpeak.InputListener", out bool created);
            if (created) return new(handle);
            handle.Dispose();
            throw new IOException("另一个Mousekey实例正在监听鼠标。");
        }
        Directory.CreateDirectory(directory ?? DefaultDirectory);
        try
        {
            return new(new FileStream(Path.Combine(directory ?? DefaultDirectory, "listener.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException ex)
        {
            throw new IOException("另一个 Mousekey 实例正在占用输入监听，或监听锁无法打开。请完全退出旧实例后重试。", ex);
        }
    }

    public void Dispose() => Interlocked.Exchange(ref handle, null)?.Dispose();
}
