using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    internal static int RunLayoutView(string output)
    {
        ApplicationConfiguration.Initialize();
        Directory.CreateDirectory(output);
        var results=new List<object>();
        int passed=0,failed=0;
        void Test(string name,Action action)
        {
            try{action();passed++;results.Add(new{Name=name,Passed=true});}
            catch(Exception e){failed++;results.Add(new{Name=name,Passed=false,Error=e.ToString()});}
        }
        static void Require(bool predicate,string detail)
        {
            if(!predicate)throw new InvalidOperationException(detail);
        }

        var desktop=new DisplayInfo("desktop-main","Windows · Main",new(0,0,2560,1440),144,144,true);
        var portrait=new DisplayInfo("desktop-portrait","Windows · Portrait",new(2560,0,1080,1920),120,120,false);
        var tablet=new DisplayInfo("surface","Surface · Landscape",new(0,0,2880,1920),192,192,true);
        var apple=new DisplayInfo("mac","Mac · Main",new(0,0,1512,982),96,96,true);

        foreach(bool multi in new[]{false,true})
        {
            string root=Path.Combine(output,multi?"mixed":"single");
            try {
                List<DisplayInfo> locals=multi?[desktop,portrait]:[desktop];
                var settings=new Settings {
                    TopologySignature=Controller.Signature(locals),
                    Placements=multi?[new(desktop.Id,desktop.Bounds),new(portrait.Id,new(2560,-120,1080,1920))]:[new(desktop.Id,desktop.Bounds)],
                    RemoteMap=new(-2160,180,2160,1440),
                    MacMap=new(120,-1473,2268,1473)
                };
                using var host=new Node("Host",Path.Combine(root,"host"),false,configured:settings,fixtureDisplays:locals);
                using var surface=new Node("Client",Path.Combine(root,"surface"),false,fixtureDisplays:[tablet]);
                using var mac=new Node("Client",Path.Combine(root,"mac"),false,DeviceSlots.Mac,fixtureDisplays:[apple]);
                SetUpHost(host);
                surface.Config.Host=mac.Config.Host="127.0.0.1";
                surface.Config.Port=settings.Port;
                mac.Config.Port=settings.MacPort;
                surface.Config.PairingCode=settings.PairingCode;
                mac.Config.PairingCode=settings.MacPairingCode;
                var hub=host.Controller.HostForTest;
                var panel=surface.View.Arrangement;
                host.Controller.Connect();
                surface.Controller.Connect();
                if(multi)mac.Controller.Connect();

                void Match()
                {
                    PumpUntil(()=>panel.ReceivedLayout()?.SequenceEqual(host.View.Arrangement.DescribeLayout())==true);
                    Require(!panel.Editable,"Client map can be edited");
                }
                Test(multi?"Mixed-DPI portrait Host, Surface left and Mac above share exact saved geometry":"One Host display matches; absent Mac has no invented rectangle",()=>{
                    PumpUntil(()=>hub.Surface.Available&&(!multi||hub.Mac.Available));
                    Match();
                    var rows=panel.ReceivedLayout()!;
                    Require(rows.Count(item=>item.Device==DeviceSlots.Desktop)==(multi?2:1),"Host numbering differs");
                    var left=rows.Single(item=>item.Device==DeviceSlots.Surface);
                    Require(left.Map.Right==0&&left.Map.Y==180&&left.Display.DpiX==192,"Surface placement or DPI differs");
                    if(multi)
                    {
                        var tall=rows[1];
                        var top=rows.Single(item=>item.Device==DeviceSlots.Mac);
                        Require(tall.Display==portrait&&tall.Map==new Box(2560,-120,1080,1920),"Portrait placement or identity differs");
                        Require(top.Map.Bottom==0&&top.Map.X==120&&top.Available,"Mac placement or availability differs");
                        Require(!hub.Mac.LayoutCapable,"Mac surrogate negotiated Windows-only view");
                    }
                    else Require(rows.All(item=>item.Device!=DeviceSlots.Mac),"No-evidence Mac placeholder leaked onto the wire");
                });
                if(!multi)continue;

                Test("Unapplied edits stay local; Apply updates the connected Client and leaves its settings alone",()=>{
                    var original=panel.ReceivedLayout()!.ToArray();
                    var placements=host.View.Arrangement.Placements;
                    placements[1]=placements[1] with {Map=placements[1].Map with {Y=160}};
                    surface.Controller.SetPaused(true);
                    PumpUntil(()=>panel.ReceivedLayout()?.Any(row=>row.Device==DeviceSlots.Surface&&!row.Available)==true);
                    Require(panel.ReceivedLayout()!.SequenceEqual(original.Select(row=>row.Device==DeviceSlots.Surface
                        ?row with {Available=false}:row)),"Unapplied draft was sent");
                    surface.Controller.SetPaused(false);
                    PumpUntil(()=>hub.Surface.Available);
                    hub.ApplyLayout(false);
                    settings.SaveTo(Path.Combine(root,"host"));
                    Match();
                    Require(Settings.LoadFrom(Path.Combine(root,"host")).Placements[1].Map.Y==160,"Applied position was not persisted");
                    Require(surface.Config.Placements.Count==0&&surface.Config.MacMap is null,"Client saved Host data locally");
                });

                Test("Malformed presentation is ignored without ending the session",()=>{
                    var expected=panel.ReceivedLayout()!.ToArray();
                    LayoutDisplay[] duplicate=[expected[0],expected[0]];
                    Require(!LayoutView.Valid(duplicate),"Duplicate display identity was accepted");
                    Require(hub.Surface.Send(new(){Kind="layout-view",LayoutVersion=LayoutView.Version,
                        LayoutDisplays=duplicate}),"Could not send test frame");
                    var before=panel.ReceivedLayout();
                    hub.ApplyLayout(false);
                    PumpUntil(()=>!ReferenceEquals(before,panel.ReceivedLayout()));
                    Require(panel.ReceivedLayout()!.SequenceEqual(expected)&&surface.Controller.Connected,"Malformed data changed the map or disconnected");
                });

                Test("Mac disconnect retains its known placement and marks it unavailable",()=>{
                    var before=panel.ReceivedLayout()!.Single(item=>item.Device==DeviceSlots.Mac);
                    mac.Controller.Disconnect();
                    PumpUntil(()=>panel.ReceivedLayout()?.Any(item=>item.Device==DeviceSlots.Mac&&!item.Available)==true);
                    Require(panel.ReceivedLayout()!.Single(item=>item.Device==DeviceSlots.Mac)==before with {Available=false},"Unavailable Mac geometry shifted");
                    mac.Controller.Connect();
                    PumpUntil(()=>panel.ReceivedLayout()?.Any(item=>item.Device==DeviceSlots.Mac&&item.Available)==true);
                    Match();
                });

                Test("Surface disconnect clears the view and reconnect receives the latest applied geometry",()=>{
                    surface.Controller.Disconnect();
                    PumpUntil(()=>!hub.Surface.Available);
                    Require(panel.ReceivedLayout() is null,"Disconnected Client retained its previous map");
                    var placements=host.View.Arrangement.Placements;
                    placements[1]=placements[1] with {Map=placements[1].Map with {Y=-120}};
                    hub.ApplyLayout(false);
                    surface.Controller.Connect();
                    Match();
                    Require(panel.ReceivedLayout()![1].Map.Y==-120,"Reconnect restored stale coordinates");
                });

                Test("Capture actual Host and Client controls with identical authenticated layout data",()=>{
                    Match();
                    Capture(host.View,Path.Combine(output,"host.png"));
                    Capture(surface.View,Path.Combine(output,"client.png"));
                });
            } catch(Exception e){failed++;results.Add(new{Name="Loopback fixture setup",Passed=false,Error=e.ToString()});}
        }

        File.WriteAllText(Path.Combine(output,"layout.json"),JsonSerializer.Serialize(new{Passed=passed,Failed=failed,Results=results},
            new JsonSerializerOptions{WriteIndented=true}));
        return failed==0?0:1;
    }

    private static void Capture(SettingsForm form,string filename)
    {
        var panel=(Panel)form.Controls[0];
        form.Controls.Remove(panel);
        try {
            panel.Dock=DockStyle.None;panel.Size=new Size(920,760);
            panel.CreateControl();
            SettingsForm.FitContent((FlowLayoutPanel)panel.Controls[0]);
            panel.PerformLayout();
            using var image=new Bitmap(panel.Width,panel.Height);
            panel.DrawToBitmap(image,new Rectangle(Point.Empty,panel.Size));
            image.Save(filename);
        } finally {
            panel.Dock=DockStyle.Fill;
            form.Controls.Add(panel);
        }
    }
}
