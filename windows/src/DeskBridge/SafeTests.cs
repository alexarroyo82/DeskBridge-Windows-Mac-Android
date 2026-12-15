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

