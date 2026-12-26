using System.Reflection;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static class SafeTests
{
    internal static int Run(string output)
    {
        int passed=0,failed=0;List<object> results=[];
        void Check(bool value) {if(!value)throw new Exception("Assertion failed");}
        void Test(string name,Action test) {
            Console.WriteLine("TEST "+name);
            try {test();passed++;results.Add(new {Name=name,Passed=true});}
            catch(Exception e) {failed++;results.Add(new {Name=name,Passed=false,Error=e.ToString()});}
        }
        var display=new DisplayInfo("client","Surface",new(-2880,0,2880,1920),192,192,true);
        Test("Injector ignores input before enter",()=> {
            int calls=0;var i=new InputInjector((_,_,_,_)=>calls++,(_,_,_,_)=>calls++,_=>calls++);
            i.Receive(new() {Kind="key",Code=65,Down=true});i.Receive(new() {Kind="button",Code=1,Down=true});i.Receive(new() {Kind="move"});Check(calls==0);
        });
        Test("Injector enter maps exact client pixels",()=> {
            Vec? point=null;var i=new InputInjector((_,_,_,_)=>{},(_,_,_,_)=>{},p=>point=p) {Display=display};
            i.Receive(new() {Kind="enter",X=1,Y=1});Check(point==new Vec(-1,1919));i.Release();Check(!i.Active);
        });
        Test("Disconnect releases modifiers and every held button",()=> {
            var keys=new List<(int,bool)>();var buttons=new List<uint>();
            var i=new InputInjector((vk,_,_,down)=>keys.Add((vk,down)),(flags,_,_,_)=>buttons.Add(flags),_=>{});
            i.Receive(new() {Kind="enter"});foreach(int vk in new[] {162,164,160,91,65})i.Receive(new() {Kind="key",Code=vk,Down=true});
            for(int b=1;b<=5;b++)i.Receive(new() {Kind="button",Code=b,Down=true});i.Release();
            Check(keys.Count==10&&keys.Count(k=>!k.Item2)==5);Check(buttons.Count==10);Check(!i.PendingRelease&&!i.Active);
            i.Release();Check(keys.Count==10&&buttons.Count==10);
        });
        Test("Key repeats retain one cleanup entry",()=> {
            var events=new List<bool>();var i=new InputInjector((_,_,_,down)=>events.Add(down),(_,_,_,_)=>{},_=>{});
            i.Receive(new() {Kind="enter"});for(int n=0;n<10;n++)i.Receive(new() {Kind="key",Code=65,Down=true});i.Release();Check(events.Count==11&&events.Count(x=>!x)==1);
        });
        Test("Unmatched key-up and button-up are ignored",()=> {
            int calls=0;var i=new InputInjector((_,_,_,_)=>calls++,(_,_,_,_)=>calls++,_=>{});i.Receive(new() {Kind="enter"});i.Receive(new() {Kind="key",Code=65});i.Receive(new() {Kind="button",Code=1});Check(calls==0);
        });
        Test("Protected-desktop cleanup retries until successful",()=> {
            bool reject=false;int ups=0;var i=new InputInjector((_,_,_,down)=>{if(!down) {if(reject)throw new InvalidOperationException();ups++;}},(_,_,_,_)=>{},_=>{});
            i.Receive(new() {Kind="enter"});i.Receive(new() {Kind="key",Code=162,Scan=29,Down=true});reject=true;i.Release();Check(i.PendingRelease&&!i.Active);reject=false;i.Release();Check(!i.PendingRelease&&ups==1);
        });
        Test("Failed key-up retains cleanup custody",()=> {
            bool reject=false;var i=new InputInjector((_,_,_,down)=>{if(!down&&reject)throw new InvalidOperationException();},(_,_,_,_)=>{},_=>{});
            i.Receive(new() {Kind="enter"});i.Receive(new() {Kind="key",Code=162,Down=true});reject=true;try {i.Receive(new() {Kind="key",Code=162});}catch(InvalidOperationException) { }Check(i.PendingRelease);reject=false;i.Release();Check(!i.PendingRelease);
        });
        Test("New enter releases the old input session",()=> {
            int ups=0;var i=new InputInjector((_,_,_,down)=>{if(!down)ups++;},(_,_,_,_)=>{},_=>{});i.Receive(new() {Kind="enter"});i.Receive(new() {Kind="key",Code=164,Down=true});i.Receive(new() {Kind="enter"});Check(ups==1&&!i.PendingRelease&&i.Active);
        });
        Test("Horizontal wheel and XButtons keep protocol flags",()=> {
            List<(uint,int)> events=[];var i=new InputInjector((_,_,_,_)=>{},(flag,data,_,_)=>events.Add((flag,data)),_=>{});i.Receive(new() {Kind="enter"});i.Receive(new() {Kind="wheel",Code=1,Data=-120});i.Receive(new() {Kind="button",Code=5,Down=true});i.Release();Check(events.SequenceEqual(new[] {(0x1000u,-120),(0x80u,2),(0x100u,2)}));
        });
        var local=new List<DisplayInfo> {new("host1","Desktop 1",new(0,0,2560,1440),120,120,true),new("host2","Desktop 2",new(-1920,0,1920,1080),96,96,false)};
        Test("Virtual size, alignment and topology-scoped restoration",()=>{
            using var p=new ArrangementPanel();p.SetDisplays(local,display,new());
            Check(p.SetVirtual(0,.5,0,0));Check(p.SetVirtual(-1,.75,1280,-100));
            Check(p.ValidateLayout()==null);
            var settings=new Settings {Placements=p.Placements,TopologySignature=Controller.Signature(local),RemoteMap=p.RemoteBox,DisplaySizes=p.SavedSizes()};
            using var q=new ArrangementPanel();q.SetDisplays(local,display,JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(settings))!);
            Check(q.RemoteBox==new Box(1280,-100,1350,900)&&q.Placements[0].Map==new Box(0,0,1280,720));
            Check(q.DescribeLayout().SequenceEqual(p.DescribeLayout()));
            q.Editable=false;Check(!q.SetVirtual(0,1,10,10));q.Editable=true;
            q.SetDisplays(local,display with {Id="other"},settings);Check(q.RemoteBox.Width==1800);
            q.SetDisplays([local[0] with {DpiX=192}],display,settings);Check(q.Placements[0].Map.Width==2560);
            p.ResetLayout();Check(p.SavedSizes().Count==0&&p.RemoteBox.Width==1800);
        });
        Test("Resized edges map physical ownership both ways, including portrait and negative coordinates",()=>{
            var portrait=new DisplayInfo("portrait","Portrait",new(-1080,-400,1080,1920),144,144,true);
            var m=new Box(-540,-200,540,960);
            var left=new Portal(portrait,m,new(-1540,0,1000,700),Edge.Left,0,700);
            Check(!left.AtEdge(new(-1080,-20),new(-3,0))&&!left.AtEdge(new(0,500),new(-3,0)));
            Check(left.TryEntryPoint(new(-1078,560),new(-1090,560),new(-12,0),out var edge));
            Check(left.Enter(edge).Y==280&&left.ReturnPosition(new(-539,280)).Y==560);
            var top=new Portal(portrait,m,new(-400,-900,800,700),Edge.Top,-400,0);
            Check(top.AtEdge(new(-540,-400),new(0,-4))&&!top.AtEdge(new(-940,-400),new(0,-4)));
            Check(top.Enter(new(-540,-400)).X==-270&&top.ReturnPosition(new(-270,-199)).X==-540);
        });
        Test("Virtual resizing cannot expose a hidden physical seam even with the Mac above",()=>{
            using var p=new ArrangementPanel();
            p.SetDisplays(local,display,new());p.SetMacDisplays([new("ma","Mac",new(0,0,1280,720),120,120,true)],new());
            Check(p.SetVirtual(1,.5,-2500,0)&&p.SetVirtual(-1,.5,-900,0));
            Check(p.ValidateLayout() is not null);
            Check(p.SetVirtual(-1,.5,-900,840)&&p.ValidateLayout()==null);
        });
        Test("Mac group keeps proportions and display IDs across a custom resize",()=>{
            using var p=new ArrangementPanel();p.SetDisplays(local,display,new());
            p.SetMacDisplays([new("ma","Left",new(-1920,0,1920,1080),120,120,true),new("mb","Right",new(0,0,1080,1920),120,120,false)],new());
            Check(p.SetVirtual(-3,.5,0,-960));
            var mac=p.Regions.Where(r=>r.Device==DeviceSlots.Mac).ToArray();
            Check(mac[0].Map==new Box(0,-960,960,540)&&mac[1].Map==new Box(960,-960,540,960)&&mac[1].Display.Id=="mb");
            Check(p.ValidateLayout()==null);
        });
        Test("Host limits 5–20, default 15, upgrade old preferences without dropping journals",()=>{
            Check(Settings.Parse("{}"u8.ToArray()).CollectionLimit==15);
            for(int n=1;n<=20;n++){
                var profile=Settings.Parse(JsonSerializer.SerializeToUtf8Bytes(new {CollectionLimit=n}));
                Check(profile.CollectionLimit==Math.Max(5,n));
            }
            foreach(int n in new[]{0,21}){
                bool invalid=false;
                try{Settings.Parse(JsonSerializer.SerializeToUtf8Bytes(new {CollectionLimit=n}));}catch(InvalidDataException){invalid=true;}
                Check(invalid);
            }
        });
        Test("All four edges preserve physical position through fractional and extreme map sizes",()=>{
            foreach(double scale in new[]{.25,.625,1.0,1.5,2.0,4.0})
            foreach(Edge side in Enum.GetValues<Edge>()){
                var bounds=new Box(-1920,-1080,1920,1080);
                var map=new Box(-173,55,1920*scale,1080*scale);
                bool vertical=side is Edge.Left or Edge.Right;
                var far=side switch{
                    Edge.Left=>map with{X=map.X-map.Width},Edge.Right=>map with{X=map.Right},
                    Edge.Top=>map with{Y=map.Y-map.Height},_=>map with{Y=map.Bottom}};
                var portal=new Portal(new("id","screen",bounds,144,144,true),map,far,side,
                    vertical?map.Y:map.X,vertical?map.Bottom:map.Right);
                var delta=side switch{Edge.Left=>new Vec(-2,0),Edge.Right=>new Vec(2,0),Edge.Top=>new Vec(0,-2),_=>new Vec(0,2)};
                foreach(double fraction in new[]{.05,.25,.5,.75,.95}){
                    var pos=vertical?new Vec(side==Edge.Left?bounds.X:bounds.Right-1,bounds.Y+fraction*bounds.Height)
                        :new Vec(bounds.X+fraction*bounds.Width,side==Edge.Top?bounds.Y:bounds.Bottom-1);
                    Check(portal.AtEdge(pos,delta)&&!portal.AtEdge(pos,new(-delta.X,-delta.Y)));
                    var target=portal.Enter(pos);var back=portal.ReturnPosition(target);
                    Check(far.Contains(target)&&bounds.Contains(back));
                    Check(Math.Abs(vertical?back.Y-pos.Y:back.X-pos.X)<.001);
                }
            }
        });
        Test("Wire compatibility 1 to 20, shrinking preserves all pending IDs",()=>{
            Check(new Settings().CollectionLimit==15&&JsonSerializer.Deserialize<CollectionState>("{}")!.Limit==15);
            foreach(int count in new[]{1,5,15,20}){
                var c=new ScreenshotCollection(new(){Limit=count});c.StartSession();
                for(int i=0;i<count;i++)c.Reserve("Host");
                bool refused=false;try{c.Reserve("Host");}catch(InvalidOperationException){refused=true;}
                Check(refused&&c.State.Entries.Count==count);
                c.State.Limit=1;ScreenshotCollection.Validate(c.State);
                Check(c.State.Entries.Count==count&&CollectionCounter.From(c.State).Limit==1);
            }
            foreach(int count in new[]{0,21}){
                bool refused=false;try{ScreenshotCollection.Validate(new(){Limit=count});}catch(InvalidDataException){refused=true;}
                Check(refused);
            }
        });
        Test("DPI-aware logical Surface size uses detected scale",()=> {
            using var p=new ArrangementPanel();p.SetDisplays(local,display,new());Check(p.RemoteBox.Width==1800&&p.RemoteBox.Height==1200);Check(p.ValidateLayout() is null);
        });
        Test("Layout restores local offsets and refreshes native size",()=> {
            var s=new Settings {TopologySignature=Controller.Signature(local),Placements=[new("host1",new(100,200,2560,1440)),new("host2",new(-1820,200,1920,1080))],RemoteMap=new(2660,300,2000,1000)};
            using var p=new ArrangementPanel();p.SetDisplays(local,display,s);Check(p.Placements[0].Map.X==100&&p.RemoteBox.Y==300&&p.RemoteBox.Width==1800);Check(p.ValidateLayout() is null);
        });
        Test("Topology changes invalidate obsolete placements",()=> {
            var s=new Settings {TopologySignature="old geometry",Placements=[new("host1",new(999,999,2560,1440))]};using var p=new ArrangementPanel();p.SetDisplays(local,display,s);Check(p.Placements[0].Map==local[0].Bounds);
        });
        Test("Offscreen layout supports dragging and reset",()=> {
            using var p=new ArrangementPanel {Size=new Size(900,330)};p.SetDisplays(local,display,new());using var b=new Bitmap(900,330);p.DrawToBitmap(b,new Rectangle(0,0,900,330));
            var zoom=(double)typeof(ArrangementPanel).GetField("zoom",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(p)!;
            var ox=(double)typeof(ArrangementPanel).GetField("originX",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(p)!;
            var oy=(double)typeof(ArrangementPanel).GetField("originY",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(p)!;
            int x=(int)(ox+(p.RemoteBox.X+p.RemoteBox.Width/2)*zoom),y=(int)(oy+(p.RemoteBox.Y+p.RemoteBox.Height/2)*zoom);
            void Event(string name,int px,int py)=>typeof(ArrangementPanel).GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(p,[new MouseEventArgs(MouseButtons.Left,1,px,py,0)]);
            double oldY=p.RemoteBox.Y;Event("OnMouseDown",x,y);Event("OnMouseMove",x,y+25);Event("OnMouseUp",x,y+25);Check(p.RemoteBox.Y>oldY);Check(p.ValidateLayout() is null);p.ResetLayout();Check(p.RemoteBox.Y==0);
        });
        Test("DPAPI protects and restores Unicode bytes",()=> {var bytes=System.Text.Encoding.UTF8.GetBytes("secret 日本語");var protectedBytes=Protection.Protect(bytes);Check(!protectedBytes.SequenceEqual(bytes));Check(Protection.Unprotect(protectedBytes).SequenceEqual(bytes));});
        ImageFeatureTests.Run(Test);
        UiFeatureTests.Run(Test);
        ShortcutFeatureTests.Run(Test);
        CaptureOperationTests.Run(Test);
        BatchFeatureTests.Run(Test,Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,"scratch"));
        BatchReliabilityTests.Run(Test);
        TrayFeatureTests.Run(Test,Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,"tray-previews"));
        File.WriteAllText(output,JsonSerializer.Serialize(new {Passed=passed,Failed=failed,Scope="Actual native BitBlt on private memory DCs; real PNG/DIB codecs and DPAPI encrypted vault recovery; production batch delivery loop with fake clipboard/focus/input services, failure/cancellation/unknown-read/final-cleanup tests; numeric tray rendering and owned HICON lifecycle without tray registration; synthetic UI scaling and offscreen rendering. No desktop DC, real screen capture, input hooks, real injection, interactive clipboard, tray, foreground UI or browser acceptance.",Tests=results},new JsonSerializerOptions {WriteIndented=true}));
        return failed==0?0:1;
    }
}

