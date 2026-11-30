using System.Text;
using System.Text.Json;

namespace HoldSpeak.Core;

public static class InputWorkers
{
    public static int Recover(Action<Key[]> release)
    {
        Console.InputEncoding = new UTF8Encoding(false); Console.OutputEncoding = new UTF8Encoding(false);
        Key[] keys = [];
        try
        {
            while (true)
            {
                // Console.In is a synchronized reader; ReadLineAsync can block synchronously.
                // Keep its one outstanding read on a background worker so the watchdog deadline runs.
                var pending = Task.Run(Console.ReadLine);
                if (!pending.Wait(2000)) break;
                var line = pending.Result; if (line == null) break;
                var message = JsonSerializer.Deserialize<RecoveryMessage>(line) ?? throw new InvalidDataException();
                if (message.Keys.Length > 5 || message.Keys.Any(k => !Enum.IsDefined(k))) throw new InvalidDataException();
                keys = message.Keys; Console.WriteLine("ok");
            }
        }
        catch (IOException) { }
        catch (Exception ex) when (ex is JsonException or InvalidDataException) { }
        finally
        {
            if (keys.Length > 0)
            {
                try
                {
                    release(keys);
                }
                catch { /* Best effort: protected desktops and revoked permissions can reject release. */ }
            }
        }
        return 0;
    }
    public static void Probe(Action warmup, Func<double,double,bool,bool,TargetSnapshot> inspect,
        Func<TargetSnapshot,long,long,TargetSnapshot>? focusForCommit = null)
    {
        Console.InputEncoding = new UTF8Encoding(false); Console.OutputEncoding = new UTF8Encoding(false);
        string? line;
        while ((line = Console.ReadLine()) != null)
        {
            TargetSnapshot result;
            try
            {
                var point = JsonSerializer.Deserialize<ProbePoint>(line);
                if (point.Warmup) { warmup(); result = new(Editability.Unknown, "", 0, "", "ready"); }
                else if (point.CommitTarget != null && focusForCommit != null)
                    result = focusForCommit(point.CommitTarget,point.FromWindow,point.Deadline);
                else result = inspect(point.X, point.Y, point.RequireFocus, point.FocusOnly);
            }
            catch { result = new(Editability.Unknown, "", 0, "", "probe_failed"); }
            Console.WriteLine(JsonSerializer.Serialize(result));
        }
    }
}
