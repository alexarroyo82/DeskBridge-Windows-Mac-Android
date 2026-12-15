using DeskBridge.Core;

namespace DeskBridge;

internal sealed partial class HostEngine
{
    internal readonly struct UiSpan : IDisposable
    {
        private readonly FlightRecorder.Span measured;
        private readonly LifecycleWorker? lifecycle;
        private readonly Op op;
        private readonly (long,long) previous;
        internal long EnclosingOperation=>previous.Item1;
        internal UiSpan(Op op,LifecycleWorker? lifecycle){
            this.op=op;this.lifecycle=lifecycle;measured=FlightRecorder.Measure(op);
            previous=lifecycle?.Enter(op)??default;
        }
        public void Dispose(){lifecycle?.Leave(op,previous);measured.Dispose();}
    }
    private UiSpan UiOperation(Op op)=>FlightRecorder.Current is null?default:new(op,os.Lifecycle);
    private static void WatchTransport(PeerConnection peer,int slot){
        if(FlightRecorder.Current is null)return;
        peer.MeasureQueue=true;
        peer.ObserveClose=()=>FlightRecorder.Measure(Op.TransportClose);
        FlightRecorder.Note(FlightId.Session,slot,peer.DiagnosticId,1);
    }
    private readonly long[] wheelTraffic=new long[3],keyTraffic=new long[3];
    private void CountNavigation(bool wheel){
        if(FlightRecorder.Current is null)return;
        int target=active==DeviceSlots.Desktop?0:active==DeviceSlots.Surface?1:2;
        if(wheel)wheelTraffic[target]++;else keyTraffic[target]++;
    }
    private void SampleFlight(){
        if(FlightRecorder.Current is null)return;
        for(int target=0;target<3;target++){
            if(wheelTraffic[target]+keyTraffic[target]==0)continue;
            FlightRecorder.Note(FlightId.MobileNavigation,target,wheelTraffic[target],keyTraffic[target],routeGeneration);
            wheelTraffic[target]=keyTraffic[target]=0;
        }
        void Peer(PeerConnection? p,int slot){
            if(p is null)return;
            var depth=p.LabQueueDepth;
            FlightRecorder.Note(FlightId.Peer,slot,p.DiagnosticId,p.ReceiveAgeMs,p.WriteAgeMs);
            FlightRecorder.Note(FlightId.QueueAge,p.DiagnosticId,depth.Control,depth.Bulk,p.QueueAgeMs);
        }
        Peer(Surface.Connection,1);Peer(Mac.Connection,2);Peer(mobile?.Connection,3);
        FlightRecorder.Note(FlightId.Listener,listening,routeGeneration,Surface.ImageAcks.Count+Mac.ImageAcks.Count,
            Surface.Ready.Count+Mac.Ready.Count+Surface.Receipts.Count+Mac.Receipts.Count+Surface.Probes.Count+Mac.Probes.Count);
        if(recovery is not {} r||r.Finished)return;
        var ch=r.Channel;
        r.ReportExpiredWheels(false);
        FlightRecorder.Note(FlightId.Broker,ch[RecoveryField.Broker],ch[RecoveryField.Coordinator],(long)ch.Stop,ch[RecoveryField.PhysicalHeld]);
        FlightRecorder.Note(FlightId.Input,ch[RecoveryField.MotionCount],ch[RecoveryField.WheelCount],ch[RecoveryField.PhysicalHead]-ch[RecoveryField.PhysicalTail],ch[RecoveryField.StaleFrames]);
        FlightRecorder.Note(FlightId.InputTiming,ch[RecoveryField.HookMaxTicks],ch[RecoveryField.HookStarted],ch[RecoveryField.FrameAge],ch[RecoveryField.HookTid]);
        FlightRecorder.Note(FlightId.Worker,3,ch[RecoveryField.BrokerPid],ch[RecoveryField.BrokerCreated]);
        FlightRecorder.Note(FlightId.Worker,4,ch[RecoveryField.CoordPid],ch[RecoveryField.CoordCreated]);
    }
}
