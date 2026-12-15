using System.Text.Json;
using DeskBridge.Core;
namespace DeskBridge;
internal static class MobileFeatureTests
{
    private sealed class Fixture:IDisposable
    {
        internal readonly List<(string Target,Packet Packet)> Remote=[];
        internal readonly List<Packet> Local=[];
        internal readonly List<string> Text=[];
        internal Vec Cursor=new(799,200);
        internal bool Reject,RejectLocal;
        internal readonly InputCapture Router;
        internal Fixture()
        {
            Router=new(_=>false,_=>{},(_,_)=>{},new(){Hooks=false,Cursor=()=>Cursor,Warp=p=>Cursor=p,Local=p=>{if(RejectLocal)throw new InvalidOperationException();Local.Add(p);},Text=Text.Add}) {
                TargetSend=(target,p)=>{Remote.Add((target,p));return !Reject;},LocalDisplays=[new("host","Desktop",new(0,0,800,600),96,96,true)]
            };
            var surface=new DisplayInfo("surface","Surface",new(0,0,2880,1920),192,192,true);var mac=new DisplayInfo("mac","Mac",new(0,0,1512,982),96,96,true);
            Router.Portals=Layout.Portals(Router.LocalDisplays,[new("host",new(0,0,800,600))],new(800,0,800,600)).Select(p=>p with{Target=DeviceSlots.Surface,RemoteDisplayId="surface"}).ToList();
            Router.Regions=[new(DeviceSlots.Surface,surface,new(800,0,800,600)),new(DeviceSlots.Mac,mac,new(1600,0,800,600))];
        }
        public void Dispose()=>Router.Dispose();
    }
    internal static int Run(string output)
    {
        int passed=0,failed=0;List<object> results=[];
        void Check(bool b){if(!b)throw new Exception("Shared router assertion failed");}
        void Test(string name,Action action){try{action();passed++;results.Add(new{Name=name,Passed=true});}catch(Exception e){failed++;results.Add(new{Name=name,Passed=false,Error=e.ToString()});}}
        Test("Mobile enters existing Surface portal",()=>{using var f=new Fixture();f.Router.RelativeMove(4,0);Check(f.Router.RemoteTarget==DeviceSlots.Surface&&f.Remote[0].Packet.Kind=="enter");});
        Test("Physical movement continues phone remote coordinates",()=>{using var f=new Fixture();f.Router.RelativeMove(4,0);var before=f.Router.Pointer;var anchor=f.Cursor;f.Router.PointerMove(new(anchor.X+5,anchor.Y),new(5,0));Check(f.Router.Pointer.X==before.X+5);});
        Test("Phone continues physical local position",()=>{using var f=new Fixture();f.Router.PointerMove(new(300,200),new(-499,0));f.Router.RelativeMove(2.5,0);Check(f.Router.Pointer==new Vec(302.5,200)&&f.Cursor==f.Router.Pointer);});
        Test("Remote-to-remote uses original DeviceEdges",()=>{using var f=new Fixture();f.Router.RelativeMove(4,0);f.Router.RelativeMove(900,0);Check(f.Router.RemoteTarget==DeviceSlots.Mac);Check(f.Remote.Any(p=>p.Target==DeviceSlots.Surface&&p.Packet.Kind=="release")&&f.Remote.Any(p=>p.Target==DeviceSlots.Mac&&p.Packet.Kind=="enter"));});
        Test("Phone disconnect leaves Mac active",()=>{using var f=new Fixture();f.Router.RelativeMove(4,0);f.Router.RelativeMove(900,0);f.Remote.Clear();f.Router.Route(InputSource.Mobile,new(){Kind="button",Code=1,Down=true});var point=f.Router.Pointer;f.Router.ReleaseMobile();Check(f.Router.RemoteTarget==DeviceSlots.Mac&&f.Router.Pointer==point&&f.Remote.Count==2&&f.Remote[^1].Packet is {Kind:"button",Down:false});});
        Test("Disconnect preserves overlapping physical modifier",()=>{using var f=new Fixture();f.Router.RelativeMove(4,0);f.Remote.Clear();f.Router.Route(InputSource.Physical,new(){Kind="key",Code=162,Down=true});f.Router.Route(InputSource.Mobile,new(){Kind="key",Code=162,Down=true});f.Router.ReleaseMobile();Check(f.Remote.Count==1);f.Router.Route(InputSource.Physical,new(){Kind="key",Code=162,Down=false});Check(f.Remote.Count==2&&!f.Remote[^1].Packet.Down&&f.Router.Remote);});
        Test("Local physical up suppressed while mobile owns button",()=>{using var f=new Fixture();f.Router.Route(InputSource.Mobile,new(){Kind="button",Code=1,Down=true});Check(f.Router.Route(InputSource.Physical,new(){Kind="button",Code=1,Down=true}));Check(f.Router.Route(InputSource.Physical,new(){Kind="button",Code=1,Down=false}));f.Router.ReleaseMobile();Check(f.Local.Count==2&&!f.Local[^1].Down);});
        Test("Held mobile drag blocks boundary crossing",()=>{using var f=new Fixture();f.Router.RelativeMove(4,0);f.Router.Route(InputSource.Mobile,new(){Kind="button",Code=1,Down=true});f.Router.RelativeMove(900,0);Check(f.Router.RemoteTarget==DeviceSlots.Surface);f.Router.RelativeMove(-900,0);Check(f.Router.RemoteTarget==DeviceSlots.Surface);});
        Test("US text sends legacy key messages only",()=>{using var f=new Fixture();f.Router.RelativeMove(4,0);f.Remote.Clear();Check(f.Router.TypeText("Ab!",out _));Check(f.Remote.All(e=>e.Packet.Kind=="key")&&f.Local.Count==0&&f.Text.Count==0);});
        Test("Remote CRLF commit sends one Enter",()=>{using var f=new Fixture();f.Router.RelativeMove(4,0);f.Remote.Clear();Check(f.Router.TypeText("\r\n",out _));Check(f.Remote.Count==2&&f.Remote[0].Packet is{Code:13,Down:true}&&f.Remote[1].Packet is{Code:13,Down:false});});
        Test("Unsupported Unicode commit atomic and clipboard-free",()=>{using var f=new Fixture();f.Router.RelativeMove(4,0);f.Remote.Clear();Check(!f.Router.TypeText("abc😀",out string message)&&message.Contains("Unicode"));Check(f.Remote.Count==0&&f.Local.Count==0&&f.Text.Count==0);});
        Test("Desktop Unicode uses text adapter without clipboard",()=>{using var f=new Fixture();Check(f.Router.TypeText("日本語😀",out _));Check(f.Text.Single()=="日本語😀"&&f.Local.Count==0&&f.Remote.Count==0);});
        Test("Phone newline cannot release a physical Enter hold",()=>{using var f=new Fixture();f.Router.Route(InputSource.Physical,new(){Kind="key",Code=13,Down=true});Check(f.Router.TypeText("\n",out _));Check(f.Local.Count==0);Check(!f.Router.Route(InputSource.Physical,new(){Kind="key",Code=13,Down=false}));});
        Test("Disconnect mid-text never types suffix on Host",()=>{using var f=new Fixture();f.Router.RelativeMove(4,0);f.Reject=true;Check(!f.Router.TypeText("ABC",out _));Check(f.Local.Count==0&&f.Text.Count==0);});
        Test("Fractional relative deltas preserved",()=>{using var f=new Fixture();f.Router.PointerMove(new(100,100),new(-699,-100));for(int i=0;i<10;i++)f.Router.RelativeMove(.1,.1);Check(Math.Abs(f.Router.Pointer.X-101)<.00001&&Math.Abs(f.Router.Pointer.Y-101)<.00001);});
        Test("Paused mobile motion ignored",()=>{using var f=new Fixture();f.Router.Enabled=false;var p=f.Router.Pointer;f.Router.RelativeMove(100,20);Check(f.Router.Pointer==p&&f.Remote.Count==0);});
        Test("Failed local release retained for retry",()=>{using var f=new Fixture();f.Router.Route(InputSource.Mobile,new(){Kind="button",Code=1,Down=true});f.RejectLocal=true;f.Router.ReleaseMobile();Check(f.Router.MobileCleanupPending);f.RejectLocal=false;f.Router.ReleaseMobile();Check(!f.Router.MobileCleanupPending&&f.Local.Count==2&&!f.Local[^1].Down);});
        Test("Tagged output bypasses hook feedback",()=>Check(ShortcutInputPolicy.IgnoreMouse(ShortcutInputPolicy.OwnMarker,true,false,true)&&ShortcutInputPolicy.OwnKey(ShortcutInputPolicy.OwnMarker)));
        Test("Native Unicode plan preserves UTF16 and uses real Enter/Tab keys",()=>{var p=Native.UnicodeInputPlan("😀\r\n\t");Check(p.Length==8&&p[0].U.Key.Scan==0xD83D&&p[2].U.Key.Scan==0xDE00&&p[4].U.Key.Vk==13&&p[6].U.Key.Vk==9);Check(p.All(x=>x.U.Key.Extra==Native.Marker));for(int i=0;i<p.Length;i+=2)Check((p[i].U.Key.Flags&2)==0&&(p[i+1].U.Key.Flags&2)!=0);});
        if(Environment.GetEnvironmentVariable("DESKBRIDGE_LEGACY_CORE") is {} path)Test("Unmodified 2.0 binary validator accepts emitted desktop input",()=>{
            using var f=new Fixture();f.Router.RelativeMove(4,0);f.Router.TypeText("Ab!",out _);f.Router.Route(InputSource.Mobile,new(){Kind="wheel",Code=1,Data=120});f.Router.Route(InputSource.Mobile,new(){Kind="button",Code=2,Down=true});f.Router.ReleaseMobile();
            var context=new System.Runtime.Loader.AssemblyLoadContext("DeskBridge20Protocol",true);
            try{var assembly=context.LoadFromAssemblyPath(Path.GetFullPath(path));var packet=assembly.GetType("DeskBridge.Core.Packet")!;var validate=assembly.GetType("DeskBridge.Core.Framing")!.GetMethod("Validate")!;foreach(var e in f.Remote)validate.Invoke(null,[JsonSerializer.Deserialize(JsonSerializer.Serialize(e.Packet),packet)]);}finally{context.Unload();}
        });
        File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=passed,Failed=failed,Scope="Production shared router with memory input/cursor adapters. No hooks, clipboard, screen capture, foreground windows or physical devices.",Tests=results},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"Shared router: {passed} passed, {failed} failed");return failed==0?0:1;
    }
}
