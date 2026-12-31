using DeskBridge.Core;
using System.Text.Json;
using System.Runtime.InteropServices;
namespace DeskBridge;
internal sealed partial class SettingsForm
{
    [DllImport("user32.dll")] static extern nint SendMessageW(nint hwnd,int message,nint wp,nint lp);
    internal static int TestEndpoint(string output)
    {
        ApplicationConfiguration.Initialize();
        var results=new List<string>();
        void Verify(bool ok,string label){
            if(!ok)throw new InvalidOperationException(label);
            results.Add(label);
        }
        try{
            string root=Path.GetDirectoryName(output)!;
            string folder=Path.Combine(root,"profile");
            string code=Pairing.Create(new string('A',64));
            var s=new Settings{TestFolder=folder,Mode="Client",Host="desktop",Port=24871,PairingCode=code};
            s.Save();
            Settings Reload()=>Settings.LoadFrom(folder);
            using var form=new SettingsForm(s,true);
            bool confirm=false;int prompts=0;
            form.fixtureConfirm=_=>{prompts++;return confirm;};
            form.Show();Application.DoEvents();
            form.address.Focus();Application.DoEvents();
            void Wheel(Control c)=>SendMessageW(c.Handle,0x020A,120<<16,0);
            Wheel(form.port);Wheel(form.mode);Application.DoEvents();
            Verify(form.port.Text=="24871"&&(string?)form.mode.SelectedItem=="Client","unfocused wheel and mode wheel");
            form.port.Focus();Wheel(form.port);Application.DoEvents();
            Verify(form.port.Text=="24871"&&Reload().Port==24871,"focused wheel");
            form.connect.PerformClick();Application.DoEvents();
            Verify(Reload().Port==24871&&prompts==0&&Reload().AutoConnect,"Connect unchanged");
            form.port.Text="24874";form.address.Text="other";
            form.connect.PerformClick();Application.DoEvents();
            Verify(prompts==1&&Reload().Port==24871&&form.port.Text=="24871"&&form.address.Text=="desktop","declined edits restored");
            foreach(string bad in new[]{"","0","1023","24872","24873","65536","123456","22x2"}){
                form.port.Text=bad;bool rejected=false;
                try{form.SaveFields();}catch(InvalidOperationException){rejected=true;}
                Verify(rejected&&Reload().Port==24871,"invalid port "+bad);
            }
            form.port.Text="31337";form.address.Text="bad/path";
            bool invalid=false;try{form.SaveFields();}catch(InvalidOperationException){invalid=true;}
            Verify(invalid&&Reload().Host=="desktop","invalid address");
            form.address.Text="desktop.local";confirm=true;
            using(var blocked=File.Open(Path.Combine(folder,"settings.dpapi.tmp"),FileMode.Create,FileAccess.ReadWrite,FileShare.None)){
                bool failed=false;try{form.SaveFields();}catch(IOException){failed=true;}
                Verify(failed&&s.Port==24871&&s.Host=="desktop"&&Reload().Port==24871,"failed write rollback");
            }
            s.Save();Verify(Reload().Port==24871,"later incidental save after failure");
            form.port.Text="31337";form.address.Text="desktop.local";
            Verify(form.SaveFields()&&Reload().Port==31337&&Reload().Host=="desktop.local","confirmed edits");
            form.mode.SelectedItem="Host";
            Verify(form.port.Text=="24871"&&form.pairing.Text.Length==0&&!form.generate.Enabled,"no inherited Client endpoint or credential");
            form.port.Text="31438";
            Verify(form.SaveFields()&&Reload().Port==31438&&Reload().OtherConnection?.Port==31337,"Host listener separate");
            string hostCode=s.PairingCode;
            form.mode.SelectedItem="Client";
            Verify(form.port.Text=="31337"&&form.address.Text=="desktop.local"&&form.pairing.Text==code&&form.automatic.Checked,"Client restored");
            Verify(form.SaveFields()&&Reload().ForRole("Host").Pairing==hostCode&&Reload().PairingCode==code,"both credentials survive reload");
            form.mode.SelectedItem="Host";form.port.Text="33114";form.mode.SelectedItem="Client";
            Verify(form.port.Text=="31337"&&Reload().ForRole("Host").Port==31438,"discard unsaved draft across roles");
            var missing=Settings.Parse("{\"Mode\":\"Client\",\"Host\":\"sample\",\"AutoConnect\":true}"u8.ToArray());
            Verify(missing.Port==0&&!missing.AutoConnect,"missing port no default");
            Verify(Settings.Parse("{\"Mode\":\"Client\",\"Host\":\"sample\",\"Port\":32123}"u8.ToArray()).Port==32123,"legacy custom port");
            bool unreadable=false;
            using(var held=File.Open(Path.Combine(folder,"settings.dpapi"),FileMode.Open,FileAccess.Read,FileShare.None)){
                try{Reload();}catch(IOException){unreadable=true;}
            }
            Verify(unreadable&&Reload().Port==31337,"unreadable profile no fallback");
            ClipboardPipelineTests.TestEndpointSessions(root,Verify);
            File.WriteAllText(output,JsonSerializer.Serialize(new{results}));
            return 0;
        }catch(Exception ex){
            File.WriteAllText(output,JsonSerializer.Serialize(new{results,error=ex.ToString()}));return 1;
        }
    }
}
internal static partial class ClipboardPipelineTests
{
    internal static bool PrivateEndpointDesktop()=>WindowFixtureDesktop();
    internal static void TestEndpointSessions(string root,Action<bool,string> verify)
    {
        var h=new Settings{Mode="Host",TestFolder=root+"/listener"};SetUpHost(h);h.Save();
        var c=new Settings{Mode="Client",Host="127.0.0.1",Port=h.Port,PairingCode=h.PairingCode,TestFolder=root+"/receiver"};c.Save();
        bool Stable()=>Settings.LoadFrom(c.TestFolder!) is {Host:"127.0.0.1"} now&&now.Port==h.Port&&now.PairingCode==h.PairingCode;
        Settings Read(string path){var settings=Settings.LoadFrom(path);settings.TestFolder=path;return settings;}
        for(int i=0;i<2;i++){
            using var host=new Node("Host",root+"/h",false,configured:Read(h.TestFolder));
            using var client=new Node("Client",root+"/c",false,configured:Read(c.TestFolder));
            var hub=host.Controller.HostForTest;
            if(i==0){
                client.Controller.Connect();PumpFor(700);
                verify(!hub.Surface.Available&&Stable(),"unavailable listener preserves endpoint");
            }
            host.Controller.Connect();if(i!=0)client.Controller.Connect();
            PumpUntil(()=>hub.Surface.Available);
            var peer=hub.Surface.Connection;
            verify(Stable()&&peer!.Connected,"authenticated after "+(i==0?"listener startup":"both controllers restarted"));
            if(i==1){
                PumpFor(60000);
                verify(ReferenceEquals(peer,hub.Surface.Connection)&&hub.Surface.Available&&Stable(),"60 seconds idle on same peer");
            }
            client.Controller.SessionChanged(7);PumpFor(100);client.Controller.SessionChanged(8);
            PumpUntil(()=>hub.Surface.Available);
            verify(Stable(),"suspend and resume notifications");
            host.Controller.Disconnect();
            PumpUntil(()=>!hub.Surface.Available&&!peer!.Connected);
            PumpFor(300);host.Controller.Connect();
            PumpUntil(()=>hub.Surface.Available);
            verify(!ReferenceEquals(peer,hub.Surface.Connection)&&Stable(),"fresh authenticated peer after Host restart");
            client.Copy(new(Text:"endpoint sample "+i));
            PumpUntil(()=>host.Cell.Content.Text=="endpoint sample "+i);
            verify(Stable(),"clipboard delivered by new peer");
            client.Controller.Disconnect();PumpUntil(()=>!hub.Surface.Available);
            if(i==1){
                var bad=Read(c.TestFolder);
                bad.PairingCode=Pairing.Create(new string('F',64));
                using var rejected=new Node("Client",root+"/reject",false,configured:bad);
                rejected.Controller.Connect();PumpUntil(()=>!rejected.Controller.Started);
                verify(!hub.Surface.Available&&Stable(),"wrong Host identity rejected without fallback");
            }
            host.Controller.Disconnect();PumpFor(200);
        }
    }
}
