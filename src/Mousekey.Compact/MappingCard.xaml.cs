using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Mousekey.Core;
using K = Mousekey.Core.Key;

namespace Mousekey.Compact;

public partial class MappingCard : UserControl
{
    internal static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(121,128,190));
    private static readonly Brush Listening = new SolidColorBrush(Color.FromArgb(42,155,160,225));
    private static readonly Dictionary<int,K> WindowsKeys = KeyCatalog.ForPlatform(false).ToDictionary(
        key => { KeyCatalog.TryWindows(key,out var vk,out _); return (int)vk; });

    private static readonly Brush MousePanel = new SolidColorBrush(Color.FromRgb(203,210,229));
    private static readonly Brush WheelInk = new SolidColorBrush(Color.FromRgb(117,128,156));
    private readonly RadialGradientBrush confirmMask = Motion.RevealMask(true);
    private int confirmTurn;
    private bool confirming;
    private string? drawnKeys;
    private readonly PageReveal draftReveal = new();
    private bool? showingAdd;
    internal Point? DraftOrigin { get; set; }

    public MappingCard()
    {
        InitializeComponent();
        ConfirmShade.OpacityMask = confirmMask;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        double radius = Surface.CornerRadius.TopLeft;
        Clip = new RectangleGeometry(new Rect(sizeInfo.NewSize),radius,radius);
    }

    internal void SetEditing(bool edit, bool selected, bool confirm = false, Point? origin = null)
    {
        Diagram.IsHitTestVisible = !edit;
        Source.IsTabStop = Shortcut.IsTabStop = !edit && selected;
        EditLayer.IsHitTestVisible = edit && selected;
        Remove.IsHitTestVisible = Remove.IsTabStop = edit && selected;
        SetConfirmation(confirm,edit && selected,origin);
        AutomationProperties.SetName(Remove, (confirm ? ConfirmLabel.Text : DeleteLabel.Text) + " " + AutomationProperties.GetHelpText(Remove));
        AutomationProperties.SetAutomationId(Remove,edit && selected ? "RemoveMapping" : "");
        Motion.FadeTo(EditLayer, edit ? 1 : 0, 155);
        Motion.FadeTo(Direction, edit ? .09 : 1, 145);
        if (showingAdd==false) Motion.FadeTo(Diagram, edit ? .28 : 1, 145);
    }

    internal void FinishEditFeedback()
    {
        Motion.FadeTo(EditLayer,0,0);
        Motion.FadeTo(Diagram,1,0);
        Motion.FadeTo(Direction,1,0);
    }

    internal void SetConfirmation(bool active, bool animate, Point? origin = null)
    {
        if (confirming == active && (animate || active || ConfirmShade.Visibility == Visibility.Collapsed)) return;
        confirming = active;
        int turn = ++confirmTurn;
        bool motion = animate && IsVisible && SystemParameters.ClientAreaAnimation;
        Motion.FadeTo(DeleteLabel,active ? 0 : 1,motion ? 135 : 0);
        Motion.FadeTo(ConfirmLabel,active ? 1 : 0,motion ? 175 : 0);
        double from = ConfirmShade.Visibility == Visibility.Visible ? confirmMask.RadiusX : .01;
        if (active)
        {
            var centre = origin ?? Remove.TranslatePoint(new Point(Remove.ActualWidth/2,Remove.ActualHeight/2),this);
            confirmMask.Center = confirmMask.GradientOrigin = centre;
            ConfirmShade.Visibility = Visibility.Visible;
        }
        double to = active ? Motion.RevealExtent(confirmMask.Center,RenderSize) : .01;
        confirmMask.BeginAnimation(RadialGradientBrush.RadiusXProperty,null);
        confirmMask.BeginAnimation(RadialGradientBrush.RadiusYProperty,null);
        confirmMask.RadiusX = confirmMask.RadiusY = to;
        if (!motion || Math.Abs(to-from) < .5)
        {
            ConfirmShade.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        var wave = new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(active ? 440 : 215)) {
            EasingFunction=new SineEase { EasingMode=EasingMode.EaseInOut }, FillBehavior=FillBehavior.Stop
        };
        var vertical = wave.Clone();
        if (!active) wave.Completed += (_,_) => {
            if (turn==confirmTurn) ConfirmShade.Visibility=Visibility.Collapsed;
        };
        confirmMask.BeginAnimation(RadialGradientBrush.RadiusXProperty,wave);
        confirmMask.BeginAnimation(RadialGradientBrush.RadiusYProperty,vertical);
    }

    internal void ShowAdd(bool active)
    {
        ShowFace(true);
        NewMapping.IsTabStop = active;
    }

    private void ShowFace(bool add)
    {
        if (showingAdd==add) return;
        bool animate = showingAdd.HasValue && DraftOrigin.HasValue;
        showingAdd=add;
        draftReveal.Show(this,DiagramPage,NewMapping,add,animate,add ? null : DraftOrigin,
            () => { if (add) DraftOrigin=null; });
    }

    internal void ShowMapping(MouseSource? source, K[] keys, bool listenMouse, bool listenKeys, bool active)
    {
        ShowFace(false);
        if (!listenMouse && !listenKeys) DraftOrigin=null;
        Source.IsTabStop = Shortcut.IsTabStop = active;

        string name = listenMouse ? "按鼠标键" : source.HasValue ? SourceName(source.Value) : "鼠标";
        SourceText.Text = name;
        Source.ToolTip = source is { Button: MouseKey.Extra } extra && !listenMouse
            ? name + Environment.NewLine + extra.Code : name;
        AutomationProperties.SetName(Source, listenMouse ? "按鼠标键" : "录制鼠标键 " + name);
        var button = listenMouse ? null : source?.Button;
        bool side = button is MouseKey.Back or MouseKey.Forward;
        bool caption = button is not (MouseKey.Left or MouseKey.Right or MouseKey.Middle or MouseKey.Back or MouseKey.Forward);
        SourceCaption.Visibility = caption ? Visibility.Visible : Visibility.Collapsed;
        TopView.Visibility = side ? Visibility.Collapsed : Visibility.Visible;
        SideView.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
        LeftFace.Fill = button == MouseKey.Left ? Accent : MousePanel;
        RightFace.Fill = button == MouseKey.Right ? Accent : MousePanel;
        WheelFace.Fill = button == MouseKey.Middle ? Accent : WheelInk;
        bool wheel = button == MouseKey.Middle;
        WheelFace.Width = wheel ? 6.4 : 3.5;
        WheelFace.Height = wheel ? 10.4 : 7.25;
        WheelFace.RadiusX = WheelFace.RadiusY = WheelFace.Width / 2;
        Canvas.SetLeft(WheelFace,14 - WheelFace.Width / 2);
        SideBack.Fill = button == MouseKey.Back ? Accent : MousePanel;
        SideForward.Fill = button == MouseKey.Forward ? Accent : MousePanel;

        var labels = keys.Select(KeyLabel).ToArray();
        string full = string.Join(" + ", labels.Select(label => label.Name));
        AutomationProperties.SetHelpText(Remove,full + " 绑定到 " + name);
        Shortcut.ToolTip = full.Length == 0 ? "录制快捷键" : full;
        AutomationProperties.SetName(Shortcut, listenKeys ? "按快捷键" : ("录制快捷键 " + full).TrimEnd());
        DrawKeys(listenKeys ? [] : keys, listenKeys);
        bool dense = !listenKeys && keys.Length > 2;
        MouseIcon.Width = dense ? (side ? 27 : 19) : (side ? 38 : 31);
        MouseIcon.Height = dense ? 18 : caption ? 25 : 33;
        Source.Background = listenMouse ? Listening : Brushes.Transparent;
        Shortcut.Background = listenKeys ? Listening : Brushes.Transparent;
    }

    private void DrawKeys(K[] keys, bool listening)
    {
        string signature = listening ? "record" : string.Join(",",keys);
        if (drawnKeys == signature) return;
        drawnKeys = signature;
        bool dense = keys.Length > 2;
        SetDiagramLayout(dense);
        string[] faces = keys.Select(k => KeyLabel(k).Face).ToArray();
        bool sided(K k) => k is K.LAlt or K.RAlt or K.LCtrl or K.RCtrl or K.LShift or K.RShift or K.LWin or K.RWin;
        if (keys.Length == 1 && sided(keys[0])) faces[0] = KeyLabel(keys[0]).Name;
        string legend = faces.Length == 0 ? (listening ? "按快捷键" : "···") : string.Join("+",faces);
        KeyLegend.Text = legend;
        KeyLegend.FontSize = dense ? 10.5 : 11;
        KeyLegend.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        bool wrap = dense && KeyLegend.DesiredSize.Width > 113;
        if (wrap)
        {
            int split = (faces.Length+1)/2;
            KeyLegend.Text = string.Join("+",faces.Take(split));
            KeyContinuation.Text = "+" + string.Join("+",faces.Skip(split));
        }
        else KeyContinuation.Text = "";
        KeyContinuation.Visibility = wrap ? Visibility.Visible : Visibility.Collapsed;
        KeyGraphic.Width = dense ? 126 : Math.Clamp(KeyLegend.DesiredSize.Width + 10, 39, 53);
        KeyGraphic.Height = wrap ? 32 : dense ? 25 : 29;
    }

    private void SetDiagramLayout(bool dense)
    {
        double inset = dense ? 7 : 4;
        Diagram.Margin = dense ? new Thickness(inset,1,inset,1) : new Thickness(inset);
        Diagram.VerticalAlignment = dense ? VerticalAlignment.Center : VerticalAlignment.Stretch;
        Diagram.RowDefinitions[0].Height = dense ? GridLength.Auto : new GridLength(1,GridUnitType.Star);
        var radius = new CornerRadius(Surface.CornerRadius.TopLeft - inset);
        Motion.SetRadius(Shortcut,radius);
        Motion.SetRadius(Source,radius);
        Source.Padding = Shortcut.Padding = dense ? new Thickness(4,0,4,0) : new Thickness(5,0,5,0);
        Grid.SetRow(Source, dense ? 2 : 0);
        Grid.SetColumn(Source, dense ? 0 : 2);
        Grid.SetColumnSpan(Source, dense ? 3 : 1);
        SourceGroup.Orientation = dense ? Orientation.Horizontal : Orientation.Vertical;
        SourceCaption.Margin = dense ? new Thickness(4,0,0,0) : new Thickness(0,2,0,0);
        Grid.SetRow(Direction, dense ? 1 : 0);
        Direction.Margin = dense ? new Thickness(0,3,0,3) : new Thickness(4,0,4,0);
        Direction.Width = dense ? double.NaN : 19;
        Direction.Height = dense ? 12 : double.NaN;
        LinkRotation.Angle = dense ? 90 : 0;
        Grid.SetColumnSpan(Shortcut, dense ? 3 : 1);
    }

    internal static string SourceName(MouseSource source)
    {
        if (source.Button != MouseKey.Extra) return source.Button switch {
            MouseKey.Left => "左键", MouseKey.Right => "右键", MouseKey.Middle => "中键",
            MouseKey.Back => "后退侧键", MouseKey.Forward => "前进侧键", _ => source.Button.ToString()
        };
        if (MouseSourceCode.TryVirtualKey(source.Code, out int vk)) return VirtualName(vk);
        var fields = source.Code.Split(':');
        if (fields[0] == "btn") return "扩展键 " + fields[1];
        if (fields[1] == "000C")
        {
            int key = fields[2] switch {
                "00B5" => 0xB0, "00B6" => 0xB1, "00B7" => 0xB2, "00CD" => 0xB3,
                "00E2" => 0xAD, "00E9" => 0xAF, "00EA" => 0xAE, "0223" => 0xAC,
                "0224" => 0xA6, "0225" => 0xA7, "0226" => 0xA9, "0227" => 0xA8, _ => 0
            };
            if (key != 0) return VirtualName(key);
        }
        return fields[1] + "·" + fields[2];
    }

    private static string VirtualName(int vk) => vk switch {
        0xA6 => "浏览后退", 0xA7 => "浏览前进", 0xA8 => "刷新", 0xA9 => "停止加载",
        0xAA => "搜索", 0xAB => "收藏", 0xAC => "首页",
        0xB4 => "邮件", 0xB5 => "媒体选择", 0xB6 => "应用 1", 0xB7 => "应用 2",
        _ => WindowsKeys.TryGetValue(vk, out var key) ? KeyLabel(key).Name : $"键码 0x{vk:X2}"
    };

    internal static (string Face, string Name) KeyLabel(K key)
    {
        if (key is >= K.D0 and <= K.D9) { string digit = (key - K.D0).ToString(); return (digit,digit); }
        if (key is >= K.NumPad0 and <= K.NumPad9) return ("N" + (key - K.NumPad0), "小键盘 " + (key - K.NumPad0));
        return key switch {
            K.LAlt => ("左Alt","左 Alt"), K.RAlt => ("右Alt","右 Alt"), K.LCtrl => ("左Ctrl","左 Ctrl"), K.RCtrl => ("右Ctrl","右 Ctrl"),
            K.LShift => ("左Shift","左 Shift"), K.RShift => ("右Shift","右 Shift"), K.LWin => ("左Win","左 Win"), K.RWin => ("右Win","右 Win"),
            K.Space => ("␣","空格"), K.Enter => ("↵","回车"), K.Escape => ("Esc","Esc"), K.Backspace => ("⌫","退格"),
            K.Delete => ("Del","Delete"), K.Insert => ("Ins","Insert"), K.PageUp => ("PgUp","Page Up"), K.PageDown => ("PgDn","Page Down"),
            K.Left => ("←","左方向"), K.Right => ("→","右方向"), K.Up => ("↑","上方向"), K.Down => ("↓","下方向"),
            K.Minus => ("−","−"), K.Equal => ("=","="), K.BracketLeft => ("[","["), K.BracketRight => ("]","]"), K.Backslash => ("\\","\\"),
            K.Semicolon => (";",";"), K.Quote => ("'","'"), K.Backquote => ("\u0060","\u0060"),
            K.Comma => (",",","), K.Period => (".","."), K.Slash => ("/","/"),
            K.Multiply => ("N×","小键盘 ×"), K.Add => ("N+","小键盘 +"), K.Subtract => ("N−","小键盘 −"),
            K.Decimal => ("N.","小键盘 ."), K.Divide => ("N/","小键盘 /"),
            K.NumLock => ("Num","Num Lock"), K.ScrollLock => ("ScrLk","Scroll Lock"), K.CapsLock => ("Caps","Caps Lock"),
            K.PrintScreen => ("PrtSc","截屏"), K.Menu => ("菜单","菜单"), K.VolumeMute => ("静音","静音"),
            K.VolumeUp => ("音量+","音量加"), K.VolumeDown => ("音量−","音量减"), K.MediaNext => ("下曲","下一曲"),
            K.MediaPrevious => ("上曲","上一曲"), K.MediaStop => ("停止","停止播放"), K.MediaPlayPause => ("播/暂","播放/暂停"),
            _ => (key.ToString(), key.ToString())
        };
    }
}
