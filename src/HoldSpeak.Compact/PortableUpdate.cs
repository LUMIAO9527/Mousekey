using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace HoldSpeak.Compact;

internal static class PortableUpdate
{
    private const string Prefix = ".holdspeak-update-";
    private const string Helper = "installer.exe", Payload = "download.exe", Backup = "previous.exe";
    private static string Signal(string phase, string id) => @"Local\HoldSpeak.Update." + phase + "." + id;
    private static bool ValidId(string id) => Guid.TryParseExact(id,"N",out _);
    private static string Stage(string install, string id) => Path.Combine(install,Prefix+id);

    internal static async Task PrepareAsync(GitHubUpdates source, ReleaseAsset asset, string config, IProgress<int> progress, CancellationToken cancel)
    {
        string executable=Environment.ProcessPath!;
        string id=Guid.NewGuid().ToString("N");
        string folder=Stage(Path.GetDirectoryName(executable)!,id);
        Directory.CreateDirectory(folder);
        bool handedOff=false;
        try
        {
            string download=Path.Combine(folder,Payload);
            await source.DownloadAsync(asset,download,progress,cancel).ConfigureAwait(false);
            var info=FileVersionInfo.GetVersionInfo(download);
            if (info.ProductName!="HoldSpeak" || new Version(info.FileMajorPart,info.FileMinorPart,info.FileBuildPart)!=asset.Version)
                throw new InvalidDataException("安装包与发布版本不符");
            cancel.ThrowIfCancellationRequested();
            string installer=Path.Combine(folder,Helper);
            File.Copy(executable,installer);
            using var ready=new EventWaitHandle(false,EventResetMode.AutoReset,Signal("ready",id));
            using var helper=Start(installer,"--apply-update",Environment.ProcessId.ToString(),config,asset.Sha256);
            await Task.Run(()=> {
                var elapsed=Stopwatch.StartNew();
                while (!ready.WaitOne(100))
                {
                    if (helper.HasExited) throw new IOException("未能准备更新");
                    if (elapsed.Elapsed>TimeSpan.FromSeconds(12)) { helper.Kill(); helper.WaitForExit(); throw new IOException("更新准备超时"); }
                }
            }).ConfigureAwait(false);
            handedOff=true;
        }
        finally { if (!handedOff) Clean(folder); }
    }

    private static Process Start(string file, params string[] args)
    {
        var start=new ProcessStartInfo(file) { UseShellExecute=false, WorkingDirectory=Path.GetDirectoryName(file)! };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return Process.Start(start) ?? throw new IOException("未能启动应用");
    }

    internal static int Apply(string parentId,string config,string digest)
    {
        var work=new DirectoryInfo(AppContext.BaseDirectory);
        if (!work.Name.StartsWith(Prefix,StringComparison.Ordinal) || !ValidId(work.Name[Prefix.Length..]) ||
            !int.TryParse(parentId,out int pid) || !Path.IsPathFullyQualified(config) ||
            !string.Equals(Path.GetFileName(Environment.ProcessPath),Helper,StringComparison.OrdinalIgnoreCase)) return 2;
        string id=work.Name[Prefix.Length..];
        string payload=Path.Combine(work.FullName,Payload),backup=Path.Combine(work.FullName,Backup);
        try
        {
            using var parent=Process.GetProcessById(pid);
            string target=parent.MainModule!.FileName;
            if (!string.Equals(Path.GetDirectoryName(target),work.Parent!.FullName,StringComparison.OrdinalIgnoreCase) ||
                FileVersionInfo.GetVersionInfo(target).ProductName!="HoldSpeak" || FileVersionInfo.GetVersionInfo(payload).ProductName!="HoldSpeak")
                return 2;
            var package=FileVersionInfo.GetVersionInfo(payload);
            var installed=FileVersionInfo.GetVersionInfo(target);
            if (!Version.TryParse(package.FileVersion,out var next) || !Version.TryParse(installed.FileVersion,out var current) || next<=current) return 2;
            using (var input=File.OpenRead(payload))
                if (!Convert.ToHexString(SHA256.HashData(input)).Equals(digest,StringComparison.OrdinalIgnoreCase)) return 2;
            string key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.ToUpperInvariant())));
            using var owner=new Mutex(true,@"Local\HoldSpeak.Install."+key,out bool acquired);
            if (!acquired) return 3;
            using var ready=EventWaitHandle.OpenExisting(Signal("ready",id));
            using var started=new EventWaitHandle(false,EventResetMode.AutoReset,Signal("started",id));
            ready.Set();
            if (!parent.WaitForExit(30000)) return 3;
            bool replaced=false;
            try
            {
                Replace(payload,target,backup);
                replaced=true;
                using var app=Start(target,"--config-dir",config,"--updated",id,Environment.ProcessId.ToString());
                var elapsed=Stopwatch.StartNew();
                while (!started.WaitOne(100))
                {
                    if (app.HasExited || elapsed.Elapsed>TimeSpan.FromSeconds(18))
                    {
                        if (!app.HasExited) { app.Kill(true); app.WaitForExit(); }
                        throw new IOException("新版启动未完成");
                    }
                }
                return 0;
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                if (replaced) Replace(backup,target,null);
                using var restored=Start(target,"--config-dir",config,"--update-restored",id,Environment.ProcessId.ToString());
                return 1;
            }
        }
        catch (Exception ex) when (Recoverable(ex)) { return 1; }
    }

    private static bool Recoverable(Exception ex) => ex is IOException or UnauthorizedAccessException or Win32Exception
        or InvalidOperationException or ArgumentException or WaitHandleCannotBeOpenedException;

    private static void Replace(string source,string target,string? backup)
    {
        var elapsed=Stopwatch.StartNew();
        while (true)
        {
            try { File.Replace(source,target,backup,true); return; }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && elapsed.Elapsed<TimeSpan.FromSeconds(5))
            { Thread.Sleep(120); }
        }
    }

    internal static void Complete(string id,string processId,bool updated)
    {
        if (!ValidId(id) || !int.TryParse(processId,out int pid)) return;
        string folder=Stage(AppContext.BaseDirectory,id);
        if (updated && EventWaitHandle.TryOpenExisting(Signal("started",id),out var started))
        { using (started) started.Set(); }
        _=Task.Run(()=> {
            try
            {
                using var helper=Process.GetProcessById(pid);
                if (!string.Equals(helper.MainModule?.FileName,Path.Combine(folder,Helper),StringComparison.OrdinalIgnoreCase) ||
                    !helper.WaitForExit(30000)) return;
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { return; }
            Clean(folder);
        });
    }

    private static void Clean(string folder)
    {
        try
        {
            foreach (var name in new[]{Payload,Helper,Backup}) File.Delete(Path.Combine(folder,name));
            Directory.Delete(folder);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
