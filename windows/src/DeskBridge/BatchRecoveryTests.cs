using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    internal static int RunBatchRecovery(string directory,string phase)
    {
        ApplicationConfiguration.Initialize();
        Directory.CreateDirectory(directory);
        using var host=new Node("Host",Path.Combine(directory,"host"),false);
        using var surface=new Node("Client",Path.Combine(directory,"surface"),false);
        SetUpHost(host);
        surface.Config.Host="127.0.0.1";
        surface.Config.Port=host.Config.Port;
        surface.Config.PairingCode=host.Config.PairingCode;
        var hub=host.Controller.HostForTest;
        host.Controller.Connect();
        surface.Controller.Connect();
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
            int first=host.Scene+1,before=surface.Pastes.Count;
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
            PumpUntil(()=>surface.Pastes.Count>=before+2&&hub.Snapshot.Batch?.Issued>=2);
        }
        void CheckOrder(int first,int before,int count)
        {
            var actual=surface.Pastes.Skip(before).Select(e=>e.Image?.Pixels[0]).ToArray();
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
            surface.FixtureBatchDelay=(ms,ct)=>surface.Pastes.Count>=before+2
                ?Task.Delay(Timeout.Infinite,ct):Task.Delay(ms,ct);
            try {
                AwaitPrefix(before);
                Require(hub.SendInput(DeviceSlots.Surface,new(){Kind="release"}),"Failed to exercise the route-exit path");
                PumpUntil(()=>!hub.Busy&&!surface.Controller.CollectionBusy);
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
                var intended=surface.FixtureFocus;
                try {
                    surface.FixtureFocus=new(201,202,2);
                    PumpUntil(()=>!hub.Busy);
                    CheckOrder(first,before,2);
                    Require(hub.Snapshot.Batch?.Detail.Contains("focus",StringComparison.OrdinalIgnoreCase)==true,"Missing focus interruption reason");
                } finally{surface.FixtureFocus=intended;}
                Resume();
                Completed(first,before);
            });
            Test("Explicit cancellation stops delivery and keeps the pending collection",()=>{
                var (first,before)=Start();
                // Hold the receiver between commands so this checks cancel
                // semantics even if the fixture UI is briefly descheduled.
                surface.FixtureBatchDelay=(ms,ct)=>surface.Pastes.Count>=before+2
                    ?Task.Delay(Timeout.Infinite,ct):Task.Delay(ms,ct);
                try {
                    AwaitPrefix(before);
                    hub.CancelBatch("Cancelled by user");
                    PumpUntil(()=>!hub.Busy&&!surface.Controller.CollectionBusy);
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
                surface.Controller.Disconnect();
                PumpUntil(()=>!hub.Busy&&!hub.Surface.Available);
                CheckOrder(first,before,2);
                Require(hub.Slots==8,"Disconnect cleared the collection");
                surface.Controller.Connect();
                PumpUntil(()=>hub.Surface.Available);
                Resume();
                Completed(first,before);
            });
            Test("A paste used to check a still-active receipt never dispatches another command",()=>{
                var (first,before)=Start();
                var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                surface.FixtureBatchDelay=(ms,ct)=>surface.Pastes.Count>=before+2?release.Task:Task.Delay(ms,ct);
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
                surface.FailNextPaste=true;
                PumpUntil(()=>!hub.Busy);
                Require(hub.Snapshot.Batch is {Issued:2,Prepared:3},"Expected an ambiguous third command");
                PrepareResume();
                Require(hub.DebugState.Contains("One paste may have been issued",StringComparison.Ordinal),"Missing manual retry guidance");
                hub.Shortcut(ShortcutAction.Paste);
                PumpUntil(()=>!hub.Busy&&hub.DebugState.Contains("partially issued",StringComparison.Ordinal));
                CheckOrder(first,before,2);
                Require(hub.Slots==8&&hub.Snapshot.Batch?.Prepared==3,"Ambiguous journal was cleared or replayed");
                hub.Retry(hub.Snapshot.Entries[2].Id);
                hub.Shortcut(ShortcutAction.Paste);
                Completed(first,before);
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
