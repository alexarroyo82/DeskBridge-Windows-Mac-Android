namespace DeskBridge.Core;

public enum InputSource { Physical, Mobile }

// One ledger per source, one effective state at the destination. Only the first
// owner presses and the last owner releases. Repeats retain their source owner.
public sealed class InputOwnership
{
    private readonly Dictionary<(InputSource Source,string Kind,int Code),Packet> held=[];
    public bool Any=>held.Count>0;
    public bool HasOwner(InputSource source)=>held.Keys.Any(k=>k.Source==source);
    public bool Modifiers=>held.Values.Any(p=>p.Kind=="key"&&MouseShortcutRouter.Modifier(p.Code));
    public bool Owns(InputSource source,string kind,int code)=>held.ContainsKey((source,kind,code));
    public bool OtherOwns(InputSource source,string kind,int code)=>held.Keys.Any(k=>k.Source!=source&&k.Kind==kind&&k.Code==code);
    public bool Apply(InputSource source,Packet p)
    {
        var key=(source,p.Kind,p.Code);
        if(p.Down){bool repeat=held.ContainsKey(key);bool occupied=held.Keys.Any(k=>k.Kind==p.Kind&&k.Code==p.Code);held[key]=p;return repeat&&p.Kind=="key"||!occupied;}
        if(!held.Remove(key))return false;
        return !held.Keys.Any(k=>k.Kind==p.Kind&&k.Code==p.Code);
    }
    public List<Packet> Release(InputSource source,bool includeShared=false)
    {
        List<Packet> result=[];
        foreach(var key in held.Keys.Where(k=>k.Source==source).ToArray()) {
            var p=held[key] with {Down=false};held.Remove(key);
            if(includeShared||!held.Keys.Any(k=>k.Kind==p.Kind&&k.Code==p.Code))result.Add(p);
        }
        return result;
    }
    public void Clear()=>held.Clear();
}

public static class UsKeyboard
{
    // Intentionally bounded to the existing receivers' standard US key map.
    // Validate the whole commit before sending any key; never partially type it.
    public static bool TryKey(char c,out int code,out bool shift)
    {
        shift=false;code=0;
        if(c is >= 'a' and <= 'z'){code=char.ToUpperInvariant(c);return true;}
        if(c is >= 'A' and <= 'Z'){code=c;shift=true;return true;}
        if(c is >= '0' and <= '9'){code=c;return true;}
        if(c is '\n' or '\r' or '\t' or ' '){code=c is '\n' or '\r'?13:c=='\t'?9:32;return true;}
        const string plain="`-=[]\\;',./";int[] codes=[192,189,187,219,221,220,186,222,188,190,191];
        const string upper="~_+{}|:\"<>?";
        int at=plain.IndexOf(c);if(at>=0){code=codes[at];return true;}
        at=upper.IndexOf(c);if(at>=0){code=codes[at];shift=true;return true;}
        const string digits=")!@#$%^&*(";at=digits.IndexOf(c);if(at>=0){code=48+at;shift=true;return true;}
        return false;
    }
    public static bool Supported(string text)=>text.Length is >0 and <=256&&text.All(c=>TryKey(c,out _,out _));
}

public static class MobileWire
{
    public const int MaxBytes=8192;
    public static void Validate(Packet p)
    {
        if(!Guid.TryParse(p.Session,out _))throw new InvalidDataException("Invalid controller lease");
        if(p.Payload is not null||p.Displays is not null||p.Hash is not null||p.Text?.Length>1024)throw new InvalidDataException("Controller capability denied");
        if(!double.IsFinite(p.X)||!double.IsFinite(p.Y))throw new InvalidDataException("Invalid controller delta");
        switch(p.Kind) {
            case "ping":case "mobile-bye":case "mobile-reset":case "mobile-picker":break;
            case "mobile-hello":if(!Guid.TryParse(p.Id,out _)||p.Code!=1)throw new InvalidDataException("Controller version/identity mismatch");break;
            case "mobile-move":if(Math.Abs(p.X)>4096||Math.Abs(p.Y)>4096)throw new InvalidDataException("Delta limit exceeded");break;
            case "mobile-button":if(p.Code is <1 or >3)throw new InvalidDataException("Invalid mobile button");break;
            case "mobile-wheel":if(p.Code is <0 or >1||Math.Abs((long)p.Data)>2400)throw new InvalidDataException("Invalid mobile wheel");break;
            case "mobile-key":if(!AllowedKey(p.Code)||p.Scan!=0||p.Flags!=0)throw new InvalidDataException("Invalid mobile key");break;
            case "mobile-text":if(p.Text is null||p.Text.Length is <1 or >256)throw new InvalidDataException("Text limit exceeded");break;
            case "mobile-action":if(p.Code is not (1 or 2)||!Guid.TryParse(p.Id,out _))throw new InvalidDataException("Invalid mobile action");break;
            default:throw new InvalidDataException("Controller capability denied");
        }
    }
    public static bool AllowedKey(int k)=>k is 8 or 9 or 13 or 27 or 32 or >=33 and <=40 or 46 or 91 or 92 or >=112 and <=123 or >=160 and <=165 or >=48 and <=57 or >=65 and <=90;
}

// Host-issued short-lived tickets avoid trusting a phone wall clock. A frame
// delayed in a TCP send buffer expires even when the connection is still alive.
public sealed class MobileAdmission
{
    private readonly Func<long> now;
    private readonly Dictionary<long,long> tickets=[];
    private readonly HashSet<string> commands=[];
    private readonly Queue<string> commandOrder=[];
    private long ticket,lastSequence,window;
    private int events,actions,characters;
    public MobileAdmission(Func<long>? clock=null){now=clock??(()=>Environment.TickCount64);window=now();}
    public long Issue(){long time=now();foreach(var t in tickets.Where(k=>time-k.Value>1500).ToArray())tickets.Remove(t.Key);tickets[++ticket]=time;return ticket;}
    public bool Fresh(long revision)=>tickets.TryGetValue(revision,out long issued)&&now()-issued<=1500;
    public bool Accept(Packet p)
    {
        if(p.Sequence<=lastSequence)throw new InvalidDataException("Stale controller sequence");lastSequence=p.Sequence;
        long time=now();if(time-window>=1000){window=time;events=actions=characters=0;}
        if(++events>400)throw new InvalidDataException("Controller rate exceeded");
        if(!tickets.TryGetValue(p.Revision,out long issued)||time-issued>1500)return false;
        if(p.Kind=="mobile-text"&&(characters+=p.Text!.Length)>512)throw new InvalidDataException("Text rate exceeded");
        if(p.Kind=="mobile-action") {
            if(!commands.Add(p.Id!))return false;
            commandOrder.Enqueue(p.Id!);if(commandOrder.Count>128)commands.Remove(commandOrder.Dequeue());
            if(++actions>8)throw new InvalidDataException("Action rate exceeded");
        }
        return true;
    }
}
