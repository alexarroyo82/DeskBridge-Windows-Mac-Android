namespace DeskBridge.Core;

public enum ShortcutAction { CaptureScreen=1,Paste=2,Back=3,Forward=4 }
public enum ShortcutSource { ReservedKey,SoftwareKey,MiddleButton }
public readonly record struct ShortcutKey(int Code,int Scan,bool Extended,bool Down,bool Injected);
public static class ShortcutInputPolicy
{
    public const uint OwnMarker=0x44425247;
    public static bool OwnKey(nuint extra)=>extra==OwnMarker;
    public static bool IgnoreMouse(nuint extra,bool injected,bool remote,bool move,bool routeSoftware=true)=>extra==OwnMarker||injected&&(!remote||move||!routeSoftware);
}
public sealed record ShortcutDecision(bool Suppress=false,ShortcutAction? Action=null,ShortcutSource Source=ShortcutSource.SoftwareKey,IReadOnlyList<ShortcutKey>? ReplayLocal=null);

// Pure event policy. The hook has no API for identifying which process injected a
// key, so this recognizes a small set of chords, never arbitrary injected typing.
public sealed class MouseShortcutRouter
{
    public bool Enabled {get;set;}=true;
    public bool SoftwareShortcuts {get;set;}=true;
    public bool MiddlePaste {get;set;}=true;
    public int CaptureKey {get;set;}=120; // F9
    public int PasteKey {get;set;}=121; // F10
    public bool BatchPastePending {get;set;}
    public bool RouteLocalPaste {get;set;}
    private readonly HashSet<int> physical=[],injected=[],consumedModifiers=[];
    private readonly HashSet<(int Code,bool Injected)> suppressedKeys=[];
    private readonly Dictionary<int,ShortcutKey> pending=[];
    private readonly Dictionary<ShortcutAction,(ShortcutSource Source,bool Remote,long Time)> recent=[];
    private (int Code,bool Injected,bool Remote,long Time)? lastReserved;
    private bool middleDown;
    private readonly HashSet<int> navigationDown=[],navigationUps=[];
    private (int Delta,bool Horizontal,bool Injected,long Time)? lastWheel;
    public bool PendingKeys=>injected.Count>0;
    public void SeedPhysical(IEnumerable<int> keys) {physical.Clear();foreach(int k in keys)physical.Add(k);}
    public void NewSession(IEnumerable<int> keys)
    {
        injected.Clear();suppressedKeys.RemoveWhere(k=>k.Injected);pending.Clear();consumedModifiers.Clear();recent.Clear();lastReserved=null;navigationDown.Clear();navigationUps.Clear();middleDown=false;lastWheel=null;SeedPhysical(keys);
    }
    public static bool Modifier(int k)=>k is 16 or 17 or 18 or 91 or 92 or >=160 and <=165;
    private bool Held(params int[] keys)=>keys.Any(k=>physical.Contains(k)||injected.Contains(k));
    private bool SoftwareHeld(params int[] keys)=>keys.Any(injected.Contains);
    public ShortcutDecision Key(ShortcutKey key,bool remote,long milliseconds)
    {
        var held=key.Injected?injected:physical;
        bool repeat=key.Down && !held.Add(key.Code);
        if(!key.Down)held.Remove(key.Code);
        if(!key.Down && suppressedKeys.Remove((key.Code,key.Injected)))return new(true);
        if(Modifier(key.Code)) {
            if(key.Injected && !key.Down && consumedModifiers.Remove(key.Code)) {pending.Remove(key.Code);return new(true);}
            if(key.Injected && key.Down && consumedModifiers.Contains(key.Code))return new(true);
            if(key.Injected && !key.Down && pending.Remove(key.Code,out var original))return new(true,ReplayLocal:[original,key]);
            if(key.Injected && key.Down && (remote||BatchPastePending||RouteLocalPaste) && Enabled) {pending.TryAdd(key.Code,key);return new(true);}
            return new();
        }
        if(suppressedKeys.Contains((key.Code,key.Injected)))return new(true);
        if(key.Injected && !remote && consumedModifiers.Count>0) {
            // A disconnect/emergency return can split a software chord. Discard
            // its remaining keys rather than typing an orphan key on the Host.
            if(key.Down)suppressedKeys.Add((key.Code,key.Injected));return new(true);
        }
        bool ctrl=Held(17,162,163),shift=Held(16,160,161),alt=Held(18,164,165),win=Held(91,92);
        ShortcutAction? action=null;var source=ShortcutSource.SoftwareKey;
        if(Enabled && key.Down && ctrl&&shift&&alt&&!win && (key.Code==CaptureKey||key.Code==PasteKey)) {
            action=key.Code==CaptureKey?ShortcutAction.CaptureScreen:ShortcutAction.Paste;source=ShortcutSource.ReservedKey;
        } else if(Enabled && SoftwareShortcuts && key.Injected && (remote||BatchPastePending||RouteLocalPaste) && key.Down) {
            bool softwareCtrl=SoftwareHeld(17,162,163),softwareShift=SoftwareHeld(16,160,161),softwareAlt=SoftwareHeld(18,164,165),softwareWin=SoftwareHeld(91,92);
            // Physical modifiers already belong to the remote input ledger. They
            // must not turn a mouse-generated action into an unrecognized Host chord.
            if(remote&&key.Code==44)action=ShortcutAction.CaptureScreen;
            else if(remote&&key.Code==83 && win&&shift&&!softwareCtrl&&!softwareAlt)action=ShortcutAction.CaptureScreen;
            else if(key.Code==86 && ctrl&&!softwareShift&&!softwareAlt&&!softwareWin)action=ShortcutAction.Paste;
            else if(remote&&(key.Code==166&&!softwareCtrl&&!softwareShift&&!softwareAlt&&!softwareWin || key.Code==37&&alt&&!softwareCtrl&&!softwareShift&&!softwareWin))action=ShortcutAction.Back;
            else if(remote&&(key.Code==167&&!softwareCtrl&&!softwareShift&&!softwareAlt&&!softwareWin || key.Code==39&&alt&&!softwareCtrl&&!softwareShift&&!softwareWin))action=ShortcutAction.Forward;
        }
        if(action is {} chosen) {
            suppressedKeys.Add((key.Code,key.Injected));
            foreach(int k in pending.Keys)consumedModifiers.Add(k);pending.Clear();
            bool echo=false;
            if(source==ShortcutSource.ReservedKey&&!repeat) {
                echo=lastReserved is {} last&&last.Code==key.Code&&last.Injected!=key.Injected&&last.Remote==remote&&milliseconds-last.Time is >=0 and <180;
                if(!echo)lastReserved=(key.Code,key.Injected,remote,milliseconds);
            }
            return new(true,!repeat&&!echo&&Allow(chosen,source,remote,milliseconds)?chosen:null,source);
        }
        if(key.Injected && pending.Count>0) {
            var replay=pending.Values.Append(key).ToArray();pending.Clear();return new(true,ReplayLocal:replay);
        }
        return new();
    }
    public ShortcutDecision MouseButton(int button,bool down,bool remote,long milliseconds)
    {
        if(button is 4 or 5) {
            if(!down) {navigationDown.Remove(button);return new(navigationUps.Remove(button));}
            if(!Enabled || !SoftwareShortcuts || !remote)return new();
            if(!navigationDown.Add(button))return new(true);
            navigationUps.Remove(button);
            bool allow=Allow(button==4?ShortcutAction.Back:ShortcutAction.Forward,ShortcutSource.MiddleButton,remote,milliseconds);
            if(!allow)navigationUps.Add(button);return new(!allow);
        }
        if(button!=3)return new();
        if(!down && middleDown) {middleDown=false;return new(true);}
        if(!Enabled || !MiddlePaste || !(remote||BatchPastePending))return new();
        bool repeat=middleDown;middleDown=down;
        return new(true,down&&!repeat&&Allow(ShortcutAction.Paste,ShortcutSource.MiddleButton,remote,milliseconds)?ShortcutAction.Paste:null,ShortcutSource.MiddleButton);
    }
    public bool Wheel(int delta,bool horizontal,bool injectedEvent,long milliseconds)
    {
        if(lastWheel is {} last && last.Delta==delta && last.Horizontal==horizontal && last.Injected!=injectedEvent && milliseconds-last.Time is >=0 and <12)return false;
        lastWheel=(delta,horizontal,injectedEvent,milliseconds);return true;
    }
    private bool Allow(ShortcutAction action,ShortcutSource source,bool remote,long now)
    {
        if(recent.TryGetValue(action,out var previous) && previous.Remote==remote && previous.Source!=source && now-previous.Time is >=0 and <180)return false;
        recent[action]=(source,remote,now);return true;
    }
    public void ReturnLocal()
    {
        foreach(int k in pending.Keys)consumedModifiers.Add(k);pending.Clear();
        middleDown=false;navigationDown.Clear();lastWheel=null;
    }
}

public sealed class ShortcutCommandGate
{
    public const int ProtocolVersion=3;
    private readonly HashSet<string> seen=[];
    private readonly Queue<string> order=[];
    public bool Accept(Packet packet,bool active,bool available)
    {
        if(!active||!available||packet.Kind!="action"||!Guid.TryParse(packet.Id,out _)||!Enum.IsDefined((ShortcutAction)packet.Code)||!seen.Add(packet.Id))return false;
        order.Enqueue(packet.Id);if(order.Count>256)seen.Remove(order.Dequeue());return true;
    }
    public void Reset() {seen.Clear();order.Clear();}
}

public readonly record struct ActionKey(int Code,bool Down);
public static class ShortcutKeyPlan
{
    // Neutralize forwarded modifiers just for this atomic action, then restore
    // them so their eventual physical key-ups retain the original ledger.
    public static List<ActionKey> Build(ShortcutAction action,IEnumerable<int> held)
    {
        var modifiers=held.Where(MouseShortcutRouter.Modifier).Distinct().ToArray();List<ActionKey> result=[];
        foreach(int k in modifiers)result.Add(new(k,false));
        if(action==ShortcutAction.Paste)result.AddRange([new(162,true),new(86,true),new(86,false),new(162,false)]);
        else if(action is ShortcutAction.Back or ShortcutAction.Forward) {int k=action==ShortcutAction.Back?166:167;result.Add(new(k,true));result.Add(new(k,false));}
        else throw new ArgumentException("This action is not a key command.",nameof(action));
        // Ctrl first keeps a restored Alt from activating a menu on its own.
        foreach(int k in modifiers.OrderBy(k=>k is 17 or 162 or 163?0:1))result.Add(new(k,true));
        return result;
    }
}

public static class ShortcutDispatch
{
    public static bool Route(ShortcutAction action,bool remote,bool peerCapable,Func<Packet,bool> send,Action<ShortcutAction> local)
    {
        if(remote)return peerCapable&&send(new() {Kind="action",Id=Guid.NewGuid().ToString(),Code=(int)action});
        local(action);return true;
    }
}

public sealed record ShortcutRequest(ShortcutAction Action,DisplayInfo? Display);
public enum ShortcutSchedule { Run,Queued,Rejected }
public sealed class ShortcutActionQueue
{
    public const int MaxPending=16;
    private readonly Queue<ShortcutRequest> pending=[];
    public bool Capturing {get;private set;}
    public ShortcutSchedule Offer(ShortcutRequest request)
    {
        if(Capturing) {
            if(pending.Count>=MaxPending)return ShortcutSchedule.Rejected;
            pending.Enqueue(request);return ShortcutSchedule.Queued;
        }
        Capturing=request.Action==ShortcutAction.CaptureScreen;return ShortcutSchedule.Run;
    }
    public void CaptureReady()=>Capturing=false;
    public bool Take(out ShortcutRequest? request)
    {
        request=null;if(Capturing||pending.Count==0)return false;
        request=pending.Dequeue();return true;
    }
    public void Cancel() {Capturing=false;pending.Clear();}
}
