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
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Mousekey.Compact;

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
        KeyboardNavigation.SetTabNavigation(SettingsBody,open ? KeyboardNavigationMode.None : KeyboardNavigationMode.Continue);
        KeyboardNavigation.SetTabNavigation(UpdateBody,open ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
        if (!open) UpdateFeedback.BeginAnimation(OpacityProperty,null);
        updatesReveal.Show(PageHost,SettingsBody,UpdateBody,open,animate,open ? ActivationPoint(OpenUpdates) : null);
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

    private async void UpdateActionClick(object sender,RoutedEventArgs e)
    {
        if (updateBusy) return;
        await RunUpdateAsync(available!=null,ShowUpdateFeedback());
    }

    private Task ShowUpdateFeedback()
    {
        if (!IsVisible || !SystemParameters.ClientAreaAnimation) return Task.CompletedTask;
        var origin=ActivationPoint(UpdateAction);
        var mask=Motion.RevealMask(true);
        mask.Center=mask.GradientOrigin=origin;
        UpdateFeedback.OpacityMask=mask;
        var travel=TimeSpan.FromMilliseconds(450);
        var radius=new DoubleAnimation(.01,Motion.RevealExtent(origin,PageHost.RenderSize),travel) {
            EasingFunction=new SineEase { EasingMode=EasingMode.EaseInOut }
        };
        mask.BeginAnimation(RadialGradientBrush.RadiusXProperty,radius);
        mask.BeginAnimation(RadialGradientBrush.RadiusYProperty,radius);
        var fade=new DoubleAnimationUsingKeyFrames { FillBehavior=FillBehavior.Stop };
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(.8,TimeSpan.Zero));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(.65,TimeSpan.FromMilliseconds(280)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0,TimeSpan.FromMilliseconds(620)));
        UpdateFeedback.BeginAnimation(OpacityProperty,fade);
        return Task.Delay(travel);
    }

    private async Task RunUpdateAsync(bool install,Task? feedback=null)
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
                if (feedback!=null) await feedback;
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
