using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;

namespace DeskBridge.Core;

public sealed class PeerHeartbeatTimeoutException() : TimeoutException("Peer heartbeat lost") { }

public sealed class PeerConnection : IDisposable
{
    private const int QueueCapacity=2048;
    private const int ReceiveByteLimit=8*Framing.MaxBytes;
    private readonly TcpClient socket;
    private readonly SslStream stream;
    private readonly CancellationTokenSource stop = new();
    private readonly Channel<Queued> outgoing = Channel.CreateBounded<Queued>(new BoundedChannelOptions(QueueCapacity) { SingleReader=true, FullMode=BoundedChannelFullMode.Wait });
    private readonly Channel<Queued> bulk=Channel.CreateBounded<Queued>(new BoundedChannelOptions(2) {SingleReader=true,FullMode=BoundedChannelFullMode.Wait});
    private readonly SemaphoreSlim available=new(0);
    private readonly record struct Queued(Packet Packet,long At);
    private readonly record struct Received(Packet Packet,long At,int Bytes);
    private static long nextDiagnosticId;
    public string AuthenticatedCredentialId {get;private init;}="";
    public long DiagnosticId {get;}=Interlocked.Increment(ref nextDiagnosticId);
    public Func<IDisposable?>? ObserveClose {get;set;}
    public bool MeasureQueue {get;set;}
    private long writing;
    private static long Age(long stamp)=>stamp==0?0:(long)Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
    public long ReceiveAgeMs=>Age(Volatile.Read(ref lastReceive));
    public long WriteAgeMs=>Age(Volatile.Read(ref writing));
    public long QueueAgeMs=>Math.Max(outgoing.Reader.TryPeek(out var a)?Age(a.At):0,bulk.Reader.TryPeek(out var b)?Age(b.At):0);
    private Queued Timestamp(Packet p)=>new(p,MeasureQueue?Stopwatch.GetTimestamp():0);
    private long sequence;
    private long lastReceive=Stopwatch.GetTimestamp();
    private int disposed;
    public bool Connected => Volatile.Read(ref disposed)==0;
    public System.Net.IPAddress LocalAddress=>((System.Net.IPEndPoint)socket.Client.LocalEndPoint!).Address;
    public System.Net.IPAddress RemoteAddress=>((System.Net.IPEndPoint)socket.Client.RemoteEndPoint!).Address;
    public string? SessionToken {get;set;}
    public (int Control,int Bulk) LabQueueDepth=>(outgoing.Reader.Count,bulk.Reader.Count);
    public Action<string>? LabProbe {get;set;}
    private PeerConnection(TcpClient socket,SslStream stream) { this.socket=socket;this.stream=stream; }
    public static string Fingerprint(X509Certificate c)=>Convert.ToHexString(SHA256.HashData(c.GetRawCertData()));
    // Schannel requires a key container. UserKeySet without PersistKeySet creates a temporary
    // per-user container which X509Certificate2 deletes on disposal; no trust-store installation.
    public static X509Certificate2 LoadCertificate(byte[] pfx)=>X509CertificateLoader.LoadPkcs12(pfx,null,X509KeyStorageFlags.UserKeySet);
    public static async Task<PeerConnection> Authenticate(TcpClient socket,bool host,string token,X509Certificate2? cert,CancellationToken ct,int maxHandshakeBytes=Framing.MaxBytes)
    {
        socket.NoDelay=true;
        if(socket.Client.RemoteEndPoint is not System.Net.IPEndPoint ep || !Lan.Allowed(ep.Address)) throw new AuthenticationException("Only private IPv4 LAN peers are accepted.");
        var pair=Pairing.Parse(token);
        var ssl=new SslStream(socket.GetStream(),false,host?null:(_,c,_,_)=>c is not null && Fingerprint(c)==pair.Fingerprint);
        try {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(5)); var t=deadline.Token;
            if(host) {
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate=cert ?? throw new ArgumentNullException(nameof(cert)), EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13, ClientCertificateRequired=false, CertificateRevocationCheckMode=X509RevocationMode.NoCheck },t);
                string nonce=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                await Framing.Write(ssl,new() {Kind="challenge",Text=nonce},t);
                var proof=await Framing.Read(ssl,t,maxHandshakeBytes);
                if(proof.Kind!="proof" || proof.Id?.Length!=64 || !Pairing.Verify(pair.Secret,"client",nonce,proof.Text)) throw new AuthenticationException("Pairing code did not match.");
                _=Convert.FromHexString(proof.Id);
                await Framing.Write(ssl,new() {Kind="authenticated",Text=Pairing.Proof(pair.Secret,"host",proof.Id)},t);
            } else {
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost="DeskBridge", EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13, CertificateRevocationCheckMode=X509RevocationMode.NoCheck },t);
                var challenge=await Framing.Read(ssl,t,maxHandshakeBytes);
                if(challenge.Kind!="challenge" || challenge.Text?.Length!=64) throw new AuthenticationException("Invalid pairing challenge.");
                _=Convert.FromHexString(challenge.Text);
                string nonce=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                await Framing.Write(ssl,new() {Kind="proof",Text=Pairing.Proof(pair.Secret,"client",challenge.Text),Id=nonce},t);
                var ack=await Framing.Read(ssl,t,maxHandshakeBytes);
                if(ack.Kind!="authenticated" || !Pairing.Verify(pair.Secret,"host",nonce,ack.Text)) throw new AuthenticationException("Host authentication failed.");
            }
            return new(socket,ssl){AuthenticatedCredentialId=Pairing.CredentialId(token)};
        } catch { ssl.Dispose();socket.Dispose();throw; }
    }
    // A QR invitation authenticates a separate, single-use socket. It never
    // enters Run or acquires controller, desktop, or file-session authority.
    public async Task EnrollMobile(Func<string,Task<Packet>> approve,CancellationToken ct)
    {
        var request=await Framing.Read(stream,ct,1024).ConfigureAwait(false);
        if(request.Kind!="enroll-mobile"||!Guid.TryParseExact(request.Id,"D",out _))
            throw new InvalidDataException("Invalid mobile enrollment.");
        var reply=await approve(request.Id!).WaitAsync(ct).ConfigureAwait(false);
        await Framing.Write(stream,reply,ct).ConfigureAwait(false);
    }
    public bool Send(Packet packet)
    {
        if(!Connected) return false;
        if(TryQueue(packet))return true;
        Retire(); return false; // Never silently drop a key-up or release.
    }
    // Mobile UI dispatch can request asynchronous close on failure without
    // executing SSPI/socket cancellation callbacks on the input-owning thread.
    public bool TryQueue(Packet packet)
    {
        if(!Connected)return false;
        if(outgoing.Writer.TryWrite(Timestamp(packet))){available.Release();return true;}
        return false;
    }
    public async Task<bool> SendBulkAsync(Packet packet,CancellationToken ct)
    {
        if(!Connected)return false;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct,stop.Token);
        try {await bulk.Writer.WriteAsync(Timestamp(packet),linked.Token);available.Release();return true;}
        catch(OperationCanceledException) {return false;}
        catch(ChannelClosedException) {return false;}
    }
    public Task Run(Func<Packet,Task> receive,CancellationToken ct,Action<Packet>? validate=null,int maxBytes=Framing.MaxBytes,Func<bool>? lease=null,Func<bool>? writeFence=null)
        =>RunCore((packet,_,_)=>receive(packet),ct,validate,maxBytes,lease,writeFence,false);

    // The Windows receiver dispatches application packets through WinForms.
    // Keep authenticated reads independent of that callback without allowing
    // unbounded memory or silent loss of stateful traffic.
    public Task RunClient(Func<Packet,long,CancellationToken,Task> receive,CancellationToken ct)
        =>RunCore(receive,ct,null,Framing.MaxBytes,null,null,true);

    private async Task RunCore(Func<Packet,long,CancellationToken,Task> receive,CancellationToken ct,Action<Packet>? validate,
        int maxBytes,Func<bool>? lease,Func<bool>? writeFence,bool bufferReceive)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct,stop.Token); var t=linked.Token;
        var inbox=bufferReceive?Channel.CreateBounded<Received>(new BoundedChannelOptions(QueueCapacity) {
            SingleReader=true,SingleWriter=true,FullMode=BoundedChannelFullMode.Wait}):null;
        int pendingBytes=0;
        // The watchdog and diagnostic sampler observe the same outstanding write.
        async Task Writer() {
            while(!t.IsCancellationRequested) {
                await available.WaitAsync(t).ConfigureAwait(false);
                if(lease?.Invoke()==false||!Connected)throw new IOException("Sharing lease retired");
                // A screenshot never queues ahead of keyboard releases, pointer moves or heartbeats.
                if(outgoing.Reader.TryRead(out var item) || bulk.Reader.TryRead(out item)){
                    var packet=item.Packet;
                    Volatile.Write(ref writing,Stopwatch.GetTimestamp());
                    try{
                        if(packet.Kind=="clip-probe")LabProbe?.Invoke("request write started");
                        await Framing.Write(stream,packet with {Sequence=Interlocked.Increment(ref sequence),Session=SessionToken??packet.Session},t,writeFence).ConfigureAwait(false);
                        if(packet.Kind=="clip-probe")LabProbe?.Invoke("request write completed");
                    }
                    finally{Volatile.Write(ref writing,0);}
                }
            }
        }
        async Task Reader() {
            long previous=0;
            int bytes=0;
            Action<int>? frameSize=inbox is null?null:length=>bytes=length;
            while(!t.IsCancellationRequested) {
                var p=await Framing.Read(stream,t,maxBytes,frameSize).ConfigureAwait(false); (validate??Framing.Validate)(p);
                if(p.Sequence<=previous) throw new InvalidDataException("Out-of-order packet"); previous=p.Sequence;
                long at=Stopwatch.GetTimestamp();
                Interlocked.Exchange(ref lastReceive,at);
                if(lease?.Invoke()==false||!Connected)throw new IOException("Sharing lease retired");
                if(p.Kind=="ping")continue;
                if(inbox is null)await receive(p,at,t).ConfigureAwait(false);
                // Bound by both packets and encoded bytes. The byte budget
                // includes the packet currently waiting for UI dispatch.
                else if(Interlocked.Add(ref pendingBytes,bytes)>ReceiveByteLimit||!inbox.Writer.TryWrite(new(p,at,bytes)))
                    throw new IOException("Client receive queue exceeded its safety limit");
            }
        }
        async Task Dispatch(ChannelReader<Received> reader) {
            await foreach(var item in reader.ReadAllAsync(t).ConfigureAwait(false)) {
                t.ThrowIfCancellationRequested();
                // Only one application callback may be outstanding. Transport
                // retirement must also cancel its wait on a stalled window.
                try{await receive(item.Packet,item.At,t).WaitAsync(t).ConfigureAwait(false);}
                finally{Interlocked.Add(ref pendingBytes,-item.Bytes);}
            }
        }
        async Task Watchdog() {
            using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(200));
            while(await timer.WaitForNextTickAsync(t).ConfigureAwait(false)) {
                if(lease?.Invoke()==false||!Connected)throw new IOException("Sharing lease retired");
                long inFlight=Volatile.Read(ref writing);
                if(lease is not null&&inFlight!=0&&Stopwatch.GetElapsedTime(inFlight).TotalMilliseconds>1500)
                    throw new TimeoutException("Sharing transport write lease expired");
                if(Stopwatch.GetElapsedTime(Interlocked.Read(ref lastReceive)).TotalMilliseconds>1500) throw new PeerHeartbeatTimeoutException();
                if(!Send(new() {Kind="ping"})) throw new IOException("Send queue unavailable");
            }
        }
        var jobs=inbox is null?new[] { Writer(),Reader(),Watchdog() }
            :new[] { Writer(),Watchdog(),Dispatch(inbox.Reader),Reader() };
        try { await (await Task.WhenAny(jobs).ConfigureAwait(false)).ConfigureAwait(false); }
        finally {
            Retire(); linked.Cancel();
            try { await Task.WhenAll(jobs).ConfigureAwait(false); } catch { /* Original failure is reported by the caller. */ }
        }
    }
    public void Retire()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        outgoing.Writer.TryComplete();bulk.Writer.TryComplete();
        _=Task.Run(Close);
    }
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0) return;
        outgoing.Writer.TryComplete();bulk.Writer.TryComplete();Close();
    }
    private void Close()
    {
        using var observation=ObserveClose?.Invoke();
        // Retire the wire before cancellation invokes any registered callback.
        try{socket.Dispose();}catch(Exception e)when(e is IOException or SocketException or ObjectDisposedException){}
        try{stop.Cancel();}catch(AggregateException){}
        try{stream.Dispose();}catch(Exception e)when(e is IOException or SocketException or ObjectDisposedException){}
    }
}
