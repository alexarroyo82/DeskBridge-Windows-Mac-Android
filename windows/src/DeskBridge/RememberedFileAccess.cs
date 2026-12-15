using DeskBridge.Core;
namespace DeskBridge;

internal sealed partial class HostEngine
{
    private enum FileChoice { Once, Always, Restore, ResumeOnce }
    private readonly long[] fileRequests=new long[4];
    private bool consentWriteFailed;

    private HostSession? Desktop(FileDevice d)=>d switch{FileDevice.Surface=>Surface,FileDevice.Mac=>Mac,_=>null};
    private PeerConnection? Peer(FileDevice d)=>Desktop(d)?.Connection??(d==FileDevice.Android?mobile?.Connection:null);
    private PoolGrant? Grant(FileDevice d)=>Desktop(d)?.FileGrant??(d==FileDevice.Android?mobile?.FileGrant:null);
    private bool Eligible(FileDevice d)=>!disposed&&!closingFiles&&!Paused&&SharingLease()&&os.Interactive()&&
        (Desktop(d) is {} desktop?desktop.Available&&desktop.FilesCapable:
         mobile is {Ready:true,Retired:false,Parked:false,FilesCapable:true} phone&&phone.Connection.Connected);

    private void RetireDeviceFiles(FileDevice d,GrantReason reason){
        fileRequests[(int)d]++;
        if(Desktop(d) is {} desktop)RevokeFiles(desktop,reason);else RevokeMobileGrant(reason);
    }
    private void SaveConsent(){
        // Keep test writes in the fixture profile. Normal settings use current-user DPAPI.
        if(os.NativeInput)settings.Save();
        else if(os.PersistPeerLayout is {} persist)persist(settings);
        else throw new IOException("No isolated profile writer.");
        consentWriteFailed=false;
    }
    private void ForgetFiles(FileDevice d){
        RetireDeviceFiles(d,GrantReason.Owner);
        bool changed=settings.RememberedFiles.Get(d)!="";
        settings.RememberedFiles=settings.RememberedFiles.With(d,"");
        if(changed||consentWriteFailed){
            try{SaveConsent();}catch{consentWriteFailed=true;throw new IOException("Access stopped. Saving revocation failed. Retry Revoke before quitting the Host.");}
        }
    }
    private void RestoreAllFiles(){foreach(var d in Enum.GetValues<FileDevice>())RestoreFiles(d);}
    private void RestoreFiles(FileDevice d){
        if(Peer(d) is not {} p||settings.RememberedFiles.Get(d)!=p.AuthenticatedCredentialId||Grant(d)!=null)return;
        _=IssueFiles(d,FileChoice.Restore);
    }
    private Task IssueFiles(FileDevice d,FileChoice choice,Form? owner=null){
        // Entry points are Host UI events. Give their asynchronous continuations
        // the same owner even when the caller has no ambient WinForms context.
        var previous=SynchronizationContext.Current;
        try{
            SynchronizationContext.SetSynchronizationContext(uiContext);
            return IssueFilesOnOwner(d,choice,owner);
        }finally{SynchronizationContext.SetSynchronizationContext(previous);}
    }
    private async Task IssueFilesOnOwner(FileDevice d,FileChoice choice,Form? owner){
        var desktop=Desktop(d);var phone=d==FileDevice.Android?mobile:null;var peer=Peer(d);
        if(peer==null||!Eligible(d)||!settings.MatchesCredential(d,peer.AuthenticatedCredentialId))return;
        string credential=settings.PairingFor(d),id=peer.AuthenticatedCredentialId;
        long Epoch()=>desktop!=null?Interlocked.Read(ref desktop.FilesEpoch):Interlocked.Read(ref phone!.FilesEpoch);
        long revision=settings.CredentialRevision(d),epoch=Epoch(),request=++fileRequests[(int)d];
        bool Live()=>Epoch()==epoch&&peer.Connected&&SharingLease()&&settings.CredentialRevision(d)==revision&&settings.PairingFor(d)==credential&&(phone==null||!phone.Retired&&!phone.Parked);
        bool Current()=>Live()&&fileRequests[(int)d]==request&&Peer(d)==peer&&Eligible(d)&&
            (choice!=FileChoice.Restore||settings.RememberedFiles.Get(d)==id);
        PoolGrant? fresh=null;
        try{
            var store=await Files();
            if(!Current())return;
            var factory=!os.NativeInput&&os.ListenAddress.Equals(System.Net.IPAddress.Loopback)&&Environment.GetEnvironmentVariable("DESKBRIDGE_FIXTURE_ONLY")=="1"?FileFixture:null;
            var boundary=factory==null?await Task.Run(()=>PoolBoundary.Inspect(peer.LocalAddress,peer.RemoteAddress)):null;
            if(!Current()||owner?.IsDisposed==true)return;
            if(owner!=null){
                string mode=choice==FileChoice.Always?"Remember approval for this pairing across reconnects and restarts?":"Allow access for this session?";
                if(MessageBox.Show(owner,$"{mode}\n\n{d} can read, upload, delete and clear the pool. Confirm the peer is on your direct LAN without proxy or port forwarding.\n{boundary?.Adapter}  {peer.LocalAddress} → {peer.RemoteAddress}","Shared Files",MessageBoxButtons.YesNo)!=DialogResult.Yes||!Current())return;
            }
            // An owner may promote an existing one-time grant without interrupting a transfer.
            if(Grant(d)==null){
                var identity=new GrantIdentity((int)d,peer.DiagnosticId,epoch);
                fresh=await Task.Run(()=>factory!=null?factory(store,Live,identity):new PoolGrant(boundary!,settings.Certificate,store,Live,identity));
                if(!Current()||owner?.IsDisposed==true)return;
            }
            if(choice==FileChoice.Always&&settings.RememberedFiles.Get(d)!=id){
                var before=settings.RememberedFiles;
                settings.RememberedFiles=before.With(d,id);
                try{SaveConsent();}catch{settings.RememberedFiles=before;throw;}
            }
            if(fresh==null)return;
            if(!Current())return;
            var grant=fresh;
            if(desktop!=null)desktop.FileGrant=grant;else Interlocked.Exchange(ref phone!.FileGrant,grant);
            fresh=null;
            if(!Live()||!(desktop!=null?desktop.Send(new(){Kind="pool-offer",Text=grant.Code,Code=grant.Port}):
                phone!.Send(new(){Kind="mobile-pool-offer",Text=grant.Code,Code=grant.Port}))){
                if(ReferenceEquals(Grant(d),grant))RetireDeviceFiles(d,GrantReason.OfferFailed);
                grant.Dispose(GrantReason.OfferFailed);return;
            }
            await grant.Completion;
            if(ReferenceEquals(Grant(d),grant))RetireDeviceFiles(d,GrantReason.ListenerEnded);
        }catch(Exception e){
            FileIssueError(d,e);
            if(owner is {IsDisposed:false})MessageBox.Show(owner,"File access could not be approved. Check the current session, protected profile and direct LAN eligibility.");
        }finally{fresh?.Dispose(GrantReason.AdmissionChanged);}
    }
    partial void FileIssueError(FileDevice d,Exception e);
    // Assigned only by the separate test assembly on a synthetic Host.
    internal Func<PoolStore,Func<bool>,GrantIdentity,PoolGrant>? FileFixture {private get;set;}

    private void FileControls(PoolView form){
        foreach(var d in Enum.GetValues<FileDevice>()){
            var button=new Button{AutoSize=true};
            var menu=new ContextMenuStrip();
            var once=menu.Items.Add("Allow Once",null,(_,_)=>_=IssueFiles(d,FileChoice.Once,form));
            var always=menu.Items.Add("Always Allow This Device",null,(_,_)=>_=IssueFiles(d,FileChoice.Always,form));
            void Forget(){try{ForgetFiles(d);}catch(IOException e){MessageBox.Show(form,e.Message);}}
            var revoke=menu.Items.Add("Revoke File Access",null,(_,_)=>Forget());
            void Update(){
                bool remembered=settings.RememberedFiles.Get(d)!="";
                button.Text=$"{d} · {(remembered?"remembered":Grant(d)!=null?"allowed once":"file access")} ▾";
                once.Enabled=!remembered&&Grant(d)==null&&Peer(d)?.Connected==true;
                always.Enabled=!remembered&&Peer(d)?.Connected==true;
                revoke.Enabled=remembered||Grant(d)!=null||consentWriteFailed||Peer(d)!=null;
            }
            var timer=new System.Windows.Forms.Timer{Interval=750};timer.Tick+=(_,_)=>Update();
            form.FormClosed+=(_,_)=>{timer.Dispose();menu.Dispose();};
            button.Click+=(_,_)=>{Update();menu.Show(button,0,button.Height);};
            form.Tools.Controls.Add(button);Update();timer.Start();
        }
        var all=new Button{Text="Revoke all file access",AutoSize=true};
        all.Click+=(_,_)=>{
            if(MessageBox.Show(form,"Remove all remembered file approvals and end active file access?","Shared Files",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
            foreach(var d in Enum.GetValues<FileDevice>())RetireDeviceFiles(d,GrantReason.Owner);
            settings.RememberedFiles=new();
            try{SaveConsent();}catch{consentWriteFailed=true;MessageBox.Show(form,"Access stopped. Saving revocation failed. Retry before quitting the Host.");}
        };
        form.Tools.Controls.Add(all);
    }
}
