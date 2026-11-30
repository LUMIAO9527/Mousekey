using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace Mousekey.Core;

public interface ILoginItem
{
    bool IsEnabled();
    void SetEnabled(bool enabled);
}

public sealed class WindowsLoginItem(string executable, string directory, string? registryPath = null) : ILoginItem
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Mousekey";
    public string[] Arguments { get; } = [Path.GetFullPath(executable), "--autostart", "--config-dir", Path.GetFullPath(directory)];
    public string Command => string.Join(" ", Arguments.Select(Quote));

    [SupportedOSPlatform("windows")]
    public void MigratePreviousName()
    {
        const string oldName="HoldSpeak";
        using var read=Registry.CurrentUser.OpenSubKey(registryPath ?? RunKey);
        if (read?.GetValue(oldName) is not string oldCommand) return;
        var folder=new DirectoryInfo(Path.GetDirectoryName(Arguments[0])!);
        bool Matching(string dir,string config) => string.Equals(oldCommand,
            new WindowsLoginItem(Path.Combine(dir,oldName+".exe"),config).Command,StringComparison.OrdinalIgnoreCase);
        bool matches=Matching(folder.FullName,Arguments[3]);
        if (!matches && folder.Parent!=null && folder.Name.Equals(ValueName,StringComparison.OrdinalIgnoreCase))
        {
            string previous=Path.Combine(folder.Parent.FullName,oldName);
            string relative=Path.GetRelativePath(folder.FullName,Arguments[3]);
            bool inside=!Path.IsPathRooted(relative) && relative!=".." && !relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal);
            matches=Matching(previous,inside ? Path.GetFullPath(Path.Combine(previous,relative)) : Arguments[3]);
        }
        if (!matches) return;
        using var write=Registry.CurrentUser.OpenSubKey(registryPath ?? RunKey,true);
        if (write==null || !Equals(write.GetValue(oldName),oldCommand) ||
            write.GetValue(ValueName) is string existing && !existing.Equals(Command,StringComparison.OrdinalIgnoreCase)) return;
        if (registryPath==null)
        {
            using var approved=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",true);
            if (approved?.GetValue(oldName) is byte[] state && approved.GetValue(ValueName)==null)
                approved.SetValue(ValueName,state,RegistryValueKind.Binary);
        }
        write.SetValue(ValueName,Command,RegistryValueKind.String);
        write.DeleteValue(oldName,false);
    }

    public static string Quote(string value)
    {
        var result = new StringBuilder("\""); int slashes = 0;
        foreach (char c in value)
        {
            if (c == '\\') { slashes++; continue; }
            result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
            result.Append(c); slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    [SupportedOSPlatform("windows")]
    public bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(registryPath ?? RunKey);
        return string.Equals(key?.GetValue(ValueName) as string, Command, StringComparison.Ordinal);
    }

    [SupportedOSPlatform("windows")]
    public void SetEnabled(bool enabled)
    {
        if (enabled && (!File.Exists(Arguments[0]) || Path.GetFileNameWithoutExtension(Arguments[0]).Equals("dotnet", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("请使用发布包中的程序设置开机自启。");
        if (enabled)
        {
            using var key = Registry.CurrentUser.CreateSubKey(registryPath ?? RunKey);
            key.SetValue(ValueName, Command, RegistryValueKind.String);
        }
        else
        {
            using var key = Registry.CurrentUser.OpenSubKey(registryPath ?? RunKey, writable: true);
            key?.DeleteValue(ValueName, false);
        }
    }
}
