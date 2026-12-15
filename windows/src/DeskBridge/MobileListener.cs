using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using DeskBridge.Core;

namespace DeskBridge;

internal sealed class MobileListenerOptions
{
    internal Func<IReadOnlyList<IPAddress>>? Addresses {get;init;}
    internal Action<TcpListener> Start {get;init;}=listener=>listener.Start(2);
    internal TimeSpan Retry {get;init;}=TimeSpan.FromMilliseconds(500);
    internal TimeSpan MaxRetry {get;init;}=TimeSpan.FromSeconds(30);
}

// One bounded worker owner, independent of WindowsFormsSynchronizationContext.
// Network cleanup/admission never awaits a UI callback. Existing wire is unchanged.
internal sealed class MobileListener : IDisposable
{
    private readonly CancellationTokenSource stop;
    private readonly ConcurrentDictionary<long,TcpClient> sockets=new();
    private readonly ConcurrentDictionary<long,Task> jobs=new();
    private readonly SemaphoreSlim admission=new(2);
    private readonly object rateGate=new();
    private long next,window=Environment.TickCount64;
    private int attempts,active,peak,listening,disposed;
    internal bool Listening=>Volatile.Read(ref listening)>0&&Volatile.Read(ref disposed)==0;
    internal int Active=>Volatile.Read(ref active);
    internal int Peak=>Volatile.Read(ref peak);
    internal Task Completion {get;}
    internal MobileListener(int port,string code,Func<X509Certificate2> certificate,IPAddress address,MobileListenerOptions? options,
        Func<PeerConnection,CancellationToken,Task> serve,Action<MobileEvent,Exception?,int> report,CancellationToken owner,PoolBoundary.Binding[]? approvedBindings=null)
    {
        stop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        options??=new();
        Completion=Task.Run(async()=>{
            X509Certificate2? cert=null;
            try {
                var delay=options.Retry;
                while(!stop.IsCancellationRequested)try {
                    cert=certificate();
                    bool physical=address.Equals(IPAddress.Any);
                    var bindings=physical?approvedBindings??throw new IOException("No approved listener bindings."):null;
                    IReadOnlyList<IPAddress> addresses=physical?bindings!.Select(b=>b.Address).ToArray():
                        options.Addresses?.Invoke()??new[]{address};
                    if(!physical && addresses.Any(a=>!IPAddress.IsLoopback(a)))throw new IOException("Invalid fixture binding.");
                    if(addresses.Count==0){report(MobileEvent.NoPrivateAddress,null,0);cert.Dispose();cert=null;}
                    else {await Task.WhenAll(addresses.Select(a=>Listen(a,cert,bindings?.Single(b=>b.Address.Equals(a))))).ConfigureAwait(false);break;}
                    await Task.Delay(delay,stop.Token).ConfigureAwait(false);delay=TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds*2,options.MaxRetry.TotalMilliseconds));
                }catch(OperationCanceledException)when(stop.IsCancellationRequested){break;}
                catch(Exception e){report(MobileEvent.ListenerFault,e,Active);cert?.Dispose();cert=null;await Task.Delay(delay,stop.Token).ConfigureAwait(false);delay=TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds*2,options.MaxRetry.TotalMilliseconds));}
            }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
            finally {
                foreach(var socket in sockets.Values)socket.Dispose();
                try{await Task.WhenAll(jobs.Values).ConfigureAwait(false);}catch(Exception){}
                cert?.Dispose();admission.Dispose();stop.Dispose();
            }

            async Task Listen(IPAddress ip,X509Certificate2 certificateValue,PoolBoundary.Binding? binding)
            {
                var delay=options.Retry;
                while(!stop.IsCancellationRequested) {
                    var listener=new TcpListener(ip,port){ExclusiveAddressUse=true};bool bound=false;
                    try {
                        report(MobileEvent.ListenerStarting,null,Active);options.Start(listener);bound=true;Interlocked.Increment(ref listening);
                        using var registration=stop.Token.Register(listener.Stop);
                        report(MobileEvent.ListenerReady,null,Active);delay=options.Retry;
                        while(!stop.IsCancellationRequested) {
                            var socket=await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);
                            foreach(var done in jobs.Where(j=>j.Value.IsCompleted))jobs.TryRemove(done.Key,out _);
                            bool allowed;
                            lock(rateGate){long now=Environment.TickCount64;if(now-window>=1000){window=now;attempts=0;}allowed=attempts++<8;}
                            if(!allowed){socket.Dispose();if(attempts==9)report(MobileEvent.AdmissionRate,null,Active);continue;}
                            if(!admission.Wait(0)){socket.Dispose();report(MobileEvent.AdmissionBusy,null,Active);continue;}
                            long id=Interlocked.Increment(ref next);sockets[id]=socket;
                            int count=Interlocked.Increment(ref active);SetPeak(count);
                            // Do not supply a scheduling cancellation token: every admitted
                            // socket must execute its finally, including cancellation races.
                            jobs[id]=Task.Run(async()=>{
                                bool authenticated=false;
                                try {
                                    using var accepted=socket;
                                    if(binding!=null)PoolBoundary.CheckPeer(socket,binding);
                                    using(var connection=await PeerConnection.Authenticate(socket,true,code,certificateValue,stop.Token,MobileWire.MaxBytes).ConfigureAwait(false)) {
                                        authenticated=true;await serve(connection,stop.Token).ConfigureAwait(false);report(MobileEvent.SessionClosed,null,Active);
                                    }
                                }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
                                catch(Exception e){report(authenticated?(e is EndOfStreamException?MobileEvent.SessionClosed:MobileEvent.SessionFault):(e is OperationCanceledException?MobileEvent.AuthenticationTimeout:MobileEvent.AuthenticationFailed),e,Active);}
                                finally{sockets.TryRemove(id,out _);socket.Dispose();Interlocked.Decrement(ref active);admission.Release();}
                            });
                        }
                    }catch(Exception e)when(stop.IsCancellationRequested&&(e is OperationCanceledException or SocketException or ObjectDisposedException)){break;}
                    catch(Exception e){report(MobileEvent.ListenerFault,e,Active);}
                    finally{if(bound)Interlocked.Decrement(ref listening);listener.Stop();}
                    if(!stop.IsCancellationRequested){await Task.Delay(delay,stop.Token).ConfigureAwait(false);delay=TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds*2,options.MaxRetry.TotalMilliseconds));}
                }
            }
        });
    }
    private void SetPeak(int value){int current;do{current=Volatile.Read(ref peak);if(value<=current)return;}while(Interlocked.CompareExchange(ref peak,value,current)!=current);}
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        // Cancellation/SSPI/socket callbacks must never block the caller's UI.
        _=Task.Run(()=>{try{stop.Cancel();foreach(var socket in sockets.Values)socket.Dispose();}catch(ObjectDisposedException){}});
    }
}
