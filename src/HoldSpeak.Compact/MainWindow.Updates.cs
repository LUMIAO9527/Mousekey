using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace HoldSpeak.Compact;

public partial class MainWindow
{
    private readonly GitHubUpdates updates;
    private ReleaseAsset? available;
    private bool updatePage, updateBusy;

    private async void OpenUpdatesClick(object sender, RoutedEventArgs e)
    {
        ShowUpdatePage(true);
        if (!updateBusy) await RunUpdateAsync(false);
    }

    private void ShowUpdatePage(bool open,bool animate=true)
    {
        updatePage=open;
        CurrentVersion.Text="v"+GitHubUpdates.Current.ToString(3);
        SettingsBody.IsEnabled=SettingsBody.IsHitTestVisible=!open;
        UpdateBody.IsEnabled=UpdateBody.IsHitTestVisible=open;
        int duration=animate ? 150 : 0;
        Motion.FadeTo(SettingsBody,open ? 0 : 1,duration);
        Motion.FadeTo(UpdateBody,open ? 1 : 0,duration);
        UpdateHeader();
        if (IsActive && animate) Keyboard.Focus(open ? UpdateBody : OpenUpdates);
    }

    internal void ShowUpdateResult(bool updated)
    {
        OpenSettings();
        ShowSettingsPage(true,false);
        ShowUpdatePage(true,false);
        SetUpdateText(updated ? "已更新至最新版本" : "更新未完成，已恢复原版本","检查更新");
    }

    private void SetUpdateText(string status,string action)
    {
        UpdateStatus.Text=status;
        UpdateStatus.ToolTip=status;
        UpdateAction.Content=action;
    }

    private async void UpdateActionClick(object sender,RoutedEventArgs e) => await RunUpdateAsync(available!=null);

    private async Task RunUpdateAsync(bool install)
    {
        if (updateBusy) return;
        updateBusy=true;
        UpdateAction.IsEnabled=false;
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try
        {
            if (install && available is { } package)
            {
                SetUpdateText("正在下载 v"+package.Version,"0%");
                var progress=new Progress<int>(percent => { if (updateBusy) UpdateAction.Content=percent+"%"; });
                await PortableUpdate.PrepareAsync(updates,package,runtime.ConfigDirectory,progress,timeout.Token);
                runtime.Quit?.Invoke();
                return;
            }
            available=null;
            SetUpdateText("正在检查 GitHub","检查中…");
            var latest=await updates.CheckAsync(timeout.Token);
            if (latest is null) SetUpdateText("暂无正式版本","重新检查");
            else if (latest.Version>GitHubUpdates.Current)
            { available=latest; SetUpdateText("发现新版本 v"+latest.Version,"更新并重启"); }
            else SetUpdateText("已是最新版","重新检查");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidDataException
            or UnauthorizedAccessException or Win32Exception or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            string status=ex switch {
                UnauthorizedAccessException => "应用目录不可写",
                HttpRequestException { StatusCode:HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests } => "GitHub 暂时限流",
                HttpRequestException => "未能连接 GitHub",
                OperationCanceledException => "连接超时",
                InvalidDataException e => e.Message,
                _ => install ? "未能安装更新" : "未能读取版本信息"
            };
            SetUpdateText(status,install ? "重试更新" : "重新检查");
        }
        finally { updateBusy=false; UpdateAction.IsEnabled=true; }
    }
}
