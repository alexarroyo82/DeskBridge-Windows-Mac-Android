using DeskBridge.Core;

namespace DeskBridge;

// A press fixes the local destination. Never look up a replacement target on release.
// Window handles stay on the PC that owns them.
internal sealed record ToolbarGesture(ShortcutAction? Action, object Owner, long Route, BatchFocus? Focus, DisplayInfo? Display=null,int Page=0)
{
    internal static ToolbarGesture? Begin(ShortcutAction? action,object owner,long route,ControllerServices os,DisplayInfo? display,int page)
    {
        if(!os.Interactive()||!Current(os,display))return null;
        if(action==ShortcutAction.CaptureScreen&&page==0)return new(action,owner,route,null,display);
        if(action==null){
            if(page is not (33 or 34)||display==null)return null;
        }else if(action!=ShortcutAction.Paste||page!=0)return null;
        var f=os.NativeInput?BatchEnvironment.ToolbarFocus():os.Focus();
        if(f.Window==0||f.Focus==0||f.Process==0||f.Process==Environment.ProcessId)return null;
        if(display!=null&&!os.OnDisplay(f,display))return null;
        return new(action,owner,route,f,display,page);
    }
    internal static bool Current(ControllerServices os,DisplayInfo? d)=>
        d==null?!os.NativeInput:os.NativeInput?BarDisplay.Current(d,out _):os.Displays().Contains(d);
    internal static void VerifyCapture(ControllerServices os,DisplayInfo? d){
        if(d!=null&&!Current(os,d))throw new InvalidOperationException("Capture display changed.");
    }
}

internal sealed partial class HostEngine
{
    private (PeerConnection? Peer,string? Id,long At) toolbarRelease;

    internal ToolbarGesture? BeginToolbar(ShortcutAction? action,DisplayInfo? display,int page)
    {
        if(network is not {IsCancellationRequested:false} owner||disposed||!ready||Paused||Busy||
           active!=DeviceSlots.Desktop||!SharingLease())return null;
        if(page!=0&&input?.MobileHeld==true)return null;
        return ToolbarGesture.Begin(action,owner,routeGeneration,os,display,page);
    }

    private void ReceiveToolbar(HostSession s,Packet p)
    {
        // Only the current Windows receiver can redeem its last routed left-up,
        // once, for its own desktop. Never accept a target from the wire.
        if(!settings.ShowCaptureBar||s!=Surface||!s.Available||!s.ReceiptCapable||active!=s.Slot||p.Route!=routeGeneration||
           toolbarRelease.Peer!=s.Connection||toolbarRelease.Id!=p.Id||p.Id==null)return;
        var age=Environment.TickCount64-toolbarRelease.At;
        toolbarRelease=default;
        if(age>RecoveryChannel.EventMs||Busy||Paused||!ready||!SharingLease()||!os.Interactive())return;
        Shortcut((ShortcutAction)p.Code,s.Slot,new((ShortcutAction)p.Code,s.Connection!,p.Route,null),p.Code==(int)ShortcutAction.CaptureScreen&&p.ToolbarVersion!=1?null:p.Id);
    }

    private BatchFocus BeginToolbarFocus()=>os.NativeInput?BatchEnvironment.ToolbarFocus():os.Focus();

    private void CheckToolbar(ToolbarGesture? gesture)
    {
        if(gesture==null)return;
        if(disposed||Paused||!os.Interactive()||routeGeneration!=gesture.Route||
           (gesture.Owner is PeerConnection wire
             ? active!=DeviceSlots.Surface||Surface.Connection!=wire||!Surface.Available
             : active!=DeviceSlots.Desktop||network!=gesture.Owner||BeginToolbarFocus()!=gesture.Focus||
               gesture.Display is {} d&&(!ToolbarGesture.Current(os,d)||!os.OnDisplay(gesture.Focus!.Value,d))))
            throw new InvalidOperationException("Toolbar destination changed. Refocus and try again.");
    }
}

internal sealed partial class Controller
{
    private bool toolbarCapable;
    // The receiver owns the last release. The UI owns the pending focus binding.
    private Packet? toolbarRelease;
    private long toolbarReleasedAt;
    private readonly Dictionary<string,ToolbarGesture> toolbarCaptures=[];
    private (string Id,ToolbarGesture Gesture)? toolbarPaste;
    private (string Id,ToolbarGesture Gesture)? toolbarBatch;

    internal ToolbarGesture? BeginToolbar(ShortcutAction? action,DisplayInfo? display=null,int page=0)
    {
        if(disposed||paused||suspended||peerSuspended||page!=0&&CollectionBusy)return null;
        if(hostEngine!=null)return hostEngine.BeginToolbar(action,display,page);
        if(!toolbarCapable||peer is not {Connected:true} wire||!Monitor.TryEnter(receiver))return null;
        long route;
        try{
            route=receipts.Route;
            if(!session.Active||!injector.Active||route<=0||display!=null&&injector.Display!=display)return null;
        }finally{Monitor.Exit(receiver);}
        return ToolbarGesture.Begin(action,wire,route,services,display,page);
    }

    internal bool FinishToolbar(ToolbarGesture gesture)
    {
        if(!settings.ShowCaptureBar||BeginToolbar(gesture.Action,gesture.Display,gesture.Page)!=gesture)return false;
        if(hostEngine!=null){
            if(gesture.Page!=0)services.Page(gesture.Page);
            else hostEngine.Shortcut(gesture.Action!.Value,DeviceSlots.Desktop,gesture);
            return true;
        }
        if(gesture.Owner is not PeerConnection wire||!Monitor.TryEnter(receiver))return false;
        try{
            var up=toolbarRelease;
            toolbarRelease=null;
            if(up?.Id==null||up.Route!=gesture.Route||receipts.Route!=gesture.Route||
               peer!=wire||!injector.Active||injector.PendingRelease)return false;
            if(gesture.Page!=0){
                // A local shortcut, bound to the same authenticated, fresh routed click.
                if(System.Diagnostics.Stopwatch.GetElapsedTime(toolbarReleasedAt).TotalMilliseconds>RecoveryChannel.EventMs||
                   injector.Display!=gesture.Display||!session.Active||!wire.Connected)return false;
                services.Page(gesture.Page);
                return true;
            }
            bool bindCapture=gesture.Action==ShortcutAction.CaptureScreen&&gesture.Display!=null;
            if(!wire.TryQueue(new(){Kind="toolbar",Route=up.Route,Id=up.Id,Code=(int)gesture.Action!.Value,ToolbarVersion=bindCapture?1:0}))return false;
            if(bindCapture){
                if(toolbarCaptures.Count>=ScreenshotCollection.MaxCount)toolbarCaptures.Remove(toolbarCaptures.Keys.First());
                toolbarCaptures[up.Id]=gesture;
            }
            if(gesture.Action==ShortcutAction.Paste)toolbarPaste=(up.Id,gesture);
            return true;
        }finally{Monitor.Exit(receiver);}
    }

    private DisplayInfo? CaptureDisplay(Packet p)
    {
        if(p.ToolbarClick==null)return injector.Display;
        if(!toolbarCaptures.Remove(p.ToolbarClick,out var press)||press.Owner!=peer||
           press.Display is not {} d||!ToolbarGesture.Current(services,d))return null;
        lock(receiver)return receipts.Route==press.Route&&injector.Active&&session.Active?d:null;
    }

    private ToolbarGesture TakeToolbarPaste(string id)
    {
        if(toolbarPaste is not {} pending||pending.Id!=id)
            throw new InvalidOperationException("Toolbar request expired.");
        toolbarPaste=null;
        CheckToolbarPaste(pending.Gesture);
        return pending.Gesture;
    }

    private void CheckToolbarPaste(ToolbarGesture gesture)
    {
        if(BeginToolbar(ShortcutAction.Paste,gesture.Display)!=gesture||!Monitor.TryEnter(receiver))
            throw new InvalidOperationException("Toolbar target changed. Refocus before pasting.");
        try{
            if(receipts.Route!=gesture.Route||injector.PendingRelease||!injector.Active)
                throw new InvalidOperationException("Toolbar route is no longer ready.");
        }finally{Monitor.Exit(receiver);}
    }
}
