using System.Diagnostics;
using System.Runtime.InteropServices;
using DeskBridge.Core;

namespace DeskBridge;

internal sealed class InputInjector
{
    private readonly Dictionary<int,(int Scan,bool Extended)> keys=[];
    private readonly HashSet<int> buttons=[];
    private readonly Action<int,int,bool,bool> keySend;
    private readonly Action<uint,int,int,int> mouseSend;
    private readonly Action<Vec> move;
    internal InputInjector(Action<int,int,bool,bool>? keySend=null,Action<uint,int,int,int>? mouseSend=null,Action<Vec>? move=null)
    {this.keySend=keySend??Native.InjectKey;this.mouseSend=mouseSend??Native.InjectMouse;this.move=move??Native.Move;}
    internal bool Active {get;private set;}
    internal DisplayInfo? Display {get;set;}
    internal bool PendingRelease=>keys.Count+buttons.Count>0;
    internal bool Owns(Packet p)=>p.Kind=="key"?keys.ContainsKey(p.Code):buttons.Contains(p.Code);
    internal void Receive(Packet p)
    {
        if(p.Kind is "release" or "suspend") {Release();return;}
        if(p.Kind=="enter") {Release();if(PendingRelease) throw new InvalidOperationException("Waiting for Windows input cleanup");Active=true;Move(p);return;}
        if(!Active) return;
        switch(p.Kind) {
            case "move":Move(p);break;
            case "key":
                if(p.Down) { keySend(p.Code,p.Scan,p.Flags==1,true);keys[p.Code]=(p.Scan,p.Flags==1); }
                else if(keys.TryGetValue(p.Code,out var k)) {keySend(p.Code,k.Scan,k.Extended,false);keys.Remove(p.Code);}
                break;
            case "button":
                if(p.Down) {Button(p.Code,true);buttons.Add(p.Code);}
                else if(buttons.Contains(p.Code)) {Button(p.Code,false);buttons.Remove(p.Code);}
                break;
            case "wheel":mouseSend(p.Code==0?0x800u:0x1000u,p.Data,0,0);break;
        }
    }
    private void Move(Packet p) { if(Display is not null) move(Layout.Denormalize(new(p.X,p.Y),Display.Bounds)); }
    private void Button(int code,bool down)
    {
        uint flag=code switch {1=>down?2u:4u,2=>down?8u:16u,3=>down?32u:64u,_=>down?128u:256u};
        mouseSend(flag,code>=4?code-3:0,0,0);
    }
    internal void Release()
    {
        Active=false;
        foreach(var (vk,k) in keys.ToArray()) {
            try {keySend(vk,k.Scan,k.Extended,false);keys.Remove(vk);} catch(InvalidOperationException) { }
        }
        foreach(int b in buttons.ToArray()) {try {Button(b,false);buttons.Remove(b);} catch(InvalidOperationException) { }}
    }
}
// Hooks are adapters. Relative mobile input calls this same routing/state owner;
// it is never injected into the hooks as an input transport.
internal sealed class InputEnvironment
{
    internal bool Hooks {get;init;}=true;
    internal bool BrokeredLocal {get;init;}
    internal Func<Vec,bool>? AtRemoteAnchor {get;init;}
    internal Func<bool>? PhysicalHold {get;init;}
    internal Func<Vec> Cursor {get;init;}=()=>{Native.GetCursorPos(out var p);return new(p.X,p.Y);};
    internal Action<Vec> Warp {get;init;}=Native.Move;
    internal Action<Packet> Local {get;init;}=p=> {
        if(p.Kind=="key")Native.InjectKey(p.Code,p.Scan,p.Flags==1,p.Down);
        else if(p.Kind=="wheel")Native.InjectMouse(p.Code==0?0x800u:0x1000u,p.Data);
        else if(p.Kind=="button")Native.InjectMouse(p.Code switch{1=>p.Down?2u:4u,2=>p.Down?8u:16u,3=>p.Down?32u:64u,_=>p.Down?128u:256u},p.Code>=4?p.Code-3:0);
    };
    internal Action<string> Text {get;init;}=Native.TypeUnicode;
}
internal sealed class InputCapture : IDisposable
{
    private readonly Native.HookProc mouseProc,keyProc;
    private nint mouseHook,keyHook;
    private readonly Func<Packet,bool> send;
    private readonly Action<string> report;
    private readonly Action<ShortcutAction,bool> shortcut;
    private readonly InputEnvironment os;
    private readonly InputOwnership ownership=new();
    internal MouseShortcutRouter Shortcuts {get;}=new();
    private readonly HashSet<int> physicalKeys=[],physicalButtons=[],remoteKeys=[],swallowUps=[],swallowButtonUps=[];
    private Vec previous,anchor,remote;
    private Portal? active;
    private long cooldown;
    private long? physicalMotionFence;
    internal bool MobileCleanupPending {get;private set;}
    internal bool Remote=>active is not null;
    internal string RemoteTarget=>active?.Target??DeviceSlots.Desktop;
    internal Vec Pointer=>Remote?remote:previous;
    internal bool MobileHeld=>ownership.HasOwner(InputSource.Mobile);
    internal Func<string,Packet,bool>? TargetSend {get;set;}
    internal List<RemoteRegion> Regions {get;set;}=[];
    private bool SendFor(string target,Packet packet)=>TargetSend?.Invoke(target,packet)??send(packet);
    private bool Send(Packet packet)=>SendFor(active?.Target??DeviceSlots.Surface,packet);
    internal bool Enabled {get;set;}=true;
    internal int EmergencyKey {get;set;}=(int)Keys.F12;
    internal List<Portal> Portals {get;set;}=[];
    internal List<DisplayInfo> LocalDisplays {get;set;}=[];
    private bool HeldInput=>ownership.Any||physicalKeys.Count>0||physicalButtons.Count>0||os.PhysicalHold?.Invoke()==true;
    internal bool NeutralForRestart=>!HeldInput&&!MobileCleanupPending&&!Shortcuts.PendingKeys&&
        remoteKeys.Count==0&&swallowUps.Count==0&&swallowButtonUps.Count==0;
    internal InputCapture(Func<Packet,bool> send,Action<string> report,Action<ShortcutAction,bool> shortcut,InputEnvironment? environment=null)
    {
        this.send=send;this.report=report;this.shortcut=shortcut;os=environment??new();
        previous=os.Cursor();mouseProc=Mouse;keyProc=Keyboard;
        if(os.Hooks) {
            RefreshPhysicalState();
            mouseHook=Native.SetWindowsHookEx(14,mouseProc,Native.GetModuleHandle(null),0);
            keyHook=Native.SetWindowsHookEx(13,keyProc,Native.GetModuleHandle(null),0);
            if(mouseHook==0||keyHook==0){Dispose();throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(),"Unable to install input hooks");}
        }
    }
    // Returns true when the physical event must be swallowed by the hook.
    internal bool PointerMove(Vec point,Vec delta,bool allowPortal=true)
    {
        if(Remote) {
            if(delta.X==0&&delta.Y==0)return true;
            var next=new Vec(remote.X+delta.X,remote.Y+delta.Y);
            if(!HeldInput)foreach(var region in Regions) {
                if(region.Device==active!.Target&&region.Display.Id==active.RemoteDisplayId)continue;
                if(!DeviceEdges.Cross(active.RemoteMap,region.Map,next,delta,out var entry))continue;
                var old=active;
                if(!SendFor(old.Target,new(){Kind="release"})){ReturnLocal();return true;}
                active=Portals.FirstOrDefault(p=>p.Target==region.Device&&p.RemoteDisplayId==region.Display.Id)??old with {RemoteMap=region.Map,Target=region.Device,RemoteDisplayId=region.Display.Id};
                remote=entry;var mapped=Layout.Normalize(remote,region.Map);
                if(!SendFor(region.Device,new(){Kind="enter",X=mapped.X,Y=mapped.Y,Text=region.Display.Id}))ReturnLocal();
                else os.Warp(anchor);
                return true;
            }
            var returning=!MobileHeld?Portals.FirstOrDefault(p=>p.Target==active!.Target&&(p.RemoteDisplayId is null||p.RemoteDisplayId==active.RemoteDisplayId)&&p.Returns(next,delta)):null;
            if(returning is not null){ReturnLocal(returning.ReturnPosition(next));return true;}
            var b=active!.RemoteMap;remote=new(Math.Clamp(next.X,b.X,b.Right-1),Math.Clamp(next.Y,b.Y,b.Bottom-1));
            var n=Layout.Normalize(remote,b);
            if(!Send(new(){Kind="move",X=n.X,Y=n.Y,Text=active.RemoteDisplayId}))ReturnLocal();
            // Remote movement advances the logical cursor. Recenter the Windows
            // cursor only when its actual position still needs correction.
            if(Remote && os.AtRemoteAnchor?.Invoke(anchor)!=true)os.Warp(anchor);
            return true;
        }
        var origin=previous;
        previous=point;
        if(Enabled&&allowPortal&&!HeldInput&&!Shortcuts.PendingKeys&&Stopwatch.GetTimestamp()>cooldown)foreach(var portal in Portals) {
            if(!portal.TryEntryPoint(origin,point,delta,out var edgePoint))continue;
            if(edgePoint!=point&&LocalDisplays.Any(l=>l.Bounds.Contains(point)))continue;
            var outward=portal.Edge switch{Edge.Left=>new Vec(portal.Local.Bounds.X-1,edgePoint.Y),Edge.Right=>new Vec(portal.Local.Bounds.Right,edgePoint.Y),Edge.Top=>new Vec(edgePoint.X,portal.Local.Bounds.Y-1),_=>new Vec(edgePoint.X,portal.Local.Bounds.Bottom)};
            if(LocalDisplays.Any(l=>l.Id!=portal.Local.Id&&l.Bounds.Contains(outward)))continue;
            remote=portal.Enter(edgePoint);var n=Layout.Normalize(remote,portal.RemoteMap);
            if(!SendFor(portal.Target,new(){Kind="enter",X=n.X,Y=n.Y,Text=portal.RemoteDisplayId}))break;
            active=portal;anchor=new(portal.Local.Bounds.X+portal.Local.Bounds.Width/2,portal.Local.Bounds.Y+portal.Local.Bounds.Height/2);
            os.Warp(anchor);report("Controlling "+portal.Target+" — Ctrl+Alt+"+(Keys)EmergencyKey+" returns here");return true;
        }
        return false;
    }
    internal void RelativeMove(double x,double y)
    {
        if(!Enabled)return;
        var delta=new Vec(x,y);
        // Touch deltas are evaluated before clamping; movement cannot vanish at a
        // Windows edge. The existing Portal/DeviceEdges math remains authoritative.
        if(Remote){PointerMove(new(anchor.X+x,anchor.Y+y),delta);return;}
        var proposed=new Vec(previous.X+x,previous.Y+y);
        var point=ClampLocal(proposed);
        if(!PointerMove(point,delta))os.Warp(point);
    }
    private Vec ClampLocal(Vec point)
    {
        if(LocalDisplays.Count==0)return point;
        if(LocalDisplays.Any(d=>d.Bounds.Contains(point)))return point;
        return LocalDisplays.Select(d=>new Vec(Math.Clamp(point.X,d.Bounds.X,d.Bounds.Right-1),Math.Clamp(point.Y,d.Bounds.Y,d.Bounds.Bottom-1))).MinBy(p=>(p.X-point.X)*(p.X-point.X)+(p.Y-point.Y)*(p.Y-point.Y));
    }
    internal bool Route(InputSource source,Packet p)
    {
        bool passthrough=source==InputSource.Physical&&!Remote&&!p.Down&&p.Kind!="wheel"&&
            !ownership.Owns(source,p.Kind,p.Code)&&!ownership.OtherOwns(source,p.Kind,p.Code);
        bool effective=p.Kind=="wheel"||ownership.Apply(source,p);
        if(!Remote&&source==InputSource.Mobile&&os.BrokeredLocal){os.Local(p);return true;}
        if(!effective)return !passthrough;
        if(Remote){if(!Send(p))ReturnLocal();return true;}
        if(source==InputSource.Mobile){os.Local(p);return true;}
        return false;
    }
    internal void ReleaseMobile()
    {
        // Do not send generic release: that deactivates the desktop receiver and
        // ReturnLocal would relocate the cursor. Only release mobile-owned holds.
        MobileCleanupPending=false;
        foreach(var p in ownership.Release(InputSource.Mobile,!Remote&&os.BrokeredLocal)) {
            try {if(Remote){if(!Send(p)){ReturnLocal();break;}}else os.Local(p);}
            catch(InvalidOperationException){ownership.Apply(InputSource.Mobile,p with{Down=true});MobileCleanupPending=true;}
        }
    }
    internal bool TypeText(string text,out string reason)
    {
        reason="";
        if(!Enabled){reason="Sharing is paused";return false;}
        if(ownership.Modifiers) {
            if(text.Length!=1||!UsKeyboard.TryKey(text[0],out int code,out _)){reason="Release modifiers before entering text";return false;}
            bool wasRemote=Remote;string target=RemoteTarget;
            Route(InputSource.Mobile,new(){Kind="key",Code=code,Down=true});
            if(wasRemote&&(!Remote||RemoteTarget!=target)){reason="Destination disconnected; text stopped";return false;}
            Route(InputSource.Mobile,new(){Kind="key",Code=code,Down=false});return true;
        }
        if(!Remote) {
            var pending=new System.Text.StringBuilder();
            void Flush(){if(pending.Length>0){os.Text(pending.ToString());pending.Clear();}}
            for(int i=0;i<text.Length;i++) {
                char c=text[i];if(c is not ('\r' or '\n' or '\t')){pending.Append(c);continue;}
                Flush();if(c=='\r'&&i+1<text.Length&&text[i+1]=='\n')i++;
                int key=c=='\t'?9:13;Route(InputSource.Mobile,new(){Kind="key",Code=key,Down=true});Route(InputSource.Mobile,new(){Kind="key",Code=key,Down=false});
            }
            Flush();return true;
        }
        if(!UsKeyboard.Supported(text)){reason="This 2.0 receiver supports US-keyboard text only. Unicode/emoji were not sent.";return false;}
        for(int i=0;i<text.Length;i++) {
            char c=text[i];if(c=='\r'&&i+1<text.Length&&text[i+1]=='\n')i++;
            UsKeyboard.TryKey(c,out int key,out bool shift);
            var steps=new List<Packet>();if(shift)steps.Add(new(){Kind="key",Code=160,Down=true});
            steps.Add(new(){Kind="key",Code=key,Down=true});steps.Add(new(){Kind="key",Code=key,Down=false});if(shift)steps.Add(new(){Kind="key",Code=160,Down=false});
            string target=RemoteTarget;
            foreach(var step in steps){Route(InputSource.Mobile,step);if(!Remote||RemoteTarget!=target){reason="Destination disconnected; text stopped without local replay";return false;}}
        }
        return true;
    }
    private nint Mouse(int code,nint wp,nint lp)
    {
        if(code<0)return Native.CallNextHookEx(0,code,wp,lp);
        var h=Marshal.PtrToStructure<Native.MouseHook>(lp);int message=(int)wp;var point=new Vec(h.Point.X,h.Point.Y);
        if(ShortcutInputPolicy.IgnoreMouse(h.Extra,(h.Flags&1)!=0,Remote,message==0x200,Shortcuts.Enabled))return Native.CallNextHookEx(0,code,wp,lp);
        try {
            if(message==0x200) {
                var delta=Remote?new Vec(point.X-anchor.X,point.Y-anchor.Y):new Vec(point.X-previous.X,point.Y-previous.Y);
                if(PointerMove(point,delta))return 1;
            } else {
                int button=message switch{0x201 or 0x202=>1,0x204 or 0x205=>2,0x207 or 0x208=>3,0x20B or 0x20C=>(int)((h.Data>>16)&0xffff)+3,_=>0};
                bool down=message is 0x201 or 0x204 or 0x207 or 0x20B;
                if(button>0){if(down)physicalButtons.Add(button);else physicalButtons.Remove(button);var decision=Shortcuts.MouseButton(button,down,Remote,Environment.TickCount64);if(!down&&swallowButtonUps.Remove(button))return 1;if(decision.Action is {} action)shortcut(action,Remote);if(decision.Suppress)return 1;if(Route(InputSource.Physical,new(){Kind="button",Code=button,Down=down}))return 1;}
                else if(message is 0x20A or 0x20E) {
                    int delta=unchecked((short)(h.Data>>16));
                    if(Remote&&!Shortcuts.Wheel(delta,message==0x20E,(h.Flags&1)!=0,Environment.TickCount64))return 1;
                    if(Route(InputSource.Physical,new(){Kind="wheel",Code=message==0x20A?0:1,Data=delta}))return 1;
                }
            }
        }catch(Exception ex){ReturnLocal();report("Input capture stopped: "+ex.Message);Enabled=false;}
        return Native.CallNextHookEx(0,code,wp,lp);
    }
    internal void RefreshPhysicalState()
    {
        if(Remote||!os.Hooks)return;
        ownership.Release(InputSource.Physical);
        physicalKeys.Clear();physicalButtons.Clear();
        for(int vk=8;vk<256;vk++)if(vk is not (16 or 17 or 18)&&(Native.GetAsyncKeyState(vk)&0x8000)!=0&&!ownership.Owns(InputSource.Mobile,"key",vk)) {physicalKeys.Add(vk);ownership.Apply(InputSource.Physical,new(){Kind="key",Code=vk,Down=true});}
        foreach(var (vk,b) in new[]{(1,1),(2,2),(4,3),(5,4),(6,5)})if((Native.GetAsyncKeyState(vk)&0x8000)!=0&&!ownership.Owns(InputSource.Mobile,"button",b)){physicalButtons.Add(b);ownership.Apply(InputSource.Physical,new(){Kind="button",Code=b,Down=true});}
        Shortcuts.NewSession(physicalKeys);
    }
    private bool Held(int generic,int left,int right)=>physicalKeys.Contains(generic)||physicalKeys.Contains(left)||physicalKeys.Contains(right);
    internal void ResetBrokerShadow()
    {
        if(!os.BrokeredLocal)return;
        ownership.Release(InputSource.Physical);
        physicalKeys.Clear();physicalButtons.Clear();remoteKeys.Clear();swallowUps.Clear();swallowButtonUps.Clear();
    }
    internal void FencePhysicalMotion(long route)=>physicalMotionFence=route;
    internal void AcceptPhysical(BrokerFrame frame,bool current)
    {
        if(frame.Kind==BrokerEvent.Move){
            if(!current)return;
            var point=new Vec(frame.A,frame.B);
            bool rebase=physicalMotionFence==frame.Route;
            physicalMotionFence=null;
            if(rebase){
                // The first fresh position is a baseline. It must not turn
                // the skipped movement into a portal crossing or remote delta.
                if(!Remote)previous=point;
                else if(os.AtRemoteAnchor?.Invoke(anchor)!=true)os.Warp(anchor);
                return;
            }
            var origin=Remote?anchor:previous;
            PointerMove(point,new(point.X-origin.X,point.Y-origin.Y),frame.C==0);
            return;
        }
        bool forwarded=(frame.D&BrokerFrame.Forwarded)!=0,down=(frame.D&BrokerFrame.Down)!=0;
        if(frame.Kind==BrokerEvent.Wheel){if(current&&Remote&&forwarded)Route(InputSource.Physical,new(){Kind="wheel",Code=frame.A,Data=frame.B});return;}
        if(frame.Kind is not (BrokerEvent.Key or BrokerEvent.Button))return;
        if((frame.D&BrokerFrame.Injected)==0){
            var held=frame.Kind==BrokerEvent.Key?physicalKeys:physicalButtons;
            if(down)held.Add(frame.A);else held.Remove(frame.A);
        }
        var packet=new Packet {Kind=frame.Kind==BrokerEvent.Key?"key":"button",Code=frame.A,Scan=frame.B,Flags=(frame.D&BrokerFrame.Extended)!=0?1:0,Down=down};
        if(current&&Remote&&forwarded){
            if(frame.Kind==BrokerEvent.Key){if(down)remoteKeys.Add(frame.A);else remoteKeys.Remove(frame.A);}
            Route(InputSource.Physical,packet);
        }else if(!Remote){
            // Local physical events already went through Windows. The Host
            // tracks the state for routing without injecting them again.
            if(frame.Kind==BrokerEvent.Key)swallowUps.Remove(frame.A);else swallowButtonUps.Remove(frame.A);
            ownership.Apply(InputSource.Physical,packet);
        }
    }
    private nint Keyboard(int code,nint wp,nint lp)
    {
        if(code<0)return Native.CallNextHookEx(0,code,wp,lp);
        var h=Marshal.PtrToStructure<Native.KeyHook>(lp);if(ShortcutInputPolicy.OwnKey(h.Extra))return Native.CallNextHookEx(0,code,wp,lp);
        int vk=(int)h.Vk;bool down=(h.Flags&0x80)==0;bool injected=(h.Flags&0x10)!=0;
        try {
            var decision=Shortcuts.Key(new(vk,(int)h.Scan,(h.Flags&1)!=0,down,injected),Remote,Environment.TickCount64);
            if(decision.ReplayLocal is {} replay)foreach(var key in replay)Native.InjectKey(key.Code,key.Scan,key.Extended,key.Down);
            if(decision.Action is {} action)shortcut(action,Remote);if(decision.Suppress)return 1;
        }catch(Exception ex){ReturnLocal();Enabled=false;report("Shortcut routing stopped: "+ex.Message);}
        if(injected)return Native.CallNextHookEx(0,code,wp,lp);
        if(down)physicalKeys.Add(vk);else physicalKeys.Remove(vk);
        bool wasRemote=Remote;
        if(down&&vk==EmergencyKey&&Held(17,162,163)&&Held(18,164,165)){ReleaseMobile();ReturnLocal();Enabled=false;swallowUps.Add(vk);report("Sharing paused by emergency shortcut. Resume from the tray.");return 1;}
        if(down&&vk==46&&Held(17,162,163)&&Held(18,164,165)){ReleaseMobile();ReturnLocal();Enabled=false;return Native.CallNextHookEx(0,code,wp,lp);}
        if(!down&&swallowUps.Remove(vk))return 1;
        if(wasRemote){if(down)remoteKeys.Add(vk);else remoteKeys.Remove(vk);}
        return Route(InputSource.Physical,new(){Kind="key",Code=vk,Scan=(int)h.Scan,Flags=(int)(h.Flags&1),Down=down})?1:Native.CallNextHookEx(0,code,wp,lp);
    }
    internal void ReturnLocal(Vec? position=null)
    {
        if(active is null)return;
        var portal=active;active=null;Shortcuts.ReturnLocal();
        foreach(int vk in remoteKeys)swallowUps.Add(vk);remoteKeys.Clear();
        foreach(int button in physicalButtons)swallowButtonUps.Add(button);
        ownership.Clear();_=SendFor(portal.Target,new(){Kind="release"});
        var p=position??portal.ReturnPosition(remote);previous=p;
        try{os.Warp(p);}catch(InvalidOperationException){if(os.Hooks){using var attempt=FlightRecorder.Measure(Op.RecenterCursor);Native.SetCursorPos((int)p.X,(int)p.Y);}}
        cooldown=Stopwatch.GetTimestamp()+Stopwatch.Frequency/2;report("Connected — controlling desktop");
    }
    internal void FailSafely(){ReleaseMobile();ReturnLocal();Enabled=false;report("Input rejected by Windows; sharing paused. Protected/elevated windows are unsupported.");}
    public void Dispose()
    {
        ReleaseMobile();ReturnLocal();if(mouseHook!=0)Native.UnhookWindowsHookEx(mouseHook);if(keyHook!=0)Native.UnhookWindowsHookEx(keyHook);mouseHook=keyHook=0;
    }
}
