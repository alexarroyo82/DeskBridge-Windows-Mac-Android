using System.Runtime.InteropServices;
using System.Text;

namespace DeskBridge;

// SQLite is supplied by Windows. All peer data is bound as statement parameters.
internal sealed class PoolDatabase : IDisposable
{
    const string Lib="winsqlite3.dll";
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] path,out nint db,int flags,nint vfs);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_close_v2(nint db);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_prepare_v2(nint db,byte[] sql,int size,out nint stmt,nint tail);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_bind_int64(nint stmt,int i,long value);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_bind_text(nint stmt,int i,byte[] text,int size,nint copy);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_bind_blob(nint stmt,int i,byte[] data,int size,nint copy);
    [DllImport(Lib,EntryPoint="sqlite3_bind_blob",CallingConvention=CallingConvention.Cdecl)] static extern unsafe int BindBlob(nint stmt,int i,byte* data,int size,nint copy);
    // SQLITE_TRANSIENT copies before returning; the pinned segment is not retained.
    static unsafe int BindSegment(nint stmt,int index,ArraySegment<byte> bytes){
        fixed(byte* start=bytes.AsSpan())return BindBlob(stmt,index,start,bytes.Count,-1);
    }
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_step(nint stmt);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern long sqlite3_column_int64(nint stmt,int i);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern nint sqlite3_column_text(nint stmt,int i);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern nint sqlite3_column_blob(nint stmt,int i);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_column_bytes(nint stmt,int i);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_finalize(nint stmt);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern long sqlite3_last_insert_rowid(nint db);
    nint db;
    internal long LastId=>sqlite3_last_insert_rowid(db);
    static byte[] Utf8(string s)=>Encoding.UTF8.GetBytes(s+"\0");
    static void Check(int rc){if(rc!=0)throw new IOException($"Pool storage operation failed ({rc}).");}
    internal PoolDatabase(string file){
        int rc=sqlite3_open_v2(Utf8(file),out db,2|4|0x01000000,0);
        if(rc!=0){Dispose();Check(rc);}
    }
    internal sealed class Row(nint s){
        public long Number(int i)=>sqlite3_column_int64(s,i);
        public string Text(int i)=>Marshal.PtrToStringUTF8(sqlite3_column_text(s,i))??"";
        public byte[] Bytes(int i){
            int n=sqlite3_column_bytes(s,i);
            if(n is <0 or >PoolStore.Chunk)throw new InvalidDataException("Invalid stored chunk");
            var b=new byte[n];if(n>0)Marshal.Copy(sqlite3_column_blob(s,i),b,0,n);return b;
        }
    }
    internal void Query(string sql,Action<Row>? visit,params object[] values){
        Check(sqlite3_prepare_v2(db,Utf8(sql),-1,out var s,0));
        try{
            for(int i=0;i<values.Length;i++){
                int k=i+1;
                int BindString(string t){var b=Utf8(t);return sqlite3_bind_text(s,k,b,b.Length-1,-1);}
                Check(values[i] switch{long n=>sqlite3_bind_int64(s,k,n),int n=>sqlite3_bind_int64(s,k,n),
                    string t=>BindString(t),byte[] b=>sqlite3_bind_blob(s,k,b,b.Length,-1),
                    ArraySegment<byte> slice=>BindSegment(s,k,slice),_=>throw new ArgumentException("Unknown pool parameter")});
            }
            var row=new Row(s);int rc;
            while((rc=sqlite3_step(s))==100)visit?.Invoke(row);
            if(rc!=101)Check(rc);
        }finally{sqlite3_finalize(s);}
    }
    internal void Exec(string sql,params object[] values)=>Query(sql,null,values);
    internal long Scalar(string sql,params object[] values){long n=0;Query(sql,r=>n=r.Number(0),values);return n;}
    internal void Transaction(Action action){Exec("BEGIN IMMEDIATE");try{action();Exec("COMMIT");}catch{Exec("ROLLBACK");throw;}}
    public void Dispose(){if(db!=0){sqlite3_close_v2(db);db=0;}}
}
