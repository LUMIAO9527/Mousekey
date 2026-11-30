using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using HoldSpeak.Core;
using HoldSpeak.Windows;
using MouseBinding = HoldSpeak.Core.MouseBinding;
using K = HoldSpeak.Core.Key;
using InputKey = System.Windows.Input.Key;

namespace HoldSpeak.Compact;

public partial class MainWindow : Window
{
    private enum Recording { None, Mouse, Keyboard }
    private readonly Runtime runtime;
    private readonly Glass glass;
    private bool positioned;
    private int index, epoch;
    private readonly DispatcherTimer wheelSnap = new() {Interval = TimeSpan.FromMilliseconds(115)};
    private readonly List<MappingCard> pages = [];
    private const double PageGap = 8;
    private const double EdgeFadeWidth = 6;
    private const double DotStep = 8;
    private int firstDot;
    private readonly GradientStop edgeLeft = new(Colors.White,0), edgeRight = new(Colors.White,1);
    private readonly GradientStop shoulderLeft = new(Colors.White,0), shoulderRight = new(Colors.White,1);
    private readonly LinearGradientBrush edgeMask = new() { MappingMode=BrushMappingMode.Absolute, StartPoint=new(0,0) };
    private static readonly DependencyProperty DeckPositionProperty = DependencyProperty.Register(
        "DeckPosition",typeof(double),typeof(MainWindow),new PropertyMetadata(0d,
            (owner,change) => ((MainWindow)owner).DrawDeck((double)change.NewValue)));
    private static readonly Brush InactiveDot = new SolidColorBrush(Color.FromArgb(112,149,158,182));
    private double wheelPage, dragOrigin;
    private bool wheelActive;
    private long dragTime;
    internal MappingCard CurrentCard => pages[index];
    internal int PageIndex => index;
    internal double PageOffset => TrackShift.X;
    private Button Source => CurrentCard.Source;
    private Button Shortcut => CurrentCard.Shortcut;
    private double PageWidth => Math.Max(1,Deck.ActualWidth);
    private double PageStride => PageWidth + PageGap;
    private Recording recording;
    private bool adding, didRelease, swiping;
    private MouseSource? draftSource, pressedMouse;
    private MouseTrigger draftTrigger;
    private long sourceDownAt;
    private Point? swipeStart;
    private TouchDevice? touch;
    private readonly List<K> chord = [];
    private readonly HashSet<K> pressed = [];
    private ShortcutRecorder? recorder;
    private readonly RadialGradientBrush incoming = Motion.RevealMask(true);
    private readonly RadialGradientBrush outgoing = Motion.RevealMask(false);
    private readonly EllipseGeometry settingsEdge = new();
    private readonly EllipseGeometry mappingCutout = new();
    private static readonly DependencyProperty RevealRadiusProperty = DependencyProperty.Register(
        "RevealRadius", typeof(double), typeof(MainWindow), new PropertyMetadata(.01d,
            (owner,change) => ((MainWindow)owner).SetMaskRadius((double)change.NewValue)));
    private MouseBinding? pendingRemoval;
    private bool settingsOpen, editing;
    private int LastPage => editing ? Math.Max(0, Rules.Length - 1) : Rules.Length;
    internal bool Editing => editing;
    internal bool Confirming => pendingRemoval != null;
    private int transition;
    internal bool SettingsOpen => settingsOpen;
    private ToolTip? feedback;
    internal bool AllowClose;
    private MouseBinding[] Rules => runtime.Prefs.MouseBindings!;

    internal MainWindow(Runtime runtime, GitHubUpdates? updates = null)
    {
        this.runtime = runtime;
        this.updates = updates ?? GitHubUpdates.Public;
        runtime.SourceRecorded += (source, edge, time) =>
        {
            int session = epoch;
            Dispatcher.BeginInvoke(() => { if (session == epoch && IsActive) SourceEvent(source, edge, time); }, DispatcherPriority.Input);
        };
        InitializeComponent();
        glass = new(this);
        glass.Clear();
        SourceInitialized += (_,_) => {
            glass.Attach();
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WindowMessage);
        };
        Deactivated += (_,_) => Dispatcher.BeginInvoke(DismissIfOutside, DispatcherPriority.ApplicationIdle);
        wheelSnap.Tick += (_,_) => SettleWheel();
        Deck.SizeChanged += (_,_) => {
            double band = Math.Min(.5, EdgeFadeWidth / PageWidth);
            shoulderLeft.Offset = .4 * band;
            shoulderRight.Offset = 1 - shoulderLeft.Offset;
            edgeMask.GradientStops = [edgeLeft, shoulderLeft, new(Colors.White,band),
                new(Colors.White,1-band), shoulderRight, edgeRight];
            edgeMask.EndPoint = new Point(PageWidth,0);
            foreach (var page in pages) page.Width = PageWidth;
            PositionPage(index, 0);
        };
        PreviewMouseDown += CaptureMouseDown;
        PreviewMouseUp += CaptureMouseUp;
        PreviewKeyDown += CaptureKeyDown;
        PreviewKeyUp += CaptureKeyUp;
        PreviewMouseWheel += (_,e) => { e.Handled = true; PageWheel(-e.Delta); };
        Deck.PreviewMouseLeftButtonDown += (_,e) => {
            if (!settingsOpen && recording == Recording.None && touch == null) StartDrag(e.GetPosition(Deck));
        };
        Deck.PreviewTouchDown += TouchDownOnCard;
        Deck.PreviewMouseMove += (_,e) => {
            if (touch != null || e.LeftButton != MouseButtonState.Pressed) return;
            if (DragCard(e.GetPosition(Deck))) { Mouse.Capture(Deck); e.Handled = true; }
        };
        Deck.PreviewMouseLeftButtonUp += (_,e) => {
            if (touch == null && FinishDrag(e.GetPosition(Deck))) e.Handled = true;
        };
        Deck.PreviewTouchMove += (_,e) => { if (e.TouchDevice == touch) { DragCard(e.GetTouchPoint(Deck).Position); e.Handled = true; } };
        Deck.PreviewTouchUp += TouchUpOnCard;
        Paint();
    }

    internal void OpenFromTray(System.Drawing.Rectangle anchor)
    {
        positioned = true;
        var handle = new WindowInteropHelper(this).EnsureHandle();
        TrayPlacement.Position(handle, anchor, Width, Height);
        OpenSettings();
        TrayPlacement.Position(handle, anchor, Width, Height);
    }

    internal void OpenSettings()
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        if (!positioned) { TrayPlacement.Center(handle, System.Windows.Forms.Cursor.Position, Width, Height); positioned = true; }
        if (!IsVisible) { runtime.SetPopupVisible(true); glass.CaptureBackdrop(); }
        Show(); Activate(); Focus();
    }
    private void DismissIfOutside()
    { if (IsVisible && !IsActive) CloseToBackground(); }
    private void CloseToBackground() { if (editing) SetEditing(false); ShowSettingsPage(false,false); EndRecording(); ResetDrag(); StopWheel(); PositionPage(index,0); Hide(); runtime.SetPopupVisible(false); glass.Clear(); }
    protected override void OnClosing(CancelEventArgs e)
    {
        EndRecording();
        if (!AllowClose && !Dispatcher.HasShutdownStarted) { e.Cancel = true; CloseToBackground(); }
        base.OnClosing(e);
    }
    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (recording != Recording.None || e.LeftButton != MouseButtonState.Pressed) return;
        double x = Left, y = Top;
        DragMove();
        if (IsVisible && (Math.Abs(Left-x) > .5 || Math.Abs(Top-y) > .5)) glass.RefreshAfterDrag();
    }
    private void Paint(Point? removalOrigin = null)
    {
        var rules = Rules;
        index = Math.Clamp(index, 0, LastPage);
        while (pages.Count > rules.Length + 1)
        {
            int last = pages.Count - 1;
            Track.Children.RemoveAt(last);
            pages.RemoveAt(last);
        }
        while (pages.Count <= rules.Length)
        {
            int slot = pages.Count;
            var page = new MappingCard { Width = PageWidth, Margin = new Thickness(0,0,PageGap,0) };
            page.Remove.Click += (_,_) => {
                Point? origin = page.Remove.IsMouseOver && InputManager.Current.MostRecentInputDevice is MouseDevice
                    ? Mouse.GetPosition(page) : null;
                ActivateRemoval(slot,origin);
            };
            page.Source.Click += (_,_) => OpenEndpoint(slot, Recording.Mouse);
            page.Shortcut.Click += (_,_) => OpenEndpoint(slot, Recording.Keyboard);
            page.NewMapping.Click += (_,_) => OpenEndpoint(slot, Recording.Mouse);
            pages.Add(page);
            Track.Children.Add(page);
        }
        for (int i=0; i<pages.Count; i++)
        {
            bool selected = i == index;
            if (i == rules.Length && !adding) { pages[i].ShowAdd(selected); pages[i].SetEditing(false, false); continue; }
            bool draft = i == rules.Length;
            var mouse = draft ? draftSource : rules[i].Source;
            var trigger = draft ? draftTrigger : rules[i].Trigger;
            var keys = draft ? Array.Empty<K>() : runtime.Prefs.KeysFor(rules[i]);
            pages[i].ShowMapping(mouse, trigger, keys, selected && recording == Recording.Mouse,
                selected && recording == Recording.Keyboard, selected);
            pages[i].SetEditing(editing, selected, selected && pendingRemoval != null && ReferenceEquals(rules[i], pendingRemoval),removalOrigin);
        }
        UpdateIndicators();
        UpdateHeader();
    }

    private void UpdateIndicators()
    {
        int count = Math.Min(7,LastPage + 1);
        firstDot = Math.Clamp(index - count / 2,0,LastPage + 1 - count);
        Pagination.Visibility = count > 1 ? Visibility.Visible : Visibility.Hidden;
        if (Indicators.Children.Count == count) return;
        Indicators.Children.Clear();
        Pagination.Width = count * DotStep;
        for (int i = 0; i < count; i++)
        {
            var dot = new Border { Width=3.5, Height=3.5, CornerRadius=new CornerRadius(2), Background=InactiveDot };
            Canvas.SetLeft(dot,i * DotStep + (DotStep - dot.Width) / 2);
            Canvas.SetTop(dot,(Pagination.Height - dot.Height) / 2);
            Indicators.Children.Add(dot);
        }
    }

    private double ScrollPosition => Math.Clamp((double)GetValue(DeckPositionProperty),0,LastPage);

    private void DrawDeck(double page)
    {
        TrackShift.X = -page * PageStride;
        MarkShift.X = Math.Clamp(page - firstDot,0,Math.Max(0,Indicators.Children.Count - 1)) * DotStep;
        double distance = Math.Abs(page - Math.Round(page));
        if (distance < .001)
        {
            Deck.OpacityMask = null;
            return;
        }
        double t = Math.Min(1, distance * PageStride / EdgeFadeWidth);
        double strength = t*t*(3 - 2*t);
        edgeLeft.Color = edgeRight.Color = Color.FromArgb((byte)Math.Round(255 * (1-strength)),255,255,255);
        shoulderLeft.Color = shoulderRight.Color = Color.FromArgb((byte)Math.Round(255 - 153*strength),255,255,255);
        if (Deck.OpacityMask == null) Deck.OpacityMask = edgeMask;
    }

    private void PositionPage(double page, int milliseconds)
    {
        double from = (double)GetValue(DeckPositionProperty);
        double to = Math.Clamp(page,0,LastPage);
        BeginAnimation(DeckPositionProperty,null);
        SetValue(DeckPositionProperty,to);
        if (milliseconds == 0 || !SystemParameters.ClientAreaAnimation || Math.Abs(from-to) * PageStride < .25)
        {
            DrawDeck(to);
            return;
        }
        IEasingFunction easing = milliseconds >= 200 ? new SineEase { EasingMode=EasingMode.EaseInOut }
            : new CubicEase { EasingMode=EasingMode.EaseOut };
        BeginAnimation(DeckPositionProperty,new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(milliseconds)) {
            EasingFunction=easing, FillBehavior=FillBehavior.Stop
        });
    }

    private void GoTo(int target, bool animate)
    {
        int next = Math.Clamp(target,0,LastPage);
        bool moveFocus = next != index && CurrentCard.IsKeyboardFocusWithin;
        if (next != index)
        {
            FinishReturningPage();
            pendingRemoval = null;
        }
        index = next;
        Paint(); PositionPage(index, animate ? 300 : 0);
        if (moveFocus && IsActive) Keyboard.Focus(Deck);
    }
    private void Navigate(int delta)
    {
        if (recording != Recording.None) return;
        CancelRemoval();
        StopWheel(); GoTo(index + delta,true);
    }
    private void StopWheel() { wheelSnap.Stop(); wheelActive=false; }
    private void SettleWheel()
    {
        int target = (int)Math.Round(wheelPage,MidpointRounding.AwayFromZero);
        StopWheel(); GoTo(target,true);
    }
    private void PageWheel(int delta)
    {
        if (settingsOpen || recording != Recording.None || swiping || delta == 0 || Rules.Length == 0) return;
        FinishReturningPage();
        CancelRemoval();
        if (Math.Abs(delta) >= 120 && !wheelActive) { Navigate(delta/120); return; }
        if (!wheelActive) { wheelActive=true; wheelPage=ScrollPosition; }
        wheelPage=Math.Clamp(wheelPage+delta/120.0,0,LastPage);
        PositionPage(wheelPage,75);
        wheelSnap.Stop(); wheelSnap.Start();
    }
    private nint WindowMessage(nint hwnd, int msg, nint w, nint l, ref bool handled)
    {
        if (msg == 0x020E) { PageWheel(unchecked((short)((long)w >> 16))); handled = true; }
        return 0;
    }
    private void StartDrag(Point point)
    {
        StopWheel(); swipeStart=point; dragOrigin=ScrollPosition; dragTime=Environment.TickCount64;
    }
    private bool DragCard(Point point)
    {
        if (swipeStart is not { } start || recording != Recording.None || Rules.Length==0) return false;
        var distance=point-start;
        if (!swiping && (Math.Abs(distance.X)<7 || Math.Abs(distance.X)<=Math.Abs(distance.Y))) return false;
        if (!swiping) { FinishReturningPage(); CancelRemoval(); }
        swiping=true; PositionPage(dragOrigin-distance.X/PageStride,0);
        return true;
    }
    private bool FinishDrag(Point point)
    {
        bool moved=swiping;
        double dx=swipeStart.HasValue ? point.X-swipeStart.Value.X : 0;
        double speed=Math.Abs(dx)/Math.Max(1,Environment.TickCount64-dragTime);
        double final=ScrollPosition;
        ResetDrag();
        if (moved)
        {
            int target=(int)Math.Round(final,MidpointRounding.AwayFromZero);
            if (Math.Abs(dx)>=PageWidth*.155 || (Math.Abs(dx)>=10 && speed>.38))
                target=dx<0 ? (int)Math.Floor(dragOrigin+.05)+1 : (int)Math.Ceiling(dragOrigin-.05)-1;
            GoTo(target,true);
        }
        else if (Math.Abs(final-index)>.005) PositionPage(index,165);
        return moved;
    }
    private void ResetDrag()
    {
        swipeStart=null; swiping=false;
        if (Mouse.Captured==Deck) Mouse.Capture(null);
        if (touch!=null) { touch.Capture(null); touch=null; }
    }
    private void TouchDownOnCard(object? sender, TouchEventArgs e)
    {
        if (settingsOpen || recording!=Recording.None || touch!=null) return;
        touch=e.TouchDevice; StartDrag(e.GetTouchPoint(Deck).Position);
        touch.Capture(Deck); e.Handled=true;
    }
    private void TouchUpOnCard(object? sender, TouchEventArgs e)
    {
        if (touch!=e.TouchDevice) return;
        var point=e.GetTouchPoint(Deck).Position;
        bool moved=FinishDrag(point); e.Handled=true;
        if (moved || recording!=Recording.None) return;
        if (editing)
        {
            var overlay = CurrentCard.Remove;
            if (overlay.IsHitTestVisible && overlay.InputHitTest(Deck.TranslatePoint(point,overlay)) != null) ActivateRemoval(index,Deck.TranslatePoint(point,CurrentCard));
            return;
        }
        for(int i=0;i<pages.Count;i++)
        {
            foreach(var button in new[]{pages[i].Source,pages[i].Shortcut,pages[i].NewMapping})
            {
                if(!button.IsVisible || !new Rect(button.RenderSize).Contains(Deck.TranslatePoint(point,button))) continue;
                OpenEndpoint(i,button==pages[i].Shortcut ? Recording.Keyboard : Recording.Mouse);return;
            }
        }
    }
    private void OpenEndpoint(int slot, Recording kind)
    {
        if (settingsOpen || editing || recording!=Recording.None) return;
        StopWheel();GoTo(slot,false);
        BeginRecording(kind, slot==Rules.Length);
    }
    private void ActivateRemoval(int slot, Point? origin)
    {
        if (!editing || recording != Recording.None || slot != index || slot >= Rules.Length) return;
        var binding = Rules[slot];
        if (!ReferenceEquals(binding,pendingRemoval))
        {
            StopWheel(); ResetDrag(); PositionPage(index,0);
            pendingRemoval = binding;
            Paint(origin);
            return;
        }
        FinishReturningPage();
        var keep = Rules.Where((_,i)=>i!=slot).ToArray();
        if (!Save(keep)) return;
        CurrentCard.SetConfirmation(false,false);
        pendingRemoval = null;
        if (keep.Length == 0) SetEditing(false);
        GoTo(Math.Clamp(slot,0,Math.Max(0,keep.Length-1)),false);
        if (IsActive) Keyboard.Focus(editing ? CurrentCard.Remove : Deck);
    }

    private void CancelRemoval()
    {
        if (!Confirming) return;
        pendingRemoval = null;
        Paint();
    }

    private void BeginRecording(Recording kind, bool append = false)
    {
        EndRecording();
        adding = append; recording = kind;
        Listen();
    }
    private void Listen()
    {
        Paint();
        if (recording == Recording.Mouse)
        {
            Source.Focus(); Mouse.Capture(this,CaptureMode.SubTree);
            runtime.SetSourceRecording(true);
            int current = ++epoch;
            recorder = new ShortcutRecorder(new WindowInteropHelper(this).Handle, (vk,down) =>
            {
                long time = Environment.TickCount64;
                if (MouseKeyboardSource.TryMatch(vk, true, out var source))
                    Dispatcher.BeginInvoke(() => { if (current == epoch) SourceEvent(source, down ? SourceEdge.Down : SourceEdge.Up, time); }, DispatcherPriority.Input);
            }, (vk, generated) => MouseKeyboardSource.TryMatch(vk, generated, out _));
        }
        else
        {
            Shortcut.Focus(); int current = ++epoch;
            recorder = new ShortcutRecorder(new WindowInteropHelper(this).Handle, (vk,down) =>
                Dispatcher.BeginInvoke(() => { if (current == epoch) ChordEvent(vk,down); }, DispatcherPriority.Input));
        }
    }
    private void EndRecording()
    {
        if (recording == Recording.None) return;
        recording = Recording.None; adding = false; epoch++;
        runtime.SetSourceRecording(false);
        recorder?.Dispose(); recorder = null;
        pressed.Clear(); chord.Clear(); didRelease = false; draftSource = pressedMouse = null; draftTrigger = MouseTrigger.Follow;
        if (Mouse.Captured == this) Mouse.Capture(null);
        if (IsActive && IsVisible) Keyboard.Focus(Deck);
        Paint();
    }
    private void SourceEvent(MouseSource source, SourceEdge edge, long time)
    {
        if (recording != Recording.Mouse) return;
        if (edge == SourceEdge.Down)
        {
            if (pressedMouse == null) { pressedMouse = source; sourceDownAt = time; }
            return;
        }
        if (pressedMouse != source) return;
        pressedMouse = null;
        if (edge == SourceEdge.Up)
            RecordSource(source, time - sourceDownAt >= runtime.Prefs.HoldMs ? MouseTrigger.Hold : MouseTrigger.Tap);
    }

    private void RecordSource(MouseSource source, MouseTrigger trigger)
    {
        if (Rules.Where((_,i) => adding || i != index).Any(b => b.Source == source && b.Trigger == trigger))
        { Tip(Source, "此操作已有映射"); return; }
        draftSource = source; draftTrigger = trigger;
        if (adding)
        {
            recorder?.Dispose(); recorder = null; epoch++;
            recording = Recording.Keyboard;
            runtime.SetSourceRecording(false);
            if (Mouse.Captured == this) Mouse.Capture(null);
            Listen(); return;
        }
        var rules = Rules.ToArray();
        rules[index] = rules[index] with { Button = source.Button, SourceCode = source.Code, Trigger = trigger };
        if (SaveSource(rules, index)) EndRecording();
    }

    private bool SaveSource(MouseBinding[] rules, int edited)
    {
        var entry = rules[edited];
        for (int i = 0; i < rules.Length; i++)
            if (i != edited && rules[i].Source == entry.Source && rules[i].Trigger == MouseTrigger.Follow)
                rules[i] = rules[i] with { Trigger = entry.Trigger == MouseTrigger.Hold ? MouseTrigger.Tap : MouseTrigger.Hold };
        return Save(rules);
    }

    private static MouseKey? FromMouse(MouseButton button) => button switch
    {
        MouseButton.Left => MouseKey.Left, MouseButton.Right => MouseKey.Right, MouseButton.Middle => MouseKey.Middle,
        MouseButton.XButton1 => MouseKey.Back, MouseButton.XButton2 => MouseKey.Forward, _ => null
    };
    private void CaptureMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (recording != Recording.Mouse) return;
        if (FromMouse(e.ChangedButton) is { } b) SourceEvent(new(b), SourceEdge.Down, Environment.TickCount64);
        e.Handled = true;
    }
    private void CaptureMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (recording != Recording.Mouse || pressedMouse == null) return;
        e.Handled = true;
        if (FromMouse(e.ChangedButton) is { } b) SourceEvent(new(b), SourceEdge.Up, Environment.TickCount64);
    }
    private static InputKey WpfKey(KeyEventArgs e) => e.Key == InputKey.System ? e.SystemKey :
        e.Key == InputKey.ImeProcessed ? e.ImeProcessedKey : e.Key;
    private void CaptureKeyDown(object sender, KeyEventArgs e)
    {
        var key = WpfKey(e);
        if (editing && e.IsRepeat && key is InputKey.Enter or InputKey.Space) { e.Handled=true; return; }
        if (key == InputKey.Escape)
        {
            e.Handled = true;
            if (updatePage) ShowUpdatePage(false); else if (Confirming) CancelRemoval(); else if (settingsOpen) ShowSettingsPage(false); else if (editing) SetEditing(false); else if (recording == Recording.None) CloseToBackground(); else EndRecording();
        }
        else if (settingsOpen) return;
        else if (recording == Recording.Keyboard) { e.Handled = true; ChordEvent(KeyInterop.VirtualKeyFromKey(key), true); }
        else if (recording == Recording.Mouse)
        {
            e.Handled = true;
            if (!e.IsRepeat && MouseKeyboardSource.TryMatch(KeyInterop.VirtualKeyFromKey(key), false, out var source))
                SourceEvent(source, SourceEdge.Down, Environment.TickCount64);
        }
        else if (key is InputKey.Left or InputKey.Right) { e.Handled = true; Navigate(key == InputKey.Left ? -1 : 1); }
    }
    private void CaptureKeyUp(object sender, KeyEventArgs e)
    {
        var key = WpfKey(e);
        if (recording == Recording.Keyboard) { e.Handled = true; ChordEvent(KeyInterop.VirtualKeyFromKey(key), false); }
        else if (recording == Recording.Mouse && MouseKeyboardSource.TryMatch(KeyInterop.VirtualKeyFromKey(key), false, out var source))
        { e.Handled = true; SourceEvent(source, SourceEdge.Up, Environment.TickCount64); }
    }
    private static readonly Dictionary<int,K> Codes = KeyCatalog.ForPlatform(false).ToDictionary(k => {
        KeyCatalog.TryWindows(k, out var vk, out _); return (int)vk;
    });
    private static bool Modifier(K k) => k is K.LAlt or K.RAlt or K.LCtrl or K.RCtrl or K.LShift or K.RShift or K.LWin or K.RWin;
    private void ChordEvent(int vk, bool down)
    {
        if (recording != Recording.Keyboard) return;
        if (vk == 0x1B) { EndRecording(); return; }
        if (!Codes.TryGetValue(vk, out var key)) { Tip(Shortcut, "这个键无法录制"); return; }
        if (down)
        {
            if (!pressed.Add(key)) return;
            if (didRelease || chord.Count >= 5) { EndRecording(); Tip(Shortcut, "请重新录制组合键"); return; }
            chord.Add(key); return;
        }
        if (!pressed.Remove(key)) return;
        didRelease = true;
        if (pressed.Count != 0) return;
        var keys = chord.OrderBy(k => Modifier(k) ? 0 : 1).ToArray();
        var rules = Rules.ToList();
        if (adding) rules.Add(new(draftSource!.Value.Button, Keys: keys, SourceCode: draftSource.Value.Code, Trigger: draftTrigger));
        else rules[index] = rules[index] with { Keys = keys };
        if (adding ? SaveSource(rules.ToArray(),rules.Count - 1) : Save(rules.ToArray()))
        {
            if (adding) index = rules.Count - 1;
            EndRecording(); PositionPage(index,0);
        }
        else { chord.Clear(); didRelease = false; }
    }

    private bool Save(MouseBinding[] rules)
    {
        try { runtime.Save(runtime.Prefs with { MouseBindings = rules }); return true; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { Tip(Deck, ex.Message); return false; }
    }
    private void Tip(FrameworkElement owner, string message)
    {
        if (feedback != null) feedback.IsOpen = false;
        var tip = feedback = new ToolTip { Content = message, PlacementTarget = owner, IsOpen = true };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_,_) => { timer.Stop(); tip.IsOpen = false; if (feedback == tip) feedback = null; };
        timer.Start();
    }
    private void MoreClick(object sender, RoutedEventArgs e)
    {
        int slot = wheelActive ? (int)Math.Round(ScrollPosition,MidpointRounding.AwayFromZero) : index;
        StopWheel();
        ResetDrag();
        if (index != slot || Math.Abs(TrackShift.X + slot * PageStride) > .01) GoTo(slot,false);
        if (updatePage) { ShowUpdatePage(false); return; }
        if (settingsOpen) { ShowSettingsPage(false); return; }
        if (editing) { SetEditing(false); return; }
        EndRecording(); ShowSettingsPage(true);
    }

    private void UpdateHeader()
    {
        if (settingsOpen)
        {
            MoveStroke(GlyphFirst,new(10,3.5),new(5.6,8));
            MoveStroke(GlyphMiddle,new(5.6,8),new(5.6,8));
            MoveStroke(GlyphLast,new(5.6,8),new(10,12.5));
        }
        else if (editing)
        {
            MoveStroke(GlyphFirst,new(2.8,8.1),new(6.3,11.2));
            MoveStroke(GlyphMiddle,new(6.3,11.2),new(6.3,11.2));
            MoveStroke(GlyphLast,new(6.3,11.2),new(13.2,4.5));
        }
        else
        {
            MoveStroke(GlyphFirst,new(2.7,8),new(3.2,8));
            MoveStroke(GlyphMiddle,new(7.75,8),new(8.25,8));
            MoveStroke(GlyphLast,new(12.8,8),new(13.3,8));
        }
        string label = updatePage ? "返回设置" : settingsOpen ? "返回映射" : editing ? "完成编辑" : "更多";
        AutomationProperties.SetName(More,label);
        AutomationProperties.SetAutomationId(More,settingsOpen ? "SettingsBack" : editing ? "DoneEditing" : "More");
    }

    private void MoveStroke(LineGeometry line, Point start, Point end)
    {
        void Move(DependencyProperty property, Point to)
        {
            if ((Point)line.GetAnimationBaseValue(property) == to) return;
            var from = (Point)line.GetValue(property);
            line.BeginAnimation(property,null);
            line.SetValue(property,to);
            if (IsVisible && SystemParameters.ClientAreaAnimation)
                line.BeginAnimation(property,new PointAnimation(from,to,TimeSpan.FromMilliseconds(175)) {
                    EasingFunction=new SineEase { EasingMode=EasingMode.EaseInOut }, FillBehavior=FillBehavior.Stop });
        }
        Move(LineGeometry.StartPointProperty,start);
        Move(LineGeometry.EndPointProperty,end);
    }

    private void SetMaskRadius(double value)
    {
        incoming.RadiusX = incoming.RadiusY = outgoing.RadiusX = outgoing.RadiusY = value;
        settingsEdge.RadiusX = settingsEdge.RadiusY = value;
        mappingCutout.RadiusX = mappingCutout.RadiusY = value*.86;
    }

    private void SetEditing(bool enabled)
    {
        pendingRemoval = null;
        editing = enabled && Rules.Length > 0;
        StopWheel(); ResetDrag();
        GoTo(Math.Min(index,LastPage),false);
    }

    private void EditMappingsClick(object sender, RoutedEventArgs e)
    {
        if (Rules.Length == 0) return;
        ShowSettingsPage(false, index < Rules.Length);
        SetEditing(true);
    }

    private void FinishReturningPage()
    {
        if (!settingsOpen && SettingsLayer.Visibility == Visibility.Visible) ShowSettingsPage(false,false);
    }

    private void ShowSettingsPage(bool open, bool animate = true)
    {
        if (!open && updatePage) ShowUpdatePage(false,false);
        if (!open && !settingsOpen && SettingsLayer.Visibility == Visibility.Collapsed) return;
        if (open)
        {
            HideTray.IsChecked = !runtime.Prefs.ShowTrayIcon;
            LoginStart.IsChecked = runtime.LoginItem.IsEnabled();
            EditMappings.IsEnabled = Rules.Length > 0;
        }
        Point origin = HeaderGlyph.TranslatePoint(new Point(HeaderGlyph.ActualWidth/2,HeaderGlyph.ActualHeight/2),PageHost);
        double w = PageHost.ActualWidth, h = PageHost.ActualHeight;
        double extent = Motion.RevealExtent(origin,PageHost.RenderSize);
        double from = SettingsLayer.OpacityMask != null ? (double)GetValue(RevealRadiusProperty) : settingsOpen ? extent : .01;
        double to = open ? extent : .01;
        int turn = ++transition;
        settingsOpen = open;
        UpdateHeader();
        BeginAnimation(RevealRadiusProperty,null);
        SetValue(RevealRadiusProperty,from);
        SetMaskRadius(from);
        MappingLayer.Visibility = SettingsLayer.Visibility = Visibility.Visible;
        MappingLayer.IsHitTestVisible = !open; SettingsLayer.IsHitTestVisible = open;
        KeyboardNavigation.SetTabNavigation(MappingLayer,open ? KeyboardNavigationMode.None : KeyboardNavigationMode.Continue);
        void Finish()
        {
            if (turn!=transition) return;
            BeginAnimation(RevealRadiusProperty,null);
            SetValue(RevealRadiusProperty,to);
            SetMaskRadius(to);
            MappingLayer.OpacityMask = SettingsLayer.OpacityMask = null;
            MappingLayer.Clip = SettingsLayer.Clip = null;
            MappingLayer.Visibility = open ? Visibility.Hidden : Visibility.Visible;
            SettingsLayer.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            if (IsActive && IsVisible && !Header.IsKeyboardFocusWithin && !(open ? SettingsLayer : MappingLayer).IsKeyboardFocusWithin)
                Keyboard.Focus(Confirming ? CurrentCard.Remove : open ? SettingsLayer : Deck);
        }
        if (!animate || !IsVisible || !SystemParameters.ClientAreaAnimation || w<1 || h<1 || Math.Abs(to-from)<.5)
        { Finish(); return; }
        incoming.Center = incoming.GradientOrigin = outgoing.Center = outgoing.GradientOrigin = origin;
        settingsEdge.Center = mappingCutout.Center = origin;
        // Hit testing follows the moving edge of the feathered mask.
        SettingsLayer.Clip = settingsEdge;
        MappingLayer.Clip = new CombinedGeometry(GeometryCombineMode.Exclude,new RectangleGeometry(new Rect(0,0,w,h)),mappingCutout);
        MappingLayer.OpacityMask = outgoing; SettingsLayer.OpacityMask = incoming;
        var duration = TimeSpan.FromMilliseconds((open ? 460 : 370)*Math.Clamp(Math.Abs(to-from)/extent,.18,1));
        var motion = new DoubleAnimation(from,to,duration) {
            EasingFunction=new SineEase { EasingMode=EasingMode.EaseInOut }, FillBehavior=FillBehavior.Stop
        };
        motion.Completed += (_,_) => Finish();
        BeginAnimation(RevealRadiusProperty,motion);
        Keyboard.Focus(open ? SettingsLayer : Deck);
    }

    private void TraySettingClick(object sender, RoutedEventArgs e)
    {
        try { runtime.Save(runtime.Prefs with { ShowTrayIcon = HideTray.IsChecked != true }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { HideTray.IsChecked = !runtime.Prefs.ShowTrayIcon; Tip(HideTray,ex.Message); }
    }
    private void LoginSettingClick(object sender, RoutedEventArgs e)
    {
        try { runtime.LoginItem.SetEnabled(LoginStart.IsChecked == true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException)
        { Tip(LoginStart,ex.Message); }
        LoginStart.IsChecked = runtime.LoginItem.IsEnabled();
    }
}
