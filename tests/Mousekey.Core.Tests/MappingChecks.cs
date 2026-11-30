using System.Text.Json;
using Mousekey.Core;

internal static class MappingChecks
{
    private sealed class Watch : IRecordingWatch
    {
        internal RecordingActivity State = RecordingActivity.Waiting;
        public RecordingActivity Check(long now, bool refresh = false) => State;
        public void Dispose() { }
    }
    private sealed class Fixture
    {
        internal readonly FakePlatform Device = new();
        internal readonly Watch Mic = new();
        internal readonly MappedGestures Engine;
        internal readonly List<long> Probes = [];
        internal long Id, Now;
        private MouseKey button;
        internal Fixture(MouseKey source = MouseKey.Left)
        {
            Device.Recording = () => Mic;
            var rules = source == MouseKey.Left ? new MouseBinding[] { new(source) } : [new(MouseKey.Left), new(source, Keys:[Key.LAlt, Key.Z])];
            Engine = new(Device, Settings.WindowsDefaults() with { MouseBindings = rules });
            Engine.ProbeRequested += (id,_,_) => Probes.Add(id);
        }
        internal void Down(MouseKey key = MouseKey.Left, long point = 1, long foreground = 1, long focus = 11, long control = 11, bool multi = false)
        {
            button = key; Id++;
            if (key == MouseKey.Left) Device.Left = true; else Device.SideDown = key;
            Engine.Handle(new(PointerKind.Down,0,0,++Now,MultiClick:multi,Button:key,Stroke:Id,
                WindowAtPoint:point, ForegroundAtDown:foreground, FocusAtDown:focus, ControlAtPoint:control));
        }
        internal void Up()
        {
            if (button == MouseKey.Left) Device.Left = false; else Device.SideDown = null;
            Engine.Handle(new(PointerKind.Up,0,0,++Now,Button:button,Stroke:Id));
        }
        internal void Tick(long duration) { Now += duration; Engine.Tick(Now); }
        internal void Move(int x) => Engine.Handle(new(PointerKind.Move,x,0,++Now));
        internal void Probe(Editability state = Editability.Editable, long? id = null, long? window = null) =>
            Engine.CompleteProbe(id ?? Probes.Last(), new(state,Device.App,window ?? Device.Window,"Edit","fixture"),++Now);
        internal void Tap(MouseKey key = MouseKey.Left) { Down(key); Up(); Probe(); }
        internal void Elsewhere(MouseKey key, Editability type = Editability.NotEditable, long foreground = 2)
        { Device.Window=2; Down(key,2,foreground,33,33); Up(); Probe(type); }
        internal void Check(int starts,int ends) => Require(Device.Begins == starts && Device.Ends == ends);
    }
    private static Fixture Split()
    {
        var f = new Fixture();
        f.Engine.Configure(Settings.WindowsDefaults() with { MouseBindings=[
            new(MouseKey.Left, Keys:[Key.LAlt,Key.Z], Trigger:MouseTrigger.Tap),
            new(MouseKey.Left, Keys:[Key.RAlt], Trigger:MouseTrigger.Hold)] });
        return f;
    }
    private static void Require(bool ok) { if (!ok) throw new Exception("Unexpected mapping result"); }
    internal static readonly (string, Action)[] Cases =
    [
        ("编辑框映射含一个完整的右 Alt 点击", () => {
            var f = new Fixture(); f.Tap(); f.Check(1,1);
            Require(f.Device.Sent!.WindowsKeys.SequenceEqual(new[]{Key.RAlt}));
        }),
        ("左键保留拖动窗口，识别后保持至松开", () => {
            var f = new Fixture(); f.Down(); Require(f.Probes.Count == 1);
            f.Probe(); f.Tick(100); f.Check(1,0); f.Tick(600); f.Check(1,0); f.Up(); f.Check(1,1);
        }),
        ("开始拖动即释放左键映射，不会在松手时补发", () => {
            var f=new Fixture(); f.Down(); f.Probe(); f.Tick(90); f.Check(1,0);
            f.Move(20); f.Check(1,1); f.Up(); f.Check(1,1);
        }),
        ("鼠标双击与快速三击按输入顺序发出", () => {
            var f = new Fixture(); f.Down(); f.Up(); f.Down(multi:true); f.Up(); f.Down(multi:true); f.Up();
            f.Probe(id:f.Probes[2]); f.Probe(id:f.Probes[1]); f.Check(0,0); f.Probe(id:f.Probes[0]); f.Check(3,3);
        }),
        ("拖出后移回与迟到探测保留拖选", () => {
            var f = new Fixture(); f.Down(); f.Tick(500); f.Move(15); f.Move(0); f.Probe(); f.Up(); f.Check(0,0);
            Require(f.Device.Resolved.Single() == (1L,false));
        }),
        ("文件、只读位置与未知控件不开始录音", () => {
            foreach (var type in new[]{Editability.NotEditable,Editability.Unknown}) {
                var f = new Fixture(); f.Down(); f.Up(); f.Probe(type); f.Check(0,0);
                f.Down(); f.Tick(550); f.Probe(type); f.Move(50); f.Up(); f.Check(0,0);
            }
        }),
        ("探测期间切换窗口使旧结果失效", () => {
            var f = new Fixture(); f.Down(); f.Up(); f.Device.Window = 2; f.Probe(window:2); f.Check(0,0);
        }),
        ("同一侧键可以发送组合键或保持组合键", () => {
            var f = new Fixture(MouseKey.Back); f.Tap(MouseKey.Back); f.Check(1,1);
            f.Down(MouseKey.Back); f.Probe(); f.Check(2,1); f.Tick(10000); f.Up(); f.Check(2,2);
            Require(f.Device.Sent!.WindowsKeys.SequenceEqual(new[]{Key.LAlt,Key.Z}));
        }),
        ("输入框开始、切换窗口、原侧键在非输入区结束", () => {
            var f = new Fixture(MouseKey.Middle); f.Tap(MouseKey.Middle); f.Mic.State=RecordingActivity.Active;
            f.Elsewhere(MouseKey.Middle); f.Check(2,2);
            f.Mic.State=RecordingActivity.Finished; f.Tick(700); f.Elsewhere(MouseKey.Middle); f.Check(2,2);
        }),
        ("跨窗结束先定位最初的编辑框再提交快捷键", () => {
            var f=new Fixture(MouseKey.Back); f.Tap(MouseKey.Back); f.Mic.State=RecordingActivity.Active;
            bool restored=false;
            f.Device.CommitTarget=(target,from) => {
                Require(from==2 && target.WindowId==1); f.Device.Window=1; restored=true;return CommitFocus.Restored;
            };
            f.Elsewhere(MouseKey.Back); f.Check(2,2); Require(restored && f.Device.Window==1);
        }),
        ("跨窗结束已确认的录音无需等待另一窗口的控件探测", () => {
            var f = new Fixture();
            f.Tap(); f.Mic.State = RecordingActivity.Active;
            int initialProbes = f.Probes.Count;
            f.Device.Window = 2;
            f.Down(point: 2, foreground: 1); f.Up(); f.Check(1, 1);
            f.Device.CommitTarget = (origin, _) => {
                f.Device.Window = origin.WindowId; return CommitFocus.Restored;
            };
            f.Down(point: 2, foreground: 2); f.Up(); f.Check(2, 2);
            Require(f.Probes.Count == initialProbes && f.Device.Window == 1);
        }),
        ("输入法在回到原编辑框时自行结束，不重复发送启动键", () => {
            var f=new Fixture(MouseKey.Middle); f.Tap(MouseKey.Middle); f.Mic.State=RecordingActivity.Active;
            f.Device.CommitTarget=(target,_) => {
                f.Device.Window=target.WindowId; f.Mic.State=RecordingActivity.Finished;return CommitFocus.Restored;
            };
            f.Elsewhere(MouseKey.Middle); f.Check(1,1);
        }),
        ("原编辑器消失时不在另一个可编辑控件提交", () => {
            var f=new Fixture(MouseKey.Back);f.Tap(MouseKey.Back);f.Mic.State=RecordingActivity.Active;
            f.Device.CommitTarget=(_,_)=>CommitFocus.Unavailable;
            foreach (var state in new[] { Editability.Editable, Editability.NotEditable, Editability.Unknown })
            {
                f.Elsewhere(MouseKey.Back, state);
                f.Check(1, 1);
            }
        }),
        ("尚未录音时点击另一个窗口的编辑框仍能启动", () => {
            var f = new Fixture(); f.Tap(); f.Device.Window=2;
            f.Down(point:2,foreground:1,focus:11,control:22); f.Up(); f.Probe(); f.Check(2,2);
        }),
        ("左键切换前台窗口后再次点击才发送结束键", () => {
            var f = new Fixture(); f.Tap(); f.Mic.State=RecordingActivity.Active;
            f.Elsewhere(MouseKey.Left, foreground:1); f.Check(1,1); f.Elsewhere(MouseKey.Left); f.Check(2,2);
        }),
        ("同窗按钮获取焦点后可从该按钮结束", () => {
            var f = new Fixture(); f.Tap(); f.Mic.State=RecordingActivity.Active;
            f.Down(focus:11,control:22); f.Up(); f.Probe(Editability.NotEditable); f.Check(1,1);
            f.Down(focus:22,control:22); f.Up(); f.Probe(Editability.NotEditable); f.Check(2,2);
        }),
        ("键盘切换焦点后下一次点击直接结束", () => {
            var f=new Fixture(); f.Tap(); f.Mic.State=RecordingActivity.Active;
            f.Engine.Handle(new(PointerKind.FocusChange,0,0,++f.Now));
            f.Down(); f.Up(); f.Probe(Editability.NotEditable); f.Check(2,2);
        }),
        ("输入法延迟打开麦克风仍可处理已松开的结束点击", () => {
            var f=new Fixture(MouseKey.Forward); f.Tap(MouseKey.Forward); f.Elsewhere(MouseKey.Forward); f.Check(1,1);
            f.Mic.State=RecordingActivity.Active; f.Tick(80); f.Check(2,2);
        }),
        ("输入法未启动、已自行停止及无法识别录音均保留外部原操作", () => {
            var f=new Fixture(MouseKey.Back); f.Tap(MouseKey.Back); f.Elsewhere(MouseKey.Back);
            f.Mic.State=RecordingActivity.Finished; f.Tick(3500); f.Check(1,1);
            var g=new Fixture(MouseKey.Back); g.Device.Recording=()=>null; g.Tap(MouseKey.Back);
            g.Elsewhere(MouseKey.Back); g.Check(1,1);
        }),
        ("停止仍在处理时只发一次，持续录音可重试", () => {
            var f=new Fixture(MouseKey.Back); f.Tap(MouseKey.Back); f.Mic.State=RecordingActivity.Active;
            f.Elsewhere(MouseKey.Back); f.Elsewhere(MouseKey.Back); f.Check(2,2); f.Tick(950);
            f.Elsewhere(MouseKey.Back); f.Check(3,3);
        }),
        ("外部键盘结束后不会在非输入区重新唤起", () => {
            var f=new Fixture(MouseKey.Back); f.Tap(MouseKey.Back); f.Mic.State=RecordingActivity.Active;
            f.Engine.Handle(new(PointerKind.ExternalEnd,0,0,++f.Now)); f.Mic.State=RecordingActivity.Finished;
            f.Elsewhere(MouseKey.Back); f.Check(1,1);
        }),
        ("其他鼠标键和文件拖动保留原操作", () => {
            var f=new Fixture(MouseKey.Middle); f.Tap(MouseKey.Middle); f.Mic.State=RecordingActivity.Active;
            f.Down(); f.Move(80); f.Up(); f.Check(1,1); f.Elsewhere(MouseKey.Middle); f.Check(2,2);
        }),
        ("停止、配置更换和丢失松开均清理占用的快捷键", () => {
            var f=new Fixture(); f.Down(); f.Probe(); f.Tick(100); f.Device.Left=false; f.Tick(30); f.Check(1,1);
            f.Down(); f.Probe(); f.Tick(100); f.Engine.Configure(Settings.WindowsDefaults()); f.Check(2,2);
            f.Down(); f.Up(); f.Engine.Stop(); f.Probe(); f.Check(2,2);
        }),
        ("侧键可在指针移到另一窗口时结束原录音", () => {
            var f=new Fixture(MouseKey.Back); f.Tap(MouseKey.Back); f.Mic.State=RecordingActivity.Active;
            f.Down(MouseKey.Back,point:9,foreground:1);f.Up(); f.Probe(Editability.Unknown);f.Check(2,2);
        }),
        ("输入框外的长按仍归原控件", () => {
            var f=new Fixture(MouseKey.Middle); f.Tap(MouseKey.Middle); f.Mic.State=RecordingActivity.Active;
            f.Down(MouseKey.Middle); f.Now+=700; f.Up(); f.Probe(Editability.NotEditable); f.Check(1,1);
        }),
        ("添加其他映射不影响已有录音的结束动作", () => {
            var f=new Fixture(MouseKey.Back);f.Tap(MouseKey.Back);f.Mic.State=RecordingActivity.Active;
            f.Engine.Configure(Settings.WindowsDefaults() with {MouseBindings=[new(MouseKey.Left),new(MouseKey.Back,Keys:[Key.LAlt,Key.Z]),new(MouseKey.F18)]});
            f.Elsewhere(MouseKey.Back);f.Check(2,2);
        }),
        ("既有映射迁移后保留来源、组合键和顺序", () => {
            var json = """{"mouseBindings":[{"button":"back","gesture":"clickToggle","editableOnly":true,"shortcut":{"windowsKeys":["lAlt","z"],"mode":"toggle"}},{"button":"left","gesture":"holdToTalk"}]}""";
            var s=ConfigurationStore.Parse(json); Require(s.MouseBindings!.Select(b=>b.Button).SequenceEqual(new[]{MouseKey.Back,MouseKey.Left}));
            Require(s.KeysFor(s.MouseBindings![0]).SequenceEqual(new[]{Key.LAlt,Key.Z}));
            var saved=JsonSerializer.Serialize(s,ConfigurationStore.Json); Require(!saved.Contains("\"gesture\"") && !saved.Contains("\"shortcut\""));
        }),
        ("同键点按发送组合键、长按只保持另一键", () => {
            var f = Split();
            f.Tap(); f.Check(1,1); Require(f.Device.Sent!.WindowsKeys.SequenceEqual(new[]{Key.LAlt, Key.Z}));
            f.Down(); f.Tick(499); f.Check(1,1);
            f.Tick(1); f.Probe(); f.Check(2,1); Require(f.Device.Sent!.WindowsKeys.SequenceEqual(new[]{Key.RAlt}));
            f.Tick(600); f.Up(); f.Check(2,2);
        }),
        ("长按识别后已松手、单手势另一时长和拖动均不补发", () => {
            var f = Split();
            f.Down(); f.Tick(500); f.Up(); f.Probe(); f.Check(0,0);
            f.Down(); f.Move(18); f.Move(0); f.Tick(600); f.Up(); f.Check(0,0);
            f.Engine.Configure(Settings.WindowsDefaults());
            f.Down(); f.Up(); f.Check(0,0);
            f.Engine.Configure(Settings.WindowsDefaults() with {MouseBindings=[new(MouseKey.Left,Trigger:MouseTrigger.Tap)]});
            f.Down(); f.Tick(700); f.Up(); f.Check(0,0);
        }),
        ("长按等待首个编辑器取得焦点，忽略上一轮迟到的结果", () => {
            var f = Split(); f.Down(); f.Tick(500); long first=f.Probes.Single();
            f.Probe(Editability.Unknown); f.Tick(85); Require(f.Probes.Count==2);
            f.Probe(Editability.NotEditable,id:first); f.Probe(); f.Check(1,0); f.Up(); f.Check(1,1);
        }),
        ("点按录音期间长按不替换结束快捷键", () => {
            var f = Split(); f.Tap(); f.Mic.State=RecordingActivity.Active;
            f.Down(); f.Tick(510); f.Probe(); f.Up(); f.Check(1,1);
            f.Elsewhere(MouseKey.Left); f.Check(2,2); Require(f.Device.Sent!.WindowsKeys.SequenceEqual(new[]{Key.LAlt,Key.Z}));
        }),
        ("扩展键按来源和手势存取，旧配置保留原行为", () => {
            var previous=ConfigurationStore.Parse("""{"mouseBindings":[{"button":"left"}]}""");
            Require(previous.MouseBindings!.Single().Trigger == MouseTrigger.Follow);
            var s=Settings.WindowsDefaults() with {MouseBindings=[
                new(MouseKey.Extra,Keys:[Key.Z],Trigger:MouseTrigger.Tap,SourceCode:"btn:12"),
                new(MouseKey.Extra,Keys:[Key.RAlt],Trigger:MouseTrigger.Hold,SourceCode:"btn:12"),
                new(MouseKey.Extra,Keys:[Key.Z],Trigger:MouseTrigger.Hold,SourceCode:"hid:FF01:0002:1234:5678:FF01:0001")]};
            var saved=ConfigurationStore.Parse(JsonSerializer.Serialize(s, ConfigurationStore.Json));
            Require(saved.MouseBindings!.Select(b=>(b.Source,b.Trigger)).SequenceEqual(s.MouseBindings!.Select(b=>(b.Source,b.Trigger))));
            try { (s with {MouseBindings=[s.MouseBindings[0],s.MouseBindings[0]]}).Validate(); }
            catch(InvalidDataException) { return; } throw new Exception("duplicate gesture accepted");
        }),
        ("空映射可持久化，重复来源无法写入", () => {
            var s=Settings.WindowsDefaults() with { MouseBindings=[] };
            Require(ConfigurationStore.Parse(JsonSerializer.Serialize(s,ConfigurationStore.Json)).MouseBindings!.Length==0);
            try { (s with {MouseBindings=[new(MouseKey.Left),new(MouseKey.Left)]}).Validate(); }
            catch (InvalidDataException) { return; } throw new Exception("duplicate binding accepted");
        })
    ];
}
