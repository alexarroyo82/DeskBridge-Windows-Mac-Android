using DeskBridge.Core;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;

namespace DeskBridge;

internal sealed record PoolBoundary(IPAddress Local,IPAddress Remote,string Adapter)
{
    [StructLayout(LayoutKind.Sequential)] struct Route {
        public uint Dest,Mask,Policy,Hop,Index,Type,Protocol,Age,As,Metric1,Metric2,Metric3,Metric4,Metric5;
    }
    [DllImport("iphlpapi")] static extern uint GetBestRoute(uint dest,uint source,out Route route);
    // Native header prefix followed by storage for the remaining MIB_IF_ROW2 fields.
    [StructLayout(LayoutKind.Sequential,Size=2048)] unsafe struct InterfaceRow{
        public ulong Luid;public uint Index;public Guid Id;
        public fixed char Alias[257];public fixed char Description[257];
        public uint AddressLength;public fixed byte Addresses[64];
        public uint Mtu,Type,Tunnel,Medium,PhysicalMedium,Access,Direction;public byte Flags;
    }
    [DllImport("iphlpapi")] static extern uint GetIfEntry2(ref InterfaceRow row);
    // INetworkConnection in the Windows SDK netlistmgr.h is dual. Ask its
    // vtable for the native GUID rather than relying on an automation variant.
    [ComImport,Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface INetworkConnection {
        [return:MarshalAs(UnmanagedType.IDispatch)] object GetNetwork();
        [return:MarshalAs(UnmanagedType.VariantBool)] bool GetIsConnectedToInternet();
        [return:MarshalAs(UnmanagedType.VariantBool)] bool GetIsConnected();
        int GetConnectivity();
        Guid GetConnectionId();
        Guid GetAdapterId();
    }
    internal static bool PrivateProfiles(IEnumerable<int> categories){
        bool found=false;
        foreach(int category in categories){
            if(category!=1)return false;
            found=true;
        }
        return found;
    }
    static bool ApprovedHardware(uint index,Guid adapter){
        var row=new InterfaceRow{Index=index};
        return GetIfEntry2(ref row)==0&&row.Id==adapter&&(row.Flags&0xfb)==1&&row.Tunnel==0;
    }
    private static void Release(object? value){
        if(value!=null&&Marshal.IsComObject(value))Marshal.ReleaseComObject(value);
    }
    internal static bool FirewallApplies(int enabled,object? disabledAliases,string alias){
        if(enabled!=1||string.IsNullOrWhiteSpace(alias)||disabledAliases is not string[] exclusions)return false;
        return exclusions.All(name=>!string.IsNullOrWhiteSpace(name)&&!name.Contains('*')&&!name.Contains('?')&&
            !string.Equals(name,alias,StringComparison.OrdinalIgnoreCase));
    }
    private static bool EffectiveFirewall(string alias){
        // Windows NetSecurity declares PolicyStore as a provider option on MSFT_NetFirewallProfile.
        // ActiveStore includes effective Group Policy. Always use the local namespace and bypass
        // the persistent-store default. COM/provider failures propagate to the admission check.
        dynamic? locator=null,context=null,services=null,policyStore=null,profiles=null;
        try{
            locator=Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator",true)!);
            context=Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemNamedValueSet",true)!);
            policyStore=context!.Add("PolicyStore","ActiveStore");
            services=locator!.ConnectServer(".", @"root\StandardCimv2");
            // SWbem Automation must expose a rewindable collection to the managed enumerator.
            const int returnImmediately=16;
            profiles=services!.InstancesOf("MSFT_NetFirewallProfile",returnImmediately,context);
            bool found=false;
            foreach(dynamic profile in profiles!){
                dynamic? properties=null,profileName=null,enabled=null,disabled=null;
                try{
                    properties=profile.Properties_;
                    profileName=properties!.Item("Name");
                    if(!string.Equals((string)profileName!.Value,"Private",StringComparison.OrdinalIgnoreCase))continue;
                    if(found)return false;
                    enabled=properties.Item("Enabled");
                    disabled=properties!.Item("DisabledInterfaceAliases");
                    // The resultant string-array property has no aliases configured when its
                    // value is null. Require its declared CIM type even for this default.
                    if(!(bool)disabled!.IsArray||(int)disabled.CIMType!=8)return false;
                    object? value=disabled.Value;
                    if(value is null or DBNull)value=Array.Empty<string>();
                    if(!FirewallApplies((int)enabled!.Value,value,alias))return false;
                    found=true;
                }finally{Release(disabled);Release(enabled);Release(profileName);Release(properties);Release(profile);}
            }
            return found;
        }finally{Release(profiles);Release(services);Release(policyStore);Release(context);Release(locator);}
    }
    static bool PrivateFirewall(Guid adapter,string alias){
        // NLM category is per network connection. The global active profile bitmask
        // alone cannot establish that this particular adapter is private.
        dynamic? nlm=null,connections=null;
        try{
            nlm=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"),true)!);
            connections=nlm!.GetNetworkConnections();
            IEnumerable<int> Categories(){
                foreach(object item in connections!){
                    dynamic? net=null;
                    try{
                        var connection=(INetworkConnection)item;
                        if(connection.GetAdapterId()!=adapter)continue;
                        net=connection.GetNetwork();
                        yield return (int)net.GetCategory();
                    }finally{Release(net);Release(item);}
                }
            }
            return PrivateProfiles(Categories())&&EffectiveFirewall(alias);
        }finally{Release(connections);Release(nlm);}
    }
    internal static bool DirectRoute(uint type,uint hop)=>type==3&&hop==0;
    internal static PoolBoundary Inspect(IPAddress local,IPAddress remote){
        if(local.AddressFamily!=AddressFamily.InterNetwork||remote.AddressFamily!=AddressFamily.InterNetwork||
            IPAddress.IsLoopback(local)||IPAddress.IsLoopback(remote)||!Lan.Allowed(local)||!Lan.Allowed(remote)||local.Equals(remote))
            throw new IOException("A directly connected private LAN is required.");
        uint src=BitConverter.ToUInt32(local.GetAddressBytes()),dst=BitConverter.ToUInt32(remote.GetAddressBytes());
        if(GetBestRoute(dst,src,out var route)!=0||!DirectRoute(route.Type,route.Hop))throw new IOException("Peer does not have an on-link route.");
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
            if(!nic.Supports(NetworkInterfaceComponent.IPv4)||nic.OperationalStatus!=OperationalStatus.Up||nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211))continue;
            var ip=nic.GetIPProperties();
            if(ip.GetIPv4Properties()?.Index!=route.Index||ip.GatewayAddresses.Any(g=>g.Address.Equals(remote)))continue;
            if(ip.UnicastAddresses.Any(u=>u.Address.Equals(local)&&u.PrefixLength>0&&u.PrefixLength<32&&
                (src&BitConverter.ToUInt32(u.IPv4Mask.GetAddressBytes()))==(dst&BitConverter.ToUInt32(u.IPv4Mask.GetAddressBytes()))))
                if(Guid.TryParse(nic.Id,out var id)&&ApprovedHardware(route.Index,id)&&PrivateFirewall(id,nic.Name))return new(local,remote,nic.Id);
        }
        throw new IOException("The approved LAN interface could not be established.");
    }
    // A concrete local address and its native adapter identity form one binding.
    internal sealed record Binding(IPAddress Address, string Adapter);
    internal static Binding[] LocalBindings(){
        var result=new List<Binding>();
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
            if(!nic.Supports(NetworkInterfaceComponent.IPv4)||nic.OperationalStatus!=OperationalStatus.Up ||
                nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211))continue;
            var properties=nic.GetIPProperties();
            var ipv4=properties.GetIPv4Properties();
            if(ipv4==null || !Guid.TryParse(nic.Id,out var id) || !ApprovedHardware((uint)ipv4.Index,id))continue;
            var addresses=properties.UnicastAddresses.Where(u=>u.Address.AddressFamily==AddressFamily.InterNetwork &&
                u.PrefixLength is >0 and <32 && !IPAddress.IsLoopback(u.Address) && Lan.Allowed(u.Address)).ToArray();
            if(addresses.Length!=0 && PrivateFirewall(id,nic.Name))
                result.AddRange(addresses.Select(u=>new Binding(u.Address,nic.Id)));
        }
        // Ambiguous adapter ownership cannot safely be served by an address-only socket.
        return result.GroupBy(b=>b.Address).Where(g=>g.Count()==1).Select(g=>g.Single()).ToArray();
    }

    internal static void CheckPeer(TcpClient tcp,Binding binding){
        if(tcp.Client.LocalEndPoint is not IPEndPoint local || !binding.Address.Equals(local.Address) ||
           tcp.Client.RemoteEndPoint is not IPEndPoint remote ||
           !EligiblePeer(binding,local.Address,remote.Address,Inspect(local.Address,remote.Address)))throw new IOException("Ineligible LAN peer.");
    }
    internal static bool EligiblePeer(Binding binding,IPAddress local,IPAddress remote,PoolBoundary observed)=>
        binding.Address.Equals(local) && observed.Local.Equals(local) && observed.Remote.Equals(remote) &&
        StringComparer.OrdinalIgnoreCase.Equals(binding.Adapter,observed.Adapter);
    internal bool Matches(PoolBoundary observed)=>this==observed;
    internal bool Current()=>Matches(Inspect(Local,Remote));
}

internal delegate Task<(PoolReply Reply,byte[]? Data)> PoolCall(PoolRequest request,byte[]? data,CancellationToken ct);
internal sealed class PoolUploadDeadline
{
    internal const long TimeoutMilliseconds=90_000;
    private long expiresAt;

    internal bool Current(long now){
        long deadline=Interlocked.Read(ref expiresAt);
        return deadline==0||now<deadline;
    }

    internal void Accepted(string operation,long now){
        if(operation is "begin" or "write")Interlocked.Exchange(ref expiresAt,now+TimeoutMilliseconds);
        else if(operation is "abort" or "commit")Interlocked.Exchange(ref expiresAt,0);
    }
}

internal sealed class PoolGrant : IDisposable
{
    readonly CancellationTokenSource stop=new();
    readonly TcpListener listener;
    readonly Task worker;
    internal Task Completion=>worker;
    internal int Port {get;}
    internal string Code {get;}
    readonly FileGrantAuthority authority;
    readonly LanMonitor monitor;
    int disposed;
    internal static bool HasAuthority(Func<bool> live,Func<bool> boundaryCurrent)=>
        live()&&boundaryCurrent()&&live();
    internal PoolGrant(PoolBoundary boundary,string certificate,PoolStore store,Func<bool> live,GrantIdentity identity)
        :this(boundary.Local,boundary.Remote,certificate,store,live,boundary.Current,true,identity){}
    internal static PoolGrant Fixture(string certificate,PoolStore store,Func<bool> live,Func<bool>? policy=null,GrantIdentity identity=default){
        if(Environment.GetEnvironmentVariable("DESKBRIDGE_FIXTURE_ONLY")!="1")throw new InvalidOperationException();
        return new(IPAddress.Loopback,IPAddress.Loopback,certificate,store,live,policy??(()=>true),false,identity);
    }
    private PoolGrant(IPAddress local,IPAddress remote,string certificate,PoolStore store,Func<bool> live,Func<bool> policy,bool watchWindows,GrantIdentity identity){
        authority=new(live,policy,identity);
        listener=new(local,0){ExclusiveAddressUse=true};
        using(var cert=PeerConnection.LoadCertificate(Convert.FromBase64String(certificate)))Code=Pairing.Create(PeerConnection.Fingerprint(cert));
        try{monitor=new LanMonitor(policy,Retire,watchWindows);}
        catch{listener.Stop();stop.Dispose();throw;}
        try{listener.Start(2);}catch{listener.Stop();monitor.Dispose();stop.Dispose();throw;}
        Port=((IPEndPoint)listener.LocalEndpoint).Port;
        identity.Note(GrantReason.Created);
        worker=Task.Run(async()=>{
            using var cert=PeerConnection.LoadCertificate(Convert.FromBase64String(certificate));
            var token=stop.Token;
            try{
                while(!token.IsCancellationRequested && authority.Current && monitor.Current){
                    using var tcp=await listener.AcceptTcpClientAsync(token);
                    var session=Guid.NewGuid();
                    try{
                        if(tcp.Client.RemoteEndPoint is not IPEndPoint ep||!ep.Address.Equals(remote)||!monitor.Current||!authority.Validate())continue;
                        using var link=await PeerConnection.Authenticate(tcp,true,Code,cert,token,4096);
                        FlightRecorder.Note(FlightId.FileSession,link.DiagnosticId,1,identity.Connection,identity.Epoch);
                        long readBytes=0,writtenBytes=0,rejected=0,nextSample=Environment.TickCount64+5000;
                        void RecordTraffic(){
                            FlightRecorder.Note(FlightId.FileTraffic,link.DiagnosticId,readBytes,writtenBytes,rejected);
                            readBytes=writtenBytes=rejected=0;nextSample=Environment.TickCount64+5000;
                        }
                        using var sessionStop=CancellationTokenSource.CreateLinkedTokenSource(token);
                        var serviceToken=sessionStop.Token;
                        var requests=Channel.CreateBounded<Packet>(new BoundedChannelOptions(1){SingleReader=true,SingleWriter=true});
                        var uploadDeadline=new PoolUploadDeadline();
                        bool SessionCurrent()=>authority.Current&&monitor.Current&&uploadDeadline.Current(Environment.TickCount64);
                        var service=Task.Run(async()=>{try{
                          await foreach(var p in requests.Reader.ReadAllAsync(serviceToken)){
                            if(p.Kind!="pool-query"||Volatile.Read(ref disposed)!=0)throw new IOException("File access ended.");
                            var req=JsonSerializer.Deserialize<PoolRequest>(p.Text!)??throw new InvalidDataException();
                            (PoolReply Reply,byte[]? Data) result;
                            try{
                                if(req.Name==null||req.Hash==null)throw new InvalidDataException();
                                result=store.Execute(session,req,p.Payload,false,serviceToken,SessionCurrent,SessionCurrent);
                                uploadDeadline.Accepted(req.Op,Environment.TickCount64);
                                readBytes+=result.Data?.Length??0;writtenBytes+=p.Payload?.Length??0;
                            }catch(Exception ex) when(ex is IOException or ArgumentException or OverflowException){
                                rejected++;result=(new(Error:"Operation rejected. Check name, capacity, selection or transfer integrity."),null);
                            }
                            if(Environment.TickCount64>=nextSample)RecordTraffic();
                            if(!SessionCurrent()||!await link.SendBulkAsync(new(){Kind="pool-reply",Id=p.Id,Text=JsonSerializer.Serialize(result.Reply),Payload=result.Data},serviceToken))
                                throw new IOException("File access ended.");
                          }
                        }finally{RecordTraffic();FlightRecorder.Note(FlightId.FileSession,link.DiagnosticId,0,identity.Connection,identity.Epoch);link.Retire();}});
                        try{await link.Run(p=>{
                            if(!requests.Writer.TryWrite(p))throw new IOException("File request window exceeded.");
                            return Task.CompletedTask;
                        },serviceToken,PoolWire.Validate,PoolWire.MaxFrame,SessionCurrent,SessionCurrent);}
                        finally{requests.Writer.TryComplete();await sessionStop.CancelAsync();await service;}
                    }catch(Exception ex) when(ex is not OutOfMemoryException){/* A rejected data session has no authority over the desktop transport. */}
                    finally{store.End(session);}
                }
            }catch(Exception ex) when(ex is OperationCanceledException or SocketException or ObjectDisposedException){}
            finally{authority.Retire(GrantReason.ListenerEnded);monitor.Dispose();listener.Stop();}
        });
    }
    internal void EndAuthority(GrantReason reason)=>authority.Retire(reason);
    void Retire(GrantReason reason){
        authority.Retire(reason);
        try{_ = stop.CancelAsync();}catch(ObjectDisposedException){}
    }
    public void Dispose()=>Dispose(GrantReason.ListenerEnded);
    internal void Dispose(GrantReason reason){
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        Retire(reason);
        _=Task.Run(async()=>{try{await worker;}finally{stop.Dispose();}});
    }
}

internal static class PoolWire
{
    internal const int MaxFrame=PoolStore.MaxWrite*4/3+4096;
    internal static void Validate(Packet p){
        if(p.Kind=="ping"&&p.Payload==null&&p.Text==null)return;
        if(p.Kind is not ("pool-query" or "pool-reply")||!Guid.TryParseExact(p.Id,"D",out _)||p.Text==null||
            p.Text.Length>(p.Kind=="pool-query"?2048:64*1024)||p.Payload?.Length>(p.Kind=="pool-query"?PoolStore.MaxWrite:PoolStore.Chunk))
            throw new InvalidDataException("Invalid file frame.");
    }
}

internal sealed class PoolRemote : IDisposable
{
    readonly PeerConnection link;
    readonly CancellationTokenSource stop;
    readonly SemaphoreSlim serial=new(1);
    private sealed record Pending(string Id,TaskCompletionSource<Packet> Source);
    Pending? pending;
    readonly Task reader;
    internal int RemotePort {get;}
    int disposed;
    PoolRemote(PeerConnection p,int port,CancellationToken desktop){
        RemotePort=port;
        link=p;stop=CancellationTokenSource.CreateLinkedTokenSource(desktop);
        reader=Task.Run(async()=>{
            try{await link.Run(packet=>{
                var op=Volatile.Read(ref pending);
                if(packet.Kind!="pool-reply"||op==null||packet.Id!=op.Id)throw new IOException("Unexpected file reply.");
                op.Source.TrySetResult(packet);return Task.CompletedTask;
            },stop.Token,PoolWire.Validate,160*1024);}
            catch(Exception e) when(e is not OutOfMemoryException){}
            finally{link.Retire();Volatile.Read(ref pending)?.Source.TrySetException(new IOException("File session ended."));}
        });
    }
    internal static async Task<PoolRemote> Open(IPAddress host,int port,string code,CancellationToken desktop,CancellationToken ct){
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(desktop,ct);limit.CancelAfter(TimeSpan.FromSeconds(8));
        var tcp=new TcpClient(AddressFamily.InterNetwork);
        try{await tcp.ConnectAsync(host,port,limit.Token);return new(await PeerConnection.Authenticate(tcp,false,code,null,limit.Token,4096),port,desktop);}
        catch{tcp.Dispose();throw;}
    }
    internal async Task<(PoolReply Reply,byte[]? Data)> Call(PoolRequest request,byte[]? data,CancellationToken ct){
        await serial.WaitAsync(ct);
        try{
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct,stop.Token);limit.CancelAfter(TimeSpan.FromSeconds(request.Op is "clear" or "remove"?300:30));
            var op=new Pending(Guid.NewGuid().ToString(),new(TaskCreationOptions.RunContinuationsAsynchronously));Volatile.Write(ref pending,op);
            Packet reply;
            try{
                if(!await link.SendBulkAsync(new(){Kind="pool-query",Id=op.Id,Text=JsonSerializer.Serialize(request),Payload=data},limit.Token))
                    throw new IOException("Files disconnected.");
                reply=await op.Source.Task.WaitAsync(limit.Token);
            }catch{link.Retire();throw;}
            var result=JsonSerializer.Deserialize<PoolReply>(reply.Text!)??throw new InvalidDataException();
            if(result.Error!="")throw new IOException(result.Error);
            return(result,reply.Payload);
        }finally{Volatile.Write(ref pending,null);serial.Release();}
    }
    public void Dispose(){if(Interlocked.Exchange(ref disposed,1)==0){link.Retire();_=Task.Run(async()=>{await stop.CancelAsync();await reader;stop.Dispose();});}}
}
