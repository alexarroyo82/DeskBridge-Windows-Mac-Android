using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace DeskBridge;

internal sealed record PoolRequest(string Op,long Parent=0,string Name="",long Id=0,long Size=0,long Offset=0,string Hash="");
internal sealed record PoolItem(long Id,string Name,bool Directory,long Size,string Hash);
internal sealed record PoolReply(long Id=0,long Used=0,long Reserved=0,long Limit=0,PoolItem[]? Items=null,string Error="",long Available=0,long StorageBytes=0,int MaxWrite=0);

internal sealed class PoolStore : IDisposable
{
    internal const int Chunk=48*1024;
    internal const int MaxWrite=8*Chunk;
    internal const long DefaultLimit=10_000_000_000, DiskReserve=512L*1024*1024;
    private const int AbortedUpload=-2;
    readonly PoolDatabase db;
    readonly FileStream owner;
    readonly DriveInfo drive;
    readonly string directory;
    readonly List<IDisposable> pins=[];
    readonly Dictionary<Guid,Transfer> uploads=[];
    bool closed;
    bool cleanupPending;
    bool abortedCleanupRunning;
    internal readonly object Gate=new();
    sealed class Transfer(long id,long size):IDisposable{
        internal readonly long Id=id,Size=size;
        internal long Written;
        internal readonly IncrementalHash Digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public void Dispose()=>Digest.Dispose();
    }
    [StructLayout(LayoutKind.Sequential)] struct FileInfoNative{
        public uint Attributes;public System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Written;
        public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
    }
    [DllImport("kernel32",SetLastError=true)] static extern bool GetFileInformationByHandle(SafeFileHandle h,out FileInfoNative info);
    internal static void RequireRegular(FileStream f){
        if(!GetFileInformationByHandle(f.SafeFileHandle,out var i)||i.Links!=1||
            (i.Attributes&(uint)(FileAttributes.ReparsePoint|FileAttributes.Directory|FileAttributes.Device))!=0)
            throw new IOException("An ordinary single-link file is required.");
    }
    internal static void CheckDirectories(string dir){
        for(DirectoryInfo? p=new(Path.GetFullPath(dir));p!=null;p=p.Parent)
            if(p.Exists&&(p.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked directories are unsupported.");
    }
    internal static string Name(string value){
        if(value.Length is 0 or >255||value!=value.TrimEnd(' ','.')||value.Any(c=>char.IsControl(c)||Path.GetInvalidFileNameChars().Contains(c))||
            value.Any(c=>System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format))
            throw new IOException("Invalid file name.");
        string name=value.Normalize(NormalizationForm.FormC),stem=name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        if(name.Length>255||stem is "CON" or "NUL" or "AUX" or "PRN" or "CONIN$" or "CONOUT$"||
            stem.Length==4&&(stem.StartsWith("LPT")||stem.StartsWith("COM"))&&"0123456789¹²³".Contains(stem[3]))
            throw new IOException("Reserved file name.");
        return name;
    }
    internal PoolStore(string root){
        directory=root=Path.GetFullPath(root);CheckDirectories(root);
        using var parentPins=new PoolCopies.Pins(Path.GetDirectoryName(root)!);
        FlightRecorder.EnsurePrivate(root);CheckDirectories(root);
        foreach(string path in Directory.EnumerateFileSystemEntries(root)){
            if(Path.GetFileName(path) is not ("owner.lock" or "pool.db" or "pool.db-journal"))throw new IOException("Unexpected object in pool storage.");
            if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new IOException("Linked pool storage.");
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
            RequireRegular(file);
        }
        drive=new(Path.GetPathRoot(root)!);
        owner=PoolCopies.LockOwner(Path.Combine(root,"owner.lock"));
        try{
            RequireRegular(owner);pins.Add(new PoolCopies.Pins(root));
            pins.Add(PoolCopies.PinCatalog(Path.Combine(root,"pool.db")));
            pins.Add(PoolCopies.PinCatalog(Path.Combine(root,"pool.db-journal")));
            db=new(Path.Combine(root,"pool.db"));
            try{
                string mode="";db.Query("PRAGMA journal_mode=PERSIST",r=>mode=r.Text(0));
                if(mode!="persist")throw new IOException("Persistent rollback journal unavailable.");
                db.Exec("PRAGMA journal_size_limit=1048576");
                db.Exec("PRAGMA foreign_keys=ON");db.Exec("PRAGMA trusted_schema=OFF");db.Exec("PRAGMA synchronous=FULL");
                db.Exec("PRAGMA auto_vacuum=FULL");
                db.Exec("CREATE TABLE IF NOT EXISTS config(limitbytes INTEGER NOT NULL,clearonexit INTEGER NOT NULL)");
                db.Exec("INSERT INTO config SELECT ?,0 WHERE NOT EXISTS(SELECT 1 FROM config)",DefaultLimit);
                db.Exec("CREATE TABLE IF NOT EXISTS node(id INTEGER PRIMARY KEY AUTOINCREMENT,parent INTEGER REFERENCES node(id) ON DELETE CASCADE,name TEXT NOT NULL,k TEXT NOT NULL,dir INTEGER NOT NULL,size INTEGER NOT NULL,done INTEGER NOT NULL,hash TEXT NOT NULL DEFAULT '',UNIQUE(parent,k))");
                db.Exec("INSERT OR IGNORE INTO node(id,parent,name,k,dir,size,done) VALUES(1,NULL,'','',1,0,1)");
                db.Exec("CREATE TABLE IF NOT EXISTS part(node INTEGER REFERENCES node(id) ON DELETE CASCADE,pos INTEGER,data BLOB NOT NULL,PRIMARY KEY(node,pos)) WITHOUT ROWID");
                db.Exec("CREATE INDEX IF NOT EXISTS children ON node(parent,id)");
                db.Exec("CREATE TABLE IF NOT EXISTS maintenance(clearall INTEGER PRIMARY KEY)");
                db.Exec("UPDATE node SET done=-1,parent=NULL WHERE done=0");
                CleanDetached(includeAborted:true);
                if(db.Scalar("SELECT count(*) FROM maintenance")!=0)ClearTree();
                ApplyCapacity(Limit);
            }catch{db.Dispose();throw;}
        }catch{foreach(var pin in pins)pin.Dispose();owner.Dispose();throw;}
    }
    long Used(bool complete)=>db.Scalar("SELECT coalesce(sum(size),0) FROM node WHERE done=?",complete?1:0);
    long Limit=>db.Scalar("SELECT limitbytes FROM config");
    void ApplyCapacity(long limit){
        long pages=Math.Min(4294967294L,limit/db.Scalar("PRAGMA page_size"));
        if(pages<db.Scalar("PRAGMA page_count"))throw new IOException("Capacity below current database size.");
        long actual=db.Scalar("PRAGMA max_page_count="+pages.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if(actual!=pages)throw new IOException("Capacity unsupported by this filesystem or database.");
    }
    // Keep a big tree or failed multi-GB upload from needing an equally big
    // undo journal. Detach it first, then free data in small transactions.
    // A fresh process finishes this work before admitting clients.
    bool DeletePartBatch(long id){
        if(db.Scalar("SELECT EXISTS(SELECT 1 FROM part WHERE node=?)",id)==0)return false;
        db.Exec("DELETE FROM part WHERE node=? AND pos IN (SELECT pos FROM part WHERE node=? LIMIT 16)",id,id);
        return true;
    }
    void CleanDetached(bool includeAborted=false){
        while(true){
            long id=db.Scalar("SELECT id FROM node WHERE id!=1 AND (done<0 OR (done=0 AND parent IS NULL)) AND (? OR done!=?) LIMIT 1",
                includeAborted?1:0,AbortedUpload);
            if(id==0)break;
            while(DeletePartBatch(id)){}
            while(db.Scalar("SELECT EXISTS(SELECT 1 FROM node WHERE parent=?)",id)!=0)
                db.Exec("UPDATE node SET done=-1,parent=NULL WHERE id IN (SELECT id FROM node WHERE parent=? LIMIT 64)",id);
            db.Exec("DELETE FROM node WHERE id=?",id);
        }
    }
    void ClearTree(){
        cleanupPending=true;
        db.Exec("INSERT OR IGNORE INTO maintenance VALUES(1)");
        while(db.Scalar("SELECT EXISTS(SELECT 1 FROM node WHERE parent=1)")!=0){
            db.Exec("UPDATE node SET done=-1,parent=NULL WHERE id IN (SELECT id FROM node WHERE parent=1 LIMIT 64)");
            CleanDetached();
        }
        CleanDetached(includeAborted:true);
        db.Exec("DELETE FROM maintenance");cleanupPending=false;
    }
    void Parent(long id){if(db.Scalar("SELECT count(*) FROM node WHERE id=? AND dir=1 AND done=1",id)!=1)throw new IOException("Directory unavailable.");}
    static long ParentId(long id)=>id==0?1:id;
    internal static bool ValidHash(string hash)=>hash.Length==64&&hash.All(char.IsAsciiHexDigit);
    internal (PoolReply Reply,byte[]? Data) Execute(Guid session,PoolRequest req,byte[]? bytes,bool local,CancellationToken ct,Func<bool>? authorized=null,Func<bool>? publicationFence=null){
        lock(Gate){
            ObjectDisposedException.ThrowIf(closed,this);ct.ThrowIfCancellationRequested();
            if(authorized?.Invoke()==false)throw new IOException("File session ended.");
            if(bytes!=null&&req.Op!="write")throw new IOException("Unexpected file data.");
            if(cleanupPending){
                if(db.Scalar("SELECT count(*) FROM maintenance")!=0)ClearTree();else CleanDetached();
                cleanupPending=false;
            }
            long parent=ParentId(req.Parent);
            void Space(long reserve){if(reserve<0||drive.AvailableFreeSpace-DiskReserve<reserve)throw new IOException("Windows free-space reserve reached.");}
            Transfer Owned(){
                if(!uploads.TryGetValue(session,out var t)||t.Id!=req.Id)throw new IOException("Upload is no longer active.");
                return t;
            }
            switch(req.Op){
                case "status":{
                    long used=Used(true),reserved=Used(false),limit=Limit;
                    long outstanding=uploads.Values.Sum(t=>t.Size-t.Written);
                    long catalog=new FileInfo(Path.Combine(directory,"pool.db")).Length;
                    long available=Math.Min(Math.Min(limit-used-reserved,limit-catalog-outstanding),drive.AvailableFreeSpace-DiskReserve-outstanding);
                    long storage=catalog+new FileInfo(Path.Combine(directory,"pool.db-journal")).Length;
                    return(new(Used:used,Reserved:reserved,Limit:limit,Available:Math.Max(0,available),StorageBytes:storage),null);}
                case "list":{
                    Parent(parent);var list=new List<PoolItem>();
                    db.Query("SELECT id,name,dir,size,hash FROM node WHERE parent=? AND done=1 AND id>? ORDER BY id LIMIT 32",
                        r=>list.Add(new(r.Number(0),r.Text(1),r.Number(2)!=0,r.Number(3),r.Text(4))),parent,req.Offset);
                    return(new(Items:list.ToArray()),null);}
                case "mkdir":case "begin":{
                    Parent(parent);string name=Name(req.Name);bool dir=req.Op=="mkdir";long size=dir?0:req.Size;
                    if(size<0||!dir&&(uploads.Count>=4||uploads.ContainsKey(session)))throw new IOException("Upload slots are busy or the requested size is invalid.");
                    long reserved=Used(false);
                    if(size>Limit-Used(true)-reserved)throw new IOException("Pool capacity reached.");
                    Space(checked(size+uploads.Values.Sum(t=>t.Size-t.Written)+4096));
                    db.Exec("INSERT INTO node(parent,name,k,dir,size,done) VALUES(?,?,?,?,?,?)",parent,name,name.ToUpperInvariant().Normalize(),dir?1:0,size,dir?1:0);
                    long id=db.LastId;if(!dir)uploads.Add(session,new(id,size));return(new(Id:id,MaxWrite:dir?0:MaxWrite),null);}
                case "write":{
                    var t=Owned();
                    if(bytes==null||bytes.Length is 0 or >MaxWrite||req.Offset!=t.Written||bytes.Length>t.Size-t.Written)throw new IOException("Invalid chunk.");
                    Space(2L*Math.Max(Chunk,bytes.Length));
                    const string insert="INSERT INTO part(node,pos,data) VALUES(?,?,?)";
                    if(bytes.Length<=Chunk)db.Exec(insert,t.Id,t.Written,bytes);
                    else db.Transaction(()=>{
                        for(int pos=0;pos<bytes.Length;pos+=Chunk){
                            ct.ThrowIfCancellationRequested();
                            int length=Math.Min(Chunk,bytes.Length-pos);
                            db.Exec(insert,t.Id,t.Written+pos,new ArraySegment<byte>(bytes,pos,length));
                        }
                    });
                    t.Digest.AppendData(bytes);t.Written+=bytes.Length;return(new(Id:t.Written),null);}
                case "commit":{
                    var t=Owned();
                    if(t.Size!=t.Written||!ValidHash(req.Hash)||!CryptographicOperations.FixedTimeEquals(t.Digest.GetCurrentHash(),Convert.FromHexString(req.Hash)))
                        throw new IOException("Integrity check failed.");
                    if(publicationFence?.Invoke()==false)throw new IOException("File grant retired before publication.");
                    db.Exec("UPDATE node SET done=1,hash=? WHERE id=? AND done=0",req.Hash.ToUpperInvariant(),t.Id);
                    t.Dispose();uploads.Remove(session);return(new(Id:t.Id),null);}
                case "abort":End(session);break;
                case "read":{
                    byte[]? data=null;db.Query("SELECT data FROM part JOIN node ON node.id=part.node WHERE id=? AND done=1 AND pos=?",r=>data=r.Bytes(0),req.Id,req.Offset);
                    if(data==null)throw new IOException("File or chunk no longer available.");return(new(),data);}
                case "remove":
                    if(req.Id<=1)throw new IOException("Select a pool item.");
                    if(uploads.Count!=0)throw new IOException("Finish or cancel active uploads before deleting.");
                    cleanupPending=true;db.Exec("UPDATE node SET done=-1,parent=NULL WHERE id=? AND done=1",req.Id);CleanDetached();cleanupPending=false;break;
                case "clear":
                    if(uploads.Count!=0)throw new IOException("An upload is active.");ClearTree();break;
                case "quota" when local:
                    if(req.Size<=0||req.Size<Used(true)+Used(false))throw new IOException("Capacity below current usage.");
                    Space(Math.Max(0,req.Size-Used(true)));long prior=Limit;ApplyCapacity(req.Size);
                    try{db.Exec("UPDATE config SET limitbytes=?",req.Size);}catch{ApplyCapacity(prior);throw;}break;
                case "exitPolicy" when local:db.Exec("UPDATE config SET clearonexit=?",req.Size==1?1:0);break;
                default:throw new IOException("Unsupported pool operation.");
            }
            return(new(),null);
        }
    }
    internal void End(Guid id){
        lock(Gate){
            if(closed||!uploads.TryGetValue(id,out var t))return;
            // Acknowledge cancellation after detaching the unpublished file
            // durably. The catalog still accounts for its occupied pages.
            db.Exec("UPDATE node SET done=?,parent=NULL WHERE id=? AND done=0",AbortedUpload,t.Id);
            uploads.Remove(id);t.Dispose();
            if(abortedCleanupRunning)return;
            abortedCleanupRunning=true;
            _=Task.Run(ReclaimAbortedUploads);
        }
    }
    private async Task ReclaimAbortedUploads(){
        long id=0;
        while(true){
            lock(Gate){
                if(closed){abortedCleanupRunning=false;return;}
                try{
                    if(id==0)id=db.Scalar("SELECT id FROM node WHERE done=? AND dir=0 LIMIT 1",AbortedUpload);
                    if(id==0){abortedCleanupRunning=false;return;}
                    if(!DeletePartBatch(id)){
                        db.Exec("DELETE FROM node WHERE id=? AND done=?",id,AbortedUpload);id=0;
                    }
                }catch(IOException e){
                    // The durable marker lets a subsequent cancellation or
                    // startup resume reclamation without a busy retry loop.
                    abortedCleanupRunning=false;
                    FlightRecorder.Note(FlightId.Cleanup,4,e.HResult);
                    return;
                }
            }
            await Task.Yield();
        }
    }
    internal void OrderlyExit(){lock(Gate)if(db.Scalar("SELECT clearonexit FROM config")==1)ClearTree();}
    public void Dispose(){lock(Gate){if(closed)return;closed=true;foreach(var t in uploads.Values)t.Dispose();uploads.Clear();db.Dispose();foreach(var pin in pins)pin.Dispose();owner.Dispose();}}
}
