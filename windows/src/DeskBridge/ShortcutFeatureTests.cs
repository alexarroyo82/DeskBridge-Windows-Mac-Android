using System.Text;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static class ShortcutFeatureTests
{
    internal static void Run(Action<string,Action> test)
    {
        static void Check(bool value) {if(!value)throw new Exception("Shortcut integration assertion failed");}
        test("Middle click and mapped Paste converge once, while physical Ctrl+V stays ordinary",()=> {
            foreach(bool remote in new[]{false,true}){
                var router=new MouseShortcutRouter{RouteLocalPaste=true,BatchPastePending=true};
                int Chord(int[] keys,bool injected,long now) {
                    int actions=0;
                    foreach(var code in keys.Concat(keys.Reverse()).Select((k,i)=>(k,down:i<keys.Length))) {
                        var result=router.Key(new(code.k,0,false,code.down,injected),remote,now);
                        if(result.Action is {} a){Check(a==ShortcutAction.Paste);actions++;}
                    }
                    return actions;
                }
                Check(router.MouseButton(3,true,remote,100).Action==ShortcutAction.Paste);
                Check(router.MouseButton(3,true,remote,101).Action==null);
                Check(router.MouseButton(3,false,remote,102).Suppress);
                Check(Chord([162,86],true,120)==0); // Duplicate software echo.
                Check(Chord([162,86],true,400)==1);
                Check(Chord([162,86],false,700)==0);
                Check(Chord([162,164,160,121],false,1000)==1);
                Check(Chord([162,164,160,121],true,1300)==1);
                Check(!router.PendingKeys);
            }
            Check(!new MouseShortcutRouter().MouseButton(3,true,false,1).Suppress);
        });
        test("Native screenshot command captures the selected client scene and synchronizes its pixels",()=> {
            var host=new Box(0,0,12,10);var surface=new Box(0,0,20,14);
            int hostCaptures=0,surfaceCaptures=0;ClipboardPicture? clientClipboard=null,hostClipboard=null;
            var gate=new ShortcutCommandGate();
            ClipboardPicture Capture(Box b) {
                if(b==host)hostCaptures++;if(b==surface)surfaceCaptures++;
                byte[] pixels=new byte[(int)(b.Width*b.Height*4)];for(int i=0;i<pixels.Length;i+=4) {pixels[i]=b==surface?(byte)190:(byte)20;pixels[i+3]=255;}
                return ClipboardImageCodec.FromPixels(((int)b.Width,(int)b.Height,pixels));
            }
            bool Deliver(Packet p) {
                Check(gate.Accept(p,true,true));ShortcutActions.Execute((ShortcutAction)p.Code,surface,Capture,picture=>clientClipboard=picture,_=>throw new Exception("No key injection expected"));return true;
            }
            Check(ShortcutDispatch.Route(ShortcutAction.CaptureScreen,true,true,Deliver,_=>hostCaptures++));
            Check(hostCaptures==0&&surfaceCaptures==1&&clientClipboard is not null);
            var receiver=new ClipboardImageReceiver();byte[]? png=null;
            foreach(var packet in ClipboardImages.Packets(clientClipboard!.Png,20,14,1))png=receiver.Receive(packet)??png;
            hostClipboard=ClipboardImageCodec.DecodePng(png!);Check(hostClipboard.Width==20&&hostClipboard.Pixels[0]==190&&hostClipboard.Fingerprint==clientClipboard.Fingerprint);
        });
        test("Desktop screenshot works locally without a peer and makes no network request",()=> {
            int captures=0,publishes=0;var b=new Box(10,-10,2,1);var fake=ClipboardImageCodec.FromPixels((2,1,new byte[] {1,2,3,255,4,5,6,255}));
            Check(ShortcutDispatch.Route(ShortcutAction.CaptureScreen,false,false,_=>throw new Exception("Unexpected network"),a=>ShortcutActions.Execute(a,b,screen=>{Check(screen==b);captures++;return fake;},_=>publishes++,_=>throw new Exception())));Check(captures==1&&publishes==1);
        });
        test("Remote paste invokes only the receiving computer's key action and never copies the host screen",()=> {
            int hostKeys=0,clientKeys=0;Check(ShortcutDispatch.Route(ShortcutAction.Paste,true,true,p=> {
                ShortcutActions.Execute((ShortcutAction)p.Code,new(0,0,1,1),_=>throw new Exception("Must not capture"),_=>throw new Exception("Must not overwrite clipboard"),a=>{Check(a==ShortcutAction.Paste);clientKeys++;});return true;
            },_=>hostKeys++));Check(clientKeys==1&&hostKeys==0);
        });
        test("Duplicate remote action identifiers do not repeat a native screenshot",()=> {
            var gate=new ShortcutCommandGate();int captures=0;var p=new Packet {Kind="action",Code=1,Id=Guid.NewGuid().ToString()};
            for(int i=0;i<2;i++)if(gate.Accept(p,true,true))ShortcutActions.Execute(ShortcutAction.CaptureScreen,new(0,0,1,1),_=>{captures++;return ClipboardImageCodec.FromPixels((1,1,new byte[] {10,20,30,255}));},_=>{},_=>{});
            Check(captures==1);
        });
        test("Previous settings load with enabled default M720 mappings and retain pairing/layout fields",()=> {
            var s=Settings.Parse(Encoding.UTF8.GetBytes("{\"Mode\":\"Client\",\"Host\":\"desktop\",\"Clipboard\":false,\"EmergencyKey\":123,\"TopologySignature\":\"original\"}"));
            Check(s.Mode=="Client"&&s.Host=="desktop"&&!s.Clipboard&&s.TopologySignature=="original"&&s.EmergencyKey==123);Check(s.MouseShortcuts&&s.CaptureShortcutKey==(int)Keys.F9&&s.PasteShortcutKey==(int)Keys.F10);
        });
        test("Legacy customized emergency shortcut is preserved without new binding conflict",()=> {
            var s=Settings.Parse(Encoding.UTF8.GetBytes("{\"EmergencyKey\":120}"));Check(s.EmergencyKey==120&&s.CaptureShortcutKey!=120&&s.PasteShortcutKey!=120);
            s=Settings.Parse(Encoding.UTF8.GetBytes("{\"EmergencyKey\":121}"));Check(s.EmergencyKey==121&&s.CaptureShortcutKey!=121&&s.PasteShortcutKey!=121);
        });
        test("Mouse shortcut preferences persist through serialization with original settings",()=> {
            var original=new Settings {CaptureShortcutKey=(int)Keys.F7,PasteShortcutKey=(int)Keys.F8,SoftwareMouseShortcuts=false,MiddleButtonPaste=false,MouseShortcuts=false,Host="saved-desktop",RemoteMap=new(1920,20,1800,1200)};
            var s=Settings.Parse(JsonSerializer.SerializeToUtf8Bytes(original));Check(s.CaptureShortcutKey==original.CaptureShortcutKey&&s.PasteShortcutKey==original.PasteShortcutKey&&!s.SoftwareMouseShortcuts&&!s.MiddleButtonPaste&&!s.MouseShortcuts&&s.RemoteMap==original.RemoteMap&&s.Host==original.Host);
        });
        test("Explicit conflicting shortcut preferences fail validation without changing saved data",()=> {
            bool rejected=false;try {Settings.Parse(Encoding.UTF8.GetBytes("{\"CaptureShortcutKey\":120,\"PasteShortcutKey\":120}"));}catch(InvalidDataException) {rejected=true;}Check(rejected);
        });
        test("Own marked injection stays excluded while remote synthetic buttons and wheels are admitted",()=> {
            Check(ShortcutInputPolicy.OwnKey(Native.Marker));Check(!ShortcutInputPolicy.OwnKey(0));
            Check(ShortcutInputPolicy.IgnoreMouse(Native.Marker,true,true,false));Check(ShortcutInputPolicy.IgnoreMouse(0,true,true,true));Check(!ShortcutInputPolicy.IgnoreMouse(0,true,true,false));Check(ShortcutInputPolicy.IgnoreMouse(0,true,false,false));Check(!ShortcutInputPolicy.IgnoreMouse(0,false,true,false));
            Check(ShortcutInputPolicy.IgnoreMouse(0,true,true,false,false));
        });
    }
}
