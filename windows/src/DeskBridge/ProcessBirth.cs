using System.Globalization;
using System.Runtime.InteropServices;

namespace DeskBridge;

// Only consulted on denied handle access. The local CIM provider may expose a
// positive identity without granting any handle to the target. A missing row,
// unknown date, provider failure or deadline is never evidence of process exit.
internal static class ProcessBirth
{
    private static readonly object gate=new();
    private static Task<long?>? pending;
    private static int target;

    internal static bool ProvesDifferent(int pid,long recorded,CancellationToken cancellation)
    {
        Task<long?> lookup;
        lock(gate){
            if(pending is not {IsCompleted:false}){
                target=pid;
                pending=Task.Run(()=>ReadCreation(pid));
            }
            if(target!=pid)return false;
            lookup=pending;
        }
        try{return lookup.Wait(2500,cancellation) && Different(recorded,lookup.Result);}
        catch(AggregateException){return false;}
    }

    internal static bool Different(long recorded,long? observed)=>
        recorded>0 && observed is >0 && Math.Abs(recorded-observed.Value)>TimeSpan.TicksPerSecond;

    internal static long? ParseDate(string? value)
    {
        // CIM_DATETIME supplies local time to microseconds plus a signed offset
        // in minutes. Never substitute this machine's current time zone.
        if(value is not {Length:25} || value[21] is not ('+' or '-') ||
            !int.TryParse(value.AsSpan(22,3),NumberStyles.None,CultureInfo.InvariantCulture,out int offset) || offset>840 ||
            !DateTime.TryParseExact(value.AsSpan(0,21),"yyyyMMddHHmmss.ffffff",CultureInfo.InvariantCulture,
                DateTimeStyles.None,out var local))return null;
        if(value[21]=='-')offset=-offset;
        try{return new DateTimeOffset(local,TimeSpan.FromMinutes(offset)).ToFileTime();}
        catch(ArgumentException){return null;}
    }

    private static long? ReadCreation(int pid)
    {
        object? locator=null,services=null,row=null,properties=null,id=null,birth=null;
        try{
            locator=Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator",true)!);
            services=((dynamic)locator!).ConnectServer(".", @"root\cimv2");
            string key=FormattableString.Invariant($"Win32_Process.Handle='{pid}'");
            row=((dynamic)services!).Get(key);
            properties=((dynamic)row!).Properties_;
            id=((dynamic)properties!).Item("ProcessId");
            birth=((dynamic)properties!).Item("CreationDate");
            if(Convert.ToUInt32(((dynamic)id!).Value,CultureInfo.InvariantCulture)!=(uint)pid)return null;
            return ParseDate(((dynamic)birth!).Value as string);
        }catch(Exception ex) when(ex is not OutOfMemoryException){return null;}
        finally{
            foreach(var value in new[]{birth,id,properties,row,services,locator})
                if(value!=null&&Marshal.IsComObject(value))Marshal.ReleaseComObject(value);
        }
    }
}
