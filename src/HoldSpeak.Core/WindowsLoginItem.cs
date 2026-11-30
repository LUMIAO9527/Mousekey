using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace HoldSpeak.Core;

public interface ILoginItem
{
    bool IsEnabled();
    void SetEnabled(bool enabled);
}

public sealed class WindowsLoginItem(string executable, string directory, string? registryPath = null) : ILoginItem
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "HoldSpeak";
    public string[] Arguments { get; } = [Path.GetFullPath(executable), "--autostart", "--config-dir", Path.GetFullPath(directory)];
    public string Command => string.Join(" ", Arguments.Select(Quote));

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
