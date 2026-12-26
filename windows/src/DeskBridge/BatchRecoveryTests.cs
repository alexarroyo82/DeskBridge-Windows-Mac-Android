using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    private sealed class UiTestPeer : IDisposable {
        internal readonly Node Device;
        readonly ManualResetEventSlim done=new();
        readonly Thread? thread;
        internal UiTestPeer(string root,string slot,bool independent){
            Node create()=>new Node("Client",Path.Combine(root,slot),false,slot);
            if(!independent){Device=create();return;}
            var ready=new TaskCompletionSource<Node>(TaskCreationOptions.RunContinuationsAsynchronously);
            thread=new Thread(()=>{
                try{
                    using var node=create();
                    ready.SetResult(node);
                    while(!done.IsSet){Application.DoEvents();Thread.Sleep(1);}
                }catch(Exception e){ready.TrySetException(e);Console.WriteLine("UI failure "+e.GetType().Name);}
            }){IsBackground=true};
            thread.SetApartmentState(ApartmentState.STA);thread.Start();Device=Pump(ready.Task);
        }
        internal void Post(Action a)=>Device.View.BeginInvoke(a);
        public void Dispose(){
            if(thread==null)Device.Dispose();
            else{done.Set();Expect(thread.Join(6000),"Client UI did not finish");}
            done.Dispose();
        }
    }

    private static void PeerAction(Node n, Action a){
        if(!n.View.InvokeRequired){a();return;}
        var sent=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        n.View.BeginInvoke(()=>{try {a();sent.SetResult(true);}catch(Exception ex){sent.SetException(ex);}});
        Pump(sent.Task);
    }
    private static void PeerCopy(Node n,ClipboardContent p)=>PeerAction(n,()=>n.Copy(p));
    private static T PeerRead<T>(Node n,Func<T> read)=>n.View.InvokeRequired?n.View.Invoke(read):read();
    private static List<ClipboardContent> PeerPastes(Node n)=>PeerRead(n,()=>n.Pastes.ToList());

    internal static int RunBatchRecovery(string directory,string phase)
    {
        ApplicationConfiguration.Initialize();
        Directory.CreateDirectory(directory);
        using var host=new Node("Host",Path.Combine(directory,"host"),false);
        using var remoteUi=new UiTestPeer(directory,DeviceSlots.Surface,true);
        var surface=remoteUi.Device;
        PeerAction(surface,()=>surface.FixtureBatchDelay=null);
        SetUpHost(host);
        surface.Config.Host="127.0.0.1";
        surface.Config.Port=host.Config.Port;
        surface.Config.PairingCode=host.Config.PairingCode;
        var hub=host.Controller.HostForTest;
        debug=()=>hub.DebugState;
        var maintenance=(System.Windows.Forms.Timer)typeof(HostEngine).GetField("timer",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(hub)!;
        maintenance.Start();
        host.Controller.Connect();
        PeerAction(surface,()=>surface.Controller.Connect());
        PumpUntil(()=>hub.Surface.Available);
        var results=new List<object>();
        int passed=0,failed=0;
        void Require(bool value,string text)
        {
            if(!value)throw new InvalidOperationException(text+" · "+hub.DebugState);
        }
        void Test(string name,Action action)
        {
            try {action();passed++;results.Add(new{Name=name,Passed=true});Console.WriteLine("PASS "+name);}
            catch(Exception e){failed++;results.Add(new{Name=name,Passed=false,Error=e.ToString()});Console.WriteLine("FAIL "+name+": "+e.Message);}
        }
        (int First,int Before) Start()
        {
            PumpUntil(()=>!hub.Busy);
            hub.Clear();
            int first=host.Scene+1,before=PeerPastes(surface).Count;
            for(int i=1;i<=8;i++){
                hub.Shortcut(ShortcutAction.CaptureScreen,DeviceSlots.Desktop);
                int count=i;
                PumpUntil(()=>hub.Count==count);
            }
            hub.SelectForTest(DeviceSlots.Surface);
            hub.Shortcut(ShortcutAction.Paste);
            return (first,before);
        }
        void AwaitPrefix(int before)
        {
            PumpUntil(()=>PeerPastes(surface).Count>=before+2&&hub.Snapshot.Batch?.Issued>=2);
        }
        void CheckOrder(int first,int before,int count)
        {
            var actual=PeerPastes(surface).Skip(before).Select(e=>e.Image?.Pixels[0]).ToArray();
            Require(actual.SequenceEqual(Enumerable.Range(first,count).Select(i=>(byte?)i)),"Unexpected dispatch count, duplication or FIFO order");
        }
        void Completed(int first,int before)
        {
            PumpUntil(()=>!hub.Busy&&hub.Slots==0,22000);
            CheckOrder(first,before,8);
            Require(hub.Snapshot.Recovery?.Entries.Count==8,"Expected recoverable completed batch");
        }
        void Resume()
        {
            PrepareResume();
            Require(hub.Snapshot.Batch is {ReceiptConfirmed:true}&&hub.Snapshot.UseScreenshots,
                "Prepare resume did not verify the previous operation");
            hub.SelectForTest(DeviceSlots.Surface);
            hub.Shortcut(ShortcutAction.Paste);
        }
        void PrepareResume()
        {
            var prepare=hub.PrepareBatchResume();
            PumpUntil(()=>prepare.IsCompleted);
            prepare.GetAwaiter().GetResult();
        }

        Test("One middle click reaches Surface despite a slow Waiting display update",()=>{
            hub.Clear();
            hub.SelectForTest(DeviceSlots.Desktop);
            hub.Shortcut(ShortcutAction.CaptureScreen);
            PumpUntil(()=>hub.Count==1&&PeerRead(surface,()=>surface.Controller.CollectionCount)==1);
            hub.SelectForTest(DeviceSlots.Surface);
            PumpUntil(()=>surface.InputLedger.Active);
            var peer=hub.Surface.Connection;
            int before=PeerPastes(surface).Count, delayed=0;
            var label=(Label)typeof(SettingsForm).GetField("batchDetail",
                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(surface.View)!;
            void SlowPresentation(object? sender,EventArgs args){
                if(label.Text.StartsWith("Waiting",StringComparison.Ordinal)&&delayed++==0)
                    Thread.Sleep(350); // Presentation only. The production receive clock keeps running.
            }
            PeerAction(surface,()=>label.TextChanged+=SlowPresentation);
            try{
                using var ring=new RecoveryChannel();
                ring[RecoveryField.Ui]=ring[RecoveryField.Coordinator]=ring[RecoveryField.Broker]=Environment.TickCount64;
                ring[RecoveryField.Route]=3;
                ring[RecoveryField.Features]=PhysicalInputOwner.Enabled|PhysicalInputOwner.ShortcutsEnabled|
                    PhysicalInputOwner.MiddlePaste|PhysicalInputOwner.BatchPaste;
                var owner=new PhysicalInputOwner(ring,true);
                Require(owner.Handle(new(BrokerEvent.Button,3,0,0,BrokerFrame.Down,0,0))&&
                    owner.Handle(new(BrokerEvent.Button,3,0,0,0,0,0)),"Middle click not consumed");
                Require(ring.Read(out var frame)&&frame.Kind==BrokerEvent.Shortcut&&frame.A==(int)ShortcutAction.Paste&&
                    frame.Route==3&&!ring.Read(out _),"Expected one ordered Paste action");
                hub.Shortcut((ShortcutAction)frame.A);
                PumpUntil(()=>delayed>0&&!hub.Busy);
                Require(delayed==1&&PeerPastes(surface).Count==before+1&&hub.Slots==0&&peer==hub.Surface.Connection,
                    "Waiting display prevented single-click paste");
            } finally {PeerAction(surface,()=>label.TextChanged-=SlowPresentation);}
        });
        Test("Crossing after final issued receipt lets Surface finish exact cleanup",()=>{
            hub.Clear();
            hub.SelectForTest(DeviceSlots.Desktop);
            int before=PeerPastes(surface).Count;
            hub.Shortcut(ShortcutAction.CaptureScreen);
            PumpUntil(()=>hub.Count==1);
            hub.SelectForTest(DeviceSlots.Surface);
            host.MousePaste(true);
            PumpUntil(()=>hub.Snapshot.Batch is {State:"Pasting",Issued:1,Prepared:1});
            Require(hub.SendInput(DeviceSlots.Surface,new(){Kind="release"}),"Route release failed");
            PumpUntil(()=>!hub.Busy&&!PeerRead(surface,()=>surface.Controller.CollectionBusy));
            Require(hub.Slots==0&&hub.Snapshot.Recovery?.Entries.Count==1&&PeerPastes(surface).Count==before+1,
                "Crossing discarded terminal receipt or replayed Paste");
            PumpUntil(()=>PeerRead(surface,()=>surface.View.CounterForTest.Captured)==0);
        });

        Test("Leaving local Windows after final dispatch preserves a newer copy and clears only the completed batch",()=>{
            hub.Clear();
            hub.SelectForTest(DeviceSlots.Desktop);
            var before=host.Pastes.Count;
            hub.Shortcut(ShortcutAction.CaptureScreen);
            PumpUntil(()=>hub.Count==1);
            hub.Shortcut(ShortcutAction.Paste);
            PumpUntil(()=>hub.Snapshot.Batch is {State:"Pasting",Issued:1}&&host.Pastes.Count==before+1);
            Require(hub.SendInput(DeviceSlots.Surface,new(){Kind="enter"}),"Route entry failed");
            host.Copy(new(Text:"synthetic newer copy"));
            PumpUntil(()=>!hub.Busy);
            Require(hub.Slots==0&&host.Current().Text=="synthetic newer copy"&&host.Pastes.Count==before+1,
                "Final crossing interrupted local cleanup or overwrote a newer copy");
        });
        Test("Eight images finish while pointer motion stays on the destination",()=>{
            var (first,before)=Start();
            AwaitPrefix(before);
            for(int i=0;i<20;i++)
                Require(hub.SendInput(DeviceSlots.Surface,new(){Kind="move",X=i/20.0,Y=0.5}),"Pointer motion did not traverse the active route");
            Completed(first,before);
        });

        Test("Crossing away leaves an ordered, safely resumable batch",()=>{
            var (first,before)=Start();
            // Exercise exactly two issued commands independent of scheduling
            // time between the recorded prefix and the fixture's route exit.
            surface.FixtureBatchDelay=(ms,ct)=>PeerPastes(surface).Count>=before+2
                ?Task.Delay(Timeout.Infinite,ct):Task.Delay(ms,ct);
            try {
                AwaitPrefix(before);
                Require(hub.SendInput(DeviceSlots.Surface,new(){Kind="release"}),"Failed to exercise the route-exit path");
                PumpUntil(()=>!hub.Busy&&!PeerRead(surface,()=>surface.Controller.CollectionBusy));
            } finally {surface.FixtureBatchDelay=null;}
            CheckOrder(first,before,2);
            Require(hub.Slots==8&&hub.Snapshot.Batch is {Issued:2,State:"Uncertain"},"The route exit did not retain the journals");
            Require(hub.Snapshot.Batch!.Detail.StartsWith("Controlled computer changed",StringComparison.Ordinal),"Missing route-exit reason");
            if(phase=="candidate"){
                CaptureBatchPreview(host.View,Path.Combine(directory,"interrupted.png"));
                host.Copy(new(Text:"Synthetic ordinary clipboard after interruption"));
                PumpUntil(()=>!hub.Snapshot.UseScreenshots);
                Resume();
                Completed(first,before);
            }
        });

        if(phase=="candidate"){
            Test("Focus change stops further dispatch; deliberate resume continues the remaining images",()=>{
                var (first,before)=Start();
                AwaitPrefix(before);
                var intended=PeerRead(surface,()=>surface.FixtureFocus);
                try {
                    PeerAction(surface,()=>surface.FixtureFocus=new(201,202,2));
                    PumpUntil(()=>!hub.Busy);
                    CheckOrder(first,before,2);
                    Require(hub.Snapshot.Batch?.Detail.Contains("focus",StringComparison.OrdinalIgnoreCase)==true,"Missing focus interruption reason");
                } finally{PeerAction(surface,()=>surface.FixtureFocus=intended);}
                Resume();
                Completed(first,before);
            });
            Test("Explicit cancellation stops delivery and keeps the pending collection",()=>{
                var (first,before)=Start();
                // Hold the receiver between commands so this checks cancel
                // semantics even if the fixture UI is briefly descheduled.
                surface.FixtureBatchDelay=(ms,ct)=>PeerPastes(surface).Count>=before+2
                    ?Task.Delay(Timeout.Infinite,ct):Task.Delay(ms,ct);
                try {
                    AwaitPrefix(before);
                    hub.CancelBatch("Cancelled by user");
                    PumpUntil(()=>!hub.Busy&&!PeerRead(surface,()=>surface.Controller.CollectionBusy));
                    CheckOrder(first,before,2);
                    Require(hub.Slots==8,"Cancel cleared the collection");
                    var write=hub.Flush();
                    PumpUntil(()=>write.IsCompletedSuccessfully);
                    var saved=new ScreenshotVault(Path.Combine(directory,"host","collection-host")).Load();
                    Require(saved.Entries.Count==8&&saved.Batch?.Issued==2,"Pending collection or issued count was not persisted");
                } finally {surface.FixtureBatchDelay=null;}
            });
            Test("Reconnect resolves the prior receiver receipt and resumes exactly once",()=>{
                var (first,before)=Start();
                AwaitPrefix(before);
                PeerAction(surface,()=>surface.Controller.Disconnect());
                PumpUntil(()=>!hub.Busy&&!hub.Surface.Available);
                CheckOrder(first,before,2);
                Require(hub.Slots==8,"Disconnect cleared the collection");
                PeerAction(surface,()=>surface.Controller.Connect());
                PumpUntil(()=>hub.Surface.Available);
                Resume();
                Completed(first,before);
            });
            Test("A paste used to check a still-active receipt never dispatches another command",()=>{
                var (first,before)=Start();
                var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                surface.FixtureBatchDelay=(ms,ct)=>PeerPastes(surface).Count>=before+2?release.Task:Task.Delay(ms,ct);
                try {
                    AwaitPrefix(before);
                    hub.SendInput(DeviceSlots.Surface,new(){Kind="release"});
                    PumpUntil(()=>!hub.Busy);
                    var attempt=hub.Snapshot.Batch!.Id;
                    hub.SelectForTest(DeviceSlots.Surface);
                    hub.Shortcut(ShortcutAction.Paste);
                    PumpUntil(()=>hub.Surface.Receipts.ContainsKey(attempt));
                    hub.CancelBatch("Cancelled by user");
                    PumpUntil(()=>!hub.Busy);
                    Require(hub.Snapshot.Batch?.ReceiptConfirmed==false,"Cancelled receipt check changed delivery state");
                    hub.Shortcut(ShortcutAction.Paste);
                    PumpUntil(()=>hub.Surface.Receipts.ContainsKey(attempt));
                    var until=Environment.TickCount64+450;
                    while(Environment.TickCount64<until){Application.DoEvents();Thread.Sleep(2);}
                    Require(hub.Busy&&!hub.Snapshot.Batch!.ReceiptConfirmed,"Receipt checker stopped before the receiver settled");
                    CheckOrder(first,before,2);
                    release.TrySetResult();
                    PumpUntil(()=>!hub.Busy&&hub.Snapshot.Batch?.ReceiptConfirmed==true);
                    Require(hub.Snapshot.Batch!.Id==attempt,"Receipt check unexpectedly created another attempt");
                    CheckOrder(first,before,2);
                } finally {
                    surface.FixtureBatchDelay=null;
                    release.TrySetResult();
                }
                hub.Shortcut(ShortcutAction.Paste);
                Completed(first,before);
            });
            Test("An ambiguous third command is never automatically replayed",()=>{
                var (first,before)=Start();
                AwaitPrefix(before);
                PeerAction(surface,()=>surface.FailNextPaste=true);
                PumpUntil(()=>!hub.Busy);
                Require(hub.Snapshot.Batch is {Issued:2,Prepared:3},"Expected an ambiguous third command");
                PrepareResume();
                Require(hub.DebugState.Contains("One paste may have been issued",StringComparison.Ordinal),"Missing manual retry guidance");
                hub.Shortcut(ShortcutAction.Paste);
                PumpUntil(()=>!hub.Busy&&hub.DebugState.Contains("partially issued",StringComparison.Ordinal));
                CheckOrder(first,before,2);
                Require(hub.Slots==8&&hub.Snapshot.Batch?.Prepared==3,"Ambiguous journal was cleared or replayed");
                var old=hub.Surface.Connection;
                hub.Retry(hub.Snapshot.Entries[2].Id);
                hub.Shortcut(ShortcutAction.Paste);
                Completed(first,before);
                Require(old!=null&&old==hub.Surface.Connection&&old.Connected,"Connection replaced on manual retry");
            });
        }

        File.WriteAllText(Path.Combine(directory,"batch-recovery.json"),JsonSerializer.Serialize(new{Phase=phase,Passed=passed,Failed=failed,Results=results},
            new JsonSerializerOptions{WriteIndented=true}));
        return failed==0?0:1;
    }

    private static void CaptureBatchPreview(SettingsForm form,string filename)
    {
        var panel=(Panel)form.Controls[0];
        form.Controls.Remove(panel);
        try {
            panel.Dock=DockStyle.None;panel.Size=new Size(920,560);
            panel.CreateControl();
            var root=(FlowLayoutPanel)panel.Controls[0];
            SettingsForm.FitContent(root);
            panel.PerformLayout();
            var section=root.Controls.Cast<Control>().Single(c=>c.Controls.Cast<Control>().Any(row=>row is Label&&row.Text=="Screenshot collection"));
            panel.AutoScrollPosition=new Point(0,section.Top+root.Top);
            using var image=new Bitmap(panel.Width,panel.Height);
            panel.DrawToBitmap(image,new Rectangle(Point.Empty,panel.Size));
            image.Save(filename);
        } finally {
            panel.Dock=DockStyle.Fill;
            form.Controls.Add(panel);
        }
    }
}
