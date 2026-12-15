using System.Net;
using DeskBridge.Core;
namespace DeskBridge;

internal sealed partial class HostEngine
{
    private Task<PoolStore>? files;
    private bool closingFiles;
    private PoolView? fileWindow;
    // Called on the Host UI thread. Share an outstanding or successful open.
    // A later owner action may retry a failed open through every original lock check.
    private Task<PoolStore> Files(){
        if(files==null || files.IsFaulted || files.IsCanceled)
            files=Task.Run(()=>new PoolStore(Path.Combine(os.VaultRoot??Settings.Folder,"shared-files-v1")));
        return files;
    }
    internal async Task OpenFiles(){
        var store=await Files();if(disposed||closingFiles)return;
        if(fileWindow is {IsDisposed:false}){fileWindow.Activate();return;}
        var session=Guid.NewGuid();
        Task<(PoolReply,byte[]?)> Call(PoolRequest q,byte[]? b,CancellationToken ct)=>Task.Run(()=>store.Execute(session,q,b,true,ct,()=>!Volatile.Read(ref closingFiles)),ct);
        var form=fileWindow=new PoolView(Call);
        FileControls(form);
        form.HostControls();form.FormClosed+=(_,_)=>_=Task.Run(()=>store.End(session));form.Show(view);
    }
    private async Task PrepareFilesExit(){
        if(files==null){
            string root=Path.Combine(os.VaultRoot??Settings.Folder,"shared-files-v1");
            if(!await Task.Run(()=>File.Exists(Path.Combine(root,"pool.db"))))return;
        }
        Volatile.Write(ref closingFiles,true);
        try{var store=await Files();await Task.Run(store.OrderlyExit);}
        catch{Volatile.Write(ref closingFiles,false);throw;}
    }
    private static void RevokeFiles(HostSession s, GrantReason reason){
        s.FileGrant?.EndAuthority(reason);
        Interlocked.Increment(ref s.FilesEpoch);if(s.FileGrant==null)return;
        s.FileGrant.Dispose();s.FileGrant=null;if(s.Connection?.Connected==true&&s.FilesCapable)s.Send(new(){Kind="pool-offer"});
    }
}
internal sealed partial class Controller
{
    private (IPAddress Address,int Port,string Code,CancellationTokenSource Life)? fileOffer;
    private PoolView? remoteFilesWindow;private bool fileOpening;
    private void DropFiles(){if(fileOffer is {} f)_=f.Life.CancelAsync();fileOffer=null;remoteFilesWindow?.Close();remoteFilesWindow=null;}
    internal async Task OpenFiles(){
        if(hostEngine!=null){await hostEngine.OpenFiles();return;}
        if(fileOffer is not {} f||peer?.Connected!=true||paused||suspended)throw new IOException("Ask the Host to allow this active desktop session.");
        if(remoteFilesWindow is {IsDisposed:false}){remoteFilesWindow.Activate();return;}if(fileOpening)return;fileOpening=true;PoolRemote remote;
        try{remote=await PoolRemote.Open(f.Address,f.Port,f.Code,f.Life.Token,f.Life.Token);}finally{fileOpening=false;}
        if(f.Life.IsCancellationRequested||view.IsDisposed){remote.Dispose();return;}
        var form=remoteFilesWindow=new PoolView(remote.Call);form.FormClosed+=(_,_)=>remote.Dispose();form.Show(view);
    }
}
