using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;
internal static partial class ClipboardPipelineTests
{
    private static void CheckReceipts(string root,Node host,PeerConnection wire)
    {
        using var mac=new StrictMac(host);
        var hub=host.Controller.HostForTest;
        PumpUntil(()=>hub.Mac.Available);
        var checks=new List<string>();
        void Check(bool ok,string name){Expect(ok,name);checks.Add(name);}
        Check(!hub.Mac.ReceiptCapable&&mac.Rejected==0,"Mac retains its legacy hello");
        var proof=new InputReceipts();
        var receiver=new ReceiverReceipts();
        var ledger=new InputInjector((_,_,_,_)=>{},(_,_,_,_)=>{},_=>{});
        var enter=new Packet{Kind="enter",Route=11};
        ledger.Receive(enter);receiver.Enter(11);
        Packet Transition(string kind,int code,bool down,bool overlap=false){
            var p=proof.Prepare(wire,11,new(){Kind=kind,Code=code,Down=down});
            receiver.Before(p,ledger.Owns(p),overlap);
            ledger.Receive(p);return p;
        }
        Transition("key",162,true);
        Transition("button",1,true);
        var partial=Transition("button",1,false);
        Check(ledger.PendingRelease&&receiver.AfterRelease(partial,ledger)==null&&!proof.Neutral,"Modifier prevents partial proof");
        var release=Transition("key",162,false);
        var valid=receiver.AfterRelease(release,ledger)!;
        Framing.Validate(valid);
        Check(!proof.Accept(hub.Mac.Connection!,valid),"Different authenticated connection refused");
        Check(!proof.Accept(wire,valid with {Route=10}),"Wrong route refused");
        Check(!proof.Accept(wire,valid with {Revision=1}),"Wrong revision refused");
        Check(!proof.Accept(wire,valid with {Id=Guid.NewGuid().ToString("N")}),"Wrong operation refused");
        Check(!proof.Neutral&&proof.Accept(wire,valid)&&proof.Neutral,"Matching cumulative proof accepted");
        Check(!proof.Accept(wire,valid),"Duplicate proof refused");
        Transition("button",1,true);
        Check(!proof.Neutral&&!proof.Accept(wire,valid),"New press invalidates proof");
        var up=Transition("button",1,false);
        var old=receiver.AfterRelease(up,ledger)!;
        Transition("key",65,true);
        Check(!proof.Accept(wire,old)&&!proof.Neutral,"Delayed proof cannot cover later key");
        var last=Transition("key",65,false);
        var retired=receiver.AfterRelease(last,ledger)!;
        proof.EndRoute();
        Check(!proof.Accept(wire,retired)&&!proof.Neutral,"Retired route cannot clear uncertainty");
        var unrelated=proof.Prepare(wire,12,new(){Kind="key",Code=65,Down=false});
        Check(unrelated.Id==null&&!proof.Neutral,"New route cannot erase missing old proof");
        proof.ResetForConnect();
        Check(!proof.Accept(wire,retired),"Old proof cannot authorize new run");
        receiver.Enter(11);
        Transition("button",1,true,true);
        var conflict=Transition("button",1,false);
        Check(receiver.AfterRelease(conflict,ledger)==null,"Observed physical overlap inhibits proof");
        proof.ResetForConnect();receiver.Enter(11);
        var orphan=Transition("key",65,false);
        Check(receiver.AfterRelease(orphan,ledger)==null,"Unowned release refused");
        proof.ResetForConnect();receiver.Enter(11);
        Transition("key",65,true);
        var skipped=proof.Prepare(wire,11,new(){Kind="key",Code=65,Down=false});
        receiver.Before(skipped with {Revision=skipped.Revision+1},true,false);
        ledger.Receive(skipped);
        Check(receiver.AfterRelease(skipped,ledger)==null,"Noncontiguous processing refused");
        proof.ResetForConnect();receiver.Enter(11);
        var failed=new InputInjector((_,_,_,down)=>{if(!down)throw new InvalidOperationException();},(_,_,_,_)=>{},_=>{});
        failed.Receive(enter);
        var a=proof.Prepare(wire,11,new(){Kind="key",Code=66,Down=true});
        receiver.Before(a,false,false);failed.Receive(a);
        var b=proof.Prepare(wire,11,new(){Kind="key",Code=66,Down=false});
        receiver.Before(b,true,false);
        bool rejected=false;
        try{failed.Receive(b);}catch(InvalidOperationException){rejected=true;}
        failed.Release();
        Check(rejected&&failed.PendingRelease&&receiver.AfterRelease(b,failed)==null&&!proof.Neutral,"Native adapter rejection and failed cleanup cannot certify neutral");
        bool malformed=false;
        try{Framing.Validate(valid with {Id=null});}catch(InvalidDataException){malformed=true;}
        Check(malformed,"Malformed receipt rejected");
        File.WriteAllText(Path.Combine(root,"checks.json"),JsonSerializer.Serialize(checks));
    }
}
