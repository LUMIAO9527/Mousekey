namespace HoldSpeak.Core;

public enum Editability { Editable, NotEditable, Unknown }
public enum GestureState { Idle, Candidate, Activating, Holding, AwaitRelease, Suspended }
public enum PointerKind { Down, Up, Move, Cancel, ExternalEnd, FocusChange }
public readonly record struct PointerEvent(PointerKind Kind, double X, double Y, long TimeMs, double Scale = 1, bool MultiClick = false, MouseKey Button = MouseKey.Left, long Stroke = 0, long WindowAtPoint = 0, long ForegroundAtDown = 0, long FocusAtDown = 0, long ControlAtPoint = 0, string SourceCode = "")
{
    public MouseSource Source => new(Button, SourceCode);
}
public sealed record TargetSnapshot(Editability Editability, string AppId, long WindowId, string ControlType, string Reason, string ControlId = "");
public sealed record Status(GestureState State, string Code, string Message, TargetSnapshot? Target = null, TargetSnapshot? ObservedTarget = null, long? TriggerLatencyMs = null, long? DispatchLatencyMs = null);
public sealed record ApplicationOption(string AppId, string Name)
{
    public override string ToString() => Name.Equals(AppId, StringComparison.OrdinalIgnoreCase) ? AppId : $"{Name} · {AppId}";
}
public interface ITargetProbe
{
    Task<TargetSnapshot> ProbeAsync(double x, double y, CancellationToken cancellationToken);
    Task<TargetSnapshot> HoverAsync(double x, double y, CancellationToken cancellationToken) => ProbeAsync(x, y, cancellationToken);
    Task<TargetSnapshot> ActiveAsync(double x, double y, CancellationToken cancellationToken) => ProbeAsync(x, y, cancellationToken);
}
public interface IInputSession : IDisposable
{
    void End();
    void EndExternally() => End();
}
public enum CommitFocus { Unchanged, Restored, Unavailable }
public enum RecordingActivity { Waiting, Active, Finished }
public interface IRecordingWatch : IDisposable
{
    RecordingActivity Check(long now, bool refresh = false);
}
public interface IDesktopPlatform : IDisposable
{
    bool IsMac { get; }
    bool PhysicalLeftDown { get; }
    bool IsDown(MouseKey key) => key == MouseKey.Left && PhysicalLeftDown;
    void SetMappings(Settings settings) { }
    void ResolveStroke(PointerEvent stroke, bool consumed) { }
    IInputSession BeginMapping(VoiceProfile profile, PointerEvent stroke, bool releaseMouse, bool requireDown)
        => Begin(profile, releaseMouse);
    bool IsStrokeDown(PointerEvent stroke) => IsDown(stroke.Button);
    IRecordingWatch? WatchForRecording() => null;
    void SetRecordingShortcut(Key[]? keys) { }
    CommitFocus FocusForCommit(TargetSnapshot editor, long fromWindow) => CommitFocus.Unchanged;
    string ForegroundAppId { get; }
    long ForegroundWindowId => 0;
    string PermissionStatus { get; }
    (double X, double Y) PointerPosition { get; }
    event Action<PointerEvent>? Pointer;
    event Action<string>? Faulted;
    event Action<string>? RecoveryRequested { add { } remove { } }
    ITargetProbe Probe { get; }
    InputMethodInfo? CurrentInputMethod => null;
    InputMethodInfo[] ListInputMethods() => [];
    void Start();
    void SetDetectionEnabled(bool enabled) { }
    IInputSession Begin(VoiceProfile profile, bool releaseMouse);
    void EmergencyRelease();
}
