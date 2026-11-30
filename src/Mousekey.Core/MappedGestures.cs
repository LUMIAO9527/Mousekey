namespace Mousekey.Core;

internal sealed class MappedGestures(IDesktopPlatform platform, Settings initial)
{
    // Let a native left-button drag take precedence while the editor gets focus.
    private const int LeftDragGraceMs = 75;
    private sealed class Stroke(long id, MouseBinding binding, PointerEvent start, long voiceId)
    {
        internal readonly long Id = id, VoiceId = voiceId;
        internal MouseBinding Binding = binding;
        internal readonly PointerEvent Start = start;
        internal bool Released, Probing, Ready, Outside;
        internal long ProbeId, ProbeTime, RetryAfter, Duration;
        internal long? MissingSince;
        internal TargetSnapshot? Target;
    }

    private sealed record Voice(long Id, MouseBinding Rule, Key[] Shortcut, IRecordingWatch Watch, long Window, long Control, TargetSnapshot? Editor)
    {
        internal bool LeftEditor;
        internal long? StopSent;
    }
    private Settings settings = initial;
    private readonly List<Stroke> pending = [];
    private long nextId, nextProbe;
    private Voice? voice;
    private Stroke? held;
    private IInputSession? keys;
    public event Action<long, PointerEvent, int>? ProbeRequested;
    public event Action<Status>? Changed;

    public void Configure(Settings next)
    {
        var newRule = next.MouseBindings?.FirstOrDefault(b => b.Source == voice?.Rule.Source &&
            (b.Trigger == voice.Rule.Trigger || voice.Rule.Trigger == MouseTrigger.Follow && b.Trigger == MouseTrigger.Tap));
        foreach (var s in pending.ToArray()) Reject(s);
        ReleaseKeys();
        if (!next.Enabled || newRule == null || !voice!.Shortcut.SequenceEqual(next.KeysFor(newRule)))
            ForgetVoice();
        settings = next;
    }

    public void Handle(PointerEvent e)
    {
        switch (e.Kind)
        {
            case PointerKind.FocusChange:
                if (voice != null) voice.LeftEditor = true;
                return;
            case PointerKind.Cancel:
            case PointerKind.ExternalEnd:
                foreach (var item in pending.Where(s => !s.Released || e.Kind == PointerKind.ExternalEnd).ToArray()) Reject(item);
                if (e.Kind == PointerKind.ExternalEnd && voice != null)
                {
                    if (Activity(e.TimeMs, true) == RecordingActivity.Active) voice!.StopSent = e.TimeMs;
                    else ForgetVoice();
                }
                return;
            case PointerKind.Move:
                if (held is { Binding: { Button: MouseKey.Left, Trigger: MouseTrigger.Follow } } active && Moved(active.Start, e))
                    ReleaseKeys();
                foreach (var item in pending.Where(s => !s.Released && Moved(s.Start, e)).ToArray()) Reject(item);
                return;
            case PointerKind.Up:
                if (held?.Start.Stroke == e.Stroke && held.Binding.Source == e.Source) ReleaseKeys();
                var up = pending.Find(s => s.Start.Stroke == e.Stroke && s.Binding.Source == e.Source);
                if (up == null) return;
                up.Released = true; up.Duration = e.TimeMs - up.Start.TimeMs; up.RetryAfter = 0;
                if (Moved(up.Start, e) || !Choose(up, up.Duration >= settings.HoldMs) || up.Binding.Trigger == MouseTrigger.Hold)
                    Reject(up);
                else Request(up, e.TimeMs);
                Drain(e.TimeMs);
                return;
            case PointerKind.Down:
                var binding = settings.Enabled ? settings.MouseBindings?.FirstOrDefault(b => b.Source == e.Source) : null;
                if (voice != null && e.Button == MouseKey.Left && voice.Rule.Button != MouseKey.Left) voice.LeftEditor = true;
                if (binding == null || held != null || (voice != null && voice.Rule.Source != e.Source && Activity(e.TimeMs) == RecordingActivity.Active))
                { platform.ResolveStroke(e, false); return; }
                var stroke = new Stroke(++nextId, binding, e, voice?.Rule.Source == e.Source ? voice.Id : 0);
                pending.Add(stroke);
                if (binding.Trigger == MouseTrigger.Follow)
                { Request(stroke, e.TimeMs); Drain(e.TimeMs); }
                return;
        }
    }

    private bool Choose(Stroke stroke, bool hold)
    {
        if (stroke.Binding.Trigger == MouseTrigger.Follow) return true;
        var trigger = hold ? MouseTrigger.Hold : MouseTrigger.Tap;
        var rule = settings.MouseBindings!.FirstOrDefault(b => b.Source == stroke.Start.Source && b.Trigger == trigger);
        if (rule == null) return false;
        stroke.Binding = rule;
        return true;
    }

    private bool Moved(PointerEvent start, PointerEvent end)
    {
        double tolerance = settings.MovementDip * Math.Max(.5, start.Scale);
        return Math.Abs(start.X - end.X) > tolerance || Math.Abs(start.Y - end.Y) > tolerance;
    }

    private void Request(Stroke s, long now)
    {
        if (s.Ready || s.Probing || now < s.RetryAfter) return;
        if (!s.Binding.EditableOnly) { s.Ready = true; return; }
        if (voice is { Editor: { } origin } active && active.Id == s.VoiceId &&
            s.Start.WindowAtPoint != 0 && s.Start.WindowAtPoint != origin.WindowId &&
            Activity(now, true) == RecordingActivity.Active)
        {
            // A confirmed recording ends in the original editor. A different window
            // need not answer accessibility requests to allow that second click.
            s.Outside = true;
            s.Ready = true;
            return;
        }
        s.Probing = true;
        s.ProbeTime = now;
        s.ProbeId = ++nextProbe;
        ProbeRequested?.Invoke(s.ProbeId, s.Start, settings.ProbeTimeoutMs);
    }

    public void Tick(long now)
    {
        if (held != null && !platform.IsStrokeDown(held.Start)) ReleaseKeys();
        Activity(now);
        foreach (var s in pending.ToArray())
        {
            if (!s.Released && !platform.IsStrokeDown(s.Start))
            {
                s.MissingSince ??= now;
                if (now - s.MissingSince > 100) { Reject(s); continue; }
            }
            if (s.Probing && now - s.ProbeTime > settings.ProbeTimeoutMs)
                CompleteProbe(s.ProbeId, new(Editability.Unknown, "", 0, "", "probe_timeout"), now);
            else if (s.Binding.Trigger == MouseTrigger.Follow && s.RetryAfter != 0 && !s.Released)
                Request(s, now);
            else if (!s.Released && now - s.Start.TimeMs >= settings.HoldMs && platform.IsStrokeDown(s.Start))
            {
                if (Choose(s, true)) Request(s, now);
                else Reject(s);
            }
        }
        Drain(now);
    }

    public void CompleteProbe(long id, TargetSnapshot target, long now)
    {
        var s = pending.Find(p => p.ProbeId == id && p.Probing);
        if (s == null) return;
        s.Probing = false;
        // An editor activated by this mouse-down can briefly expose its previous focus.
        if (target.Editability == Editability.Unknown && (s.Binding.Trigger == MouseTrigger.Hold ||
            s.Binding is { Trigger: MouseTrigger.Follow, Button: MouseKey.Left }) && !s.Released &&
            s.RetryAfter == 0 && s.Start.WindowAtPoint == platform.ForegroundWindowId && platform.IsStrokeDown(s.Start))
        {
            s.RetryAfter = now + 80;
            return;
        }
        s.Target = target;
        s.Outside = target.Editability != Editability.Editable;
        s.Ready = true;
        Drain(now);
    }

    private RecordingActivity Activity(long now, bool refresh = false)
    {
        if (voice == null) return RecordingActivity.Finished;
        var state = voice.Watch.Check(now, refresh);
        if (state == RecordingActivity.Finished) ForgetVoice();
        return state;
    }

    private bool TransfersFocus(Stroke s)
    {
        var v = voice;
        var p = s.Start;
        if (v == null || s.VoiceId != v.Id || p.Button != MouseKey.Left) return false;
        bool newWindow = p.WindowAtPoint != 0 && p.ForegroundAtDown != 0 && p.WindowAtPoint != p.ForegroundAtDown;
        bool originalFocus = !v.LeftEditor && v.Window == p.ForegroundAtDown && v.Control != 0 && p.FocusAtDown == v.Control;
        bool newControl = originalFocus && p.ControlAtPoint != 0 && (p.ControlAtPoint != v.Control || s.Outside);
        if (!newWindow && !newControl) return false;
        v.LeftEditor = true;
        return true;
    }

    private void Drain(long now)
    {
        // Probes may finish out of order. Dispatch complete clicks in physical order.
        while (pending.Count != 0 && pending[0].Ready)
        {
            var s = pending[0];
            if (!s.Released && s.Binding is { Trigger: MouseTrigger.Follow, Button: MouseKey.Left } &&
                now - s.Start.TimeMs < LeftDragGraceMs) return;
            var window = platform.ForegroundWindowId;
            if (s.Start.WindowAtPoint != 0 && s.Start.WindowAtPoint != window &&
                (!s.Outside || s.VoiceId == 0 || s.Start.ForegroundAtDown != window))
            { Reject(s); continue; }
            var app = platform.ForegroundAppId;
            if (string.IsNullOrEmpty(app) || app.Equals("Mousekey.exe", StringComparison.OrdinalIgnoreCase) ||
                app.Equals("Mousekey.App.exe", StringComparison.OrdinalIgnoreCase))
            { Reject(s); continue; }
            if (s.VoiceId != 0 && s.Binding.Button == MouseKey.Left &&
                (s.Outside || Activity(now, true) == RecordingActivity.Active) && TransfersFocus(s))
            { Reject(s); continue; }
            if (s.Outside)
            {
                if (voice == null || s.VoiceId != voice.Id || (voice.StopSent is long last && now - last < 650) ||
                    (s.Released ? s.Duration : now - s.Start.TimeMs) >= settings.HoldMs)
                { Reject(s); continue; }
                if (!s.Released) return;
                var state = Activity(now);
                if (state == RecordingActivity.Active) state = Activity(now, true);
                if (state == RecordingActivity.Waiting) return;
                if (state != RecordingActivity.Active) { Reject(s); continue; }
            }
            else if ((s.Target != null && (s.Target.WindowId != window || !s.Target.AppId.Equals(app, StringComparison.OrdinalIgnoreCase))) ||
                (s.Binding.Application.Length != 0 && !s.Binding.Application.Equals(app, StringComparison.OrdinalIgnoreCase)) ||
                settings.AppRules.Any(a => !a.Enabled && a.AppId.Equals(app, StringComparison.OrdinalIgnoreCase)))
            { Reject(s); continue; }
            if (held != null || s.Binding.Trigger == MouseTrigger.Hold &&
                (s.Released || s.VoiceId != 0 && Activity(now, true) == RecordingActivity.Active))
            { Reject(s); continue; }
            // The hook may already have posted the matching Up, just behind this probe result.
            if (!s.Released && !platform.IsStrokeDown(s.Start)) return;
            pending.RemoveAt(0);
            Dispatch(s, window, now);
        }
    }

    private void Dispatch(Stroke s, long window, long now)
    {
        bool ending = s.Outside || (voice?.Rule.Source == s.Binding.Source && Activity(now, true) == RecordingActivity.Active);
        IRecordingWatch? watch = null;
        var targetKeys = ending && voice != null ? voice.Shortcut : settings.KeysFor(s.Binding);
        try
        {
            if (ending && voice?.Editor is { } origin &&
                (s.Outside || s.Target?.ControlId != origin.ControlId || window != origin.WindowId))
            {
                var focus = platform.FocusForCommit(origin, window);
                if (focus == CommitFocus.Restored)
                {
                    window = origin.WindowId;
                    Changed?.Invoke(new(GestureState.Activating,"editor_restored","已定位原输入框",origin));
                    if (Activity(Environment.TickCount64,true) != RecordingActivity.Active)
                    { platform.ResolveStroke(s.Start,true); return; }
                }
                else if (focus == CommitFocus.Unavailable)
                {
                    platform.ResolveStroke(s.Start, false);
                    return;
                }
            }
            if (!ending && s.Binding.Trigger != MouseTrigger.Hold) watch = platform.WatchForRecording();
            if (window != platform.ForegroundWindowId) { platform.ResolveStroke(s.Start, false); return; }
            if (!s.Released && !platform.IsStrokeDown(s.Start)) { pending.Insert(0, s); return; }
            var profile = new VoiceProfile { WindowsKeys = targetKeys };
            keys = platform.BeginMapping(profile, s.Start, false, !s.Released);
            held = s;
            platform.ResolveStroke(s.Start, true);
            if (ending && voice != null) voice.StopSent = now;
            else
            {
                ForgetVoice();
                if (watch != null)
                {
                    voice = new(s.Id, s.Binding, targetKeys, watch, window, s.Start.ControlAtPoint, s.Target);
                    watch = null;
                    platform.SetRecordingShortcut(targetKeys);
                }
            }
            Changed?.Invoke(new(GestureState.Holding, "shortcut_sent", "快捷键已发送", s.Target));
            if (s.Released) ReleaseKeys();
        }
        catch (InvalidOperationException) when (held == null && !s.Released && !platform.IsStrokeDown(s.Start))
        { pending.Insert(0, s); }
        catch (Exception ex)
        {
            platform.ResolveStroke(s.Start, false);
            Changed?.Invoke(new(GestureState.Idle, "activation_failed", ex.Message));
        }
        finally { watch?.Dispose(); }
    }

    private void Reject(Stroke s)
    {
        if (pending.Remove(s)) platform.ResolveStroke(s.Start, false);
    }
    private void ReleaseKeys()
    {
        var session = keys;
        keys = null; held = null;
        if (session == null) return;
        try { session.End(); Changed?.Invoke(new(GestureState.Idle, "released", "快捷键已释放")); }
        catch (Exception ex) { platform.EmergencyRelease(); Changed?.Invoke(new(GestureState.Idle, "release_failed", ex.Message)); }
        finally { session.Dispose(); }
    }
    private void ForgetVoice()
    {
        if (voice == null) return;
        voice.Watch.Dispose(); voice = null;
        platform.SetRecordingShortcut(null);
    }
    public void Stop()
    {
        foreach (var s in pending.ToArray()) Reject(s);
        ReleaseKeys(); ForgetVoice();
    }
}
