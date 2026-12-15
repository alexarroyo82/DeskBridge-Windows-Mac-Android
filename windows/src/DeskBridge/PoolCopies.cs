using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace DeskBridge;

internal static class PoolCopies
{
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,uint share,nint security,uint disposition,uint flags,nint template);
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateDirectoryW(string path,nint security);
    [DllImport("kernel32",SetLastError=true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,byte[] info,uint size);
    // P/Invoke does not apply the extended-path translation used by System.IO.
    // Only translate normal filesystem paths, never accept an OS device namespace.
    static string KernelPath(string path){
        string full=Path.GetFullPath(path);
        if(full.StartsWith(@"\\?\",StringComparison.Ordinal)||full.StartsWith(@"\\.\",StringComparison.Ordinal))
            throw new IOException("Choose a normal filesystem path.");
        if(full.Length<248)return full;
        return full.StartsWith(@"\\",StringComparison.Ordinal)?@"\\?\UNC\"+full[2..]:@"\\?\"+full;
    }
    internal static FileStream LockOwner(string path){
        var h=CreateFileW(KernelPath(path),0x80000000,0,0,4,0x00200000,0);
        if(h.IsInvalid){h.Dispose();throw new IOException("Pool already owned or unavailable.");}
        return new FileStream(h,FileAccess.Read);
    }
    private static void Publish(FileStream file,string target){
        byte[] name=System.Text.Encoding.Unicode.GetBytes(KernelPath(target));
        int lengthOffset=2*IntPtr.Size, nameOffset=lengthOffset+4;
        byte[] info=new byte[nameOffset+name.Length];
        BitConverter.GetBytes(name.Length).CopyTo(info,lengthOffset);name.CopyTo(info,nameOffset);
        if(!SetFileInformationByHandle(file.SafeFileHandle,3,info,(uint)info.Length))
            throw new IOException("Destination exists or the verified download could not be published.");
    }
    internal static void NewDirectory(string path){
        if(!CreateDirectoryW(KernelPath(path),0))throw new IOException("Choose a destination without a conflicting name.");
    }
    // Hold each ancestor against rename/removal while opening or publishing children.
    internal sealed class Pins : IDisposable {
        readonly Stack<SafeFileHandle> handles=new();
        public Pins(string path){
            try{var parents=new Stack<string>();
                for(DirectoryInfo? p=new(Path.GetFullPath(path));p!=null;p=p.Parent)parents.Push(p.FullName);
                foreach(string p in parents){
                    var h=CreateFileW(KernelPath(p),0x80,3,0,3,0x02200000,0);
                    if(h.IsInvalid){h.Dispose();throw new IOException("Cannot safely open this directory.");}
                    handles.Push(h);
                    if((File.GetAttributes(p)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=FileAttributes.Directory)
                        throw new IOException("Linked directories are unsupported.");
                }
            }catch{Dispose();throw;}
        }
        public void Dispose(){while(handles.TryPop(out var h))h.Dispose();}
    }
    internal static FileStream PinCatalog(string path){
        // OPEN_ALWAYS, OPEN_REPARSE_POINT. Keep rename/delete sharing disabled
        // for both the catalog and its persistent rollback journal.
        var handle=CreateFileW(KernelPath(path),0x80000000,3,0,4,0x00200000,0);
        if(handle.IsInvalid){handle.Dispose();throw new IOException("Cannot pin pool storage.");}
        var stream=new FileStream(handle,FileAccess.Read);
        try{PoolStore.RequireRegular(stream);return stream;}catch{stream.Dispose();throw;}
    }
    internal static async Task Upload(string path,long parent,PoolCall rpc,Action<long> progress,CancellationToken ct){
        ct.ThrowIfCancellationRequested();path=Path.GetFullPath(path);
        using var parents=new Pins(Path.GetDirectoryName(path)??throw new IOException("Select a named item."));
        string name=PoolStore.Name(Path.GetFileName(path));
        var attr=File.GetAttributes(path);if(attr.HasFlag(FileAttributes.ReparsePoint))throw new IOException("Linked items are unsupported.");
        if(attr.HasFlag(FileAttributes.Directory)){
            using var pin=new Pins(path);
            var folder=await rpc(new("mkdir",Parent:parent,Name:name),null,ct);
            foreach(string child in Directory.EnumerateFileSystemEntries(path))await Upload(child,folder.Reply.Id,rpc,progress,ct);
            return;
        }
        using var handle=CreateFileW(KernelPath(path),0x80000000,1,0,3,0x00200000,0);
        if(handle.IsInvalid)throw new IOException("Source file is unavailable.");
        using var input=new FileStream(handle,FileAccess.Read);PoolStore.RequireRegular(input);
        long length=input.Length;
        var begin=(await rpc(new("begin",Parent:parent,Name:name,Size:length),null,ct)).Reply;
        long id=begin.Id;
        try{
            int maximum=begin.MaxWrite==PoolStore.MaxWrite?PoolStore.MaxWrite:PoolStore.Chunk;
            var buffer=new byte[(int)Math.Min(maximum,Math.Max(1,length))];long pos=0;using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            int n;
            while((n=await input.ReadAsync(buffer,ct))!=0){
                var bytes=n==buffer.Length?buffer:buffer[..n];hash.AppendData(bytes);
                var ack=await rpc(new("write",Id:id,Offset:pos),bytes,ct);
                if(ack.Reply.Id!=pos+n)throw new IOException("Upload offset acknowledgment mismatch.");
                pos+=n;progress(n);
            }
            await rpc(new("commit",Id:id,Hash:Convert.ToHexString(hash.GetHashAndReset())),null,ct);
        }catch{try{using var cleanup=new CancellationTokenSource(2000);await rpc(new("abort",Id:id),null,cleanup.Token);}catch(IOException){}throw;}
    }
    internal static async Task Each(long parent,PoolCall rpc,Func<PoolItem,Task> action,CancellationToken ct){
        long cursor=0;
        while(true){
            var items=(await rpc(new("list",Parent:parent,Offset:cursor),null,ct)).Reply.Items??throw new IOException("Invalid directory page.");
            if(items.Length>32)throw new IOException("Invalid page size.");
            foreach(var item in items){
                if(item.Id<=cursor)throw new IOException("Invalid directory cursor.");
                await action(item);cursor=item.Id;
            }
            if(items.Length<32)return;
        }
    }
    internal static async Task Download(PoolItem item,string folder,PoolCall rpc,Action<long> progress,CancellationToken ct){
        ct.ThrowIfCancellationRequested();using var parent=new Pins(folder);
        string path=Path.Combine(folder,PoolStore.Name(item.Name));
        if(item.Directory){
            NewDirectory(path);using var pin=new Pins(path);
            await Each(item.Id,rpc,child=>Download(child,path,rpc,progress,ct),ct);return;
        }
        if(item.Size<0||!PoolStore.ValidHash(item.Hash))throw new IOException("Invalid file metadata.");
        string tmp=Path.Combine(folder,".deskbridge-"+Guid.NewGuid().ToString("N")+".partial");
        using var handle=CreateFileW(KernelPath(tmp),0x40010000,0,0,1,0x00200000,0);
        if(handle.IsInvalid)throw new IOException("Cannot stage this download.");
        using var file=new FileStream(handle,FileAccess.Write);bool published=false;
        try{
                using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);long offset=0;
                while(offset<item.Size){
                    var bytes=(await rpc(new("read",Id:item.Id,Offset:offset),null,ct)).Data;
                    if(bytes==null||bytes.Length is 0 or >PoolStore.Chunk||bytes.Length>item.Size-offset)throw new IOException("Incomplete download.");
                    await file.WriteAsync(bytes,ct);sha.AppendData(bytes);offset+=bytes.Length;progress(bytes.Length);
                }
                if(!CryptographicOperations.FixedTimeEquals(sha.GetHashAndReset(),Convert.FromHexString(item.Hash)))throw new IOException("Download checksum mismatch.");
                file.Flush(true);
            ct.ThrowIfCancellationRequested();Publish(file,path);published=true;
        }finally{if(!published)SetFileInformationByHandle(handle,4,[1],1);}
    }
}
