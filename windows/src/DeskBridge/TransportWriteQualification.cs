using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    private static async Task<object> QualifyTransportWrite()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token=deadline.Token;
        using var rsa=RSA.Create(2048);
        using var generated=new CertificateRequest("CN=DeskBridge disposable transport",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1),DateTimeOffset.UtcNow.AddHours(1));
        using var certificate=PeerConnection.LoadCertificate(generated.Export(X509ContentType.Pfx));
        string pairing=Pairing.Create(PeerConnection.Fingerprint(certificate));
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Server.ReceiveBufferSize=4096;
        listener.Start();
        using var tcp=new TcpClient {SendBufferSize=4096};
        await tcp.ConnectAsync(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port,token);
        using var accepted=await listener.AcceptTcpClientAsync(token);
        var connecting=PeerConnection.Authenticate(tcp,false,pairing,null,token);
        // Complete mutual authentication but never read application data.
        using var unread=await PeerConnection.Authenticate(accepted,true,pairing,certificate,token);
        using var sender=await connecting;
        int permitted=1;
        var run=sender.Run(_=>Task.CompletedTask,token,lease:()=>Volatile.Read(ref permitted)==1);
        var payload=new Packet{Kind="image-chunk",Text=new string('A',64*1024)};
        var writers=Enumerable.Range(0,16).Select(_=>sender.SendBulkAsync(payload,token)).ToArray();
        await Task.Delay(300,token);
        int waiting=writers.Count(task=>!task.IsCompleted);
        Expect(waiting>0&&!run.IsCompleted&&sender.Connected,"The unread TCP connection did not backpressure the DeskBridge writer");
        var timer=Stopwatch.StartNew();
        Interlocked.Exchange(ref permitted,0);
        string reason="none";
        try {await run.WaitAsync(TimeSpan.FromSeconds(3),token);}
        catch(IOException e) {reason=e.Message;}
        var sent=await Task.WhenAll(writers).WaitAsync(TimeSpan.FromSeconds(2),token);
        Expect(!sender.Connected&&reason=="Sharing lease retired"&&sent.Contains(false),"Transport or queued sends did not retire after lease revocation");
        return new{PendingEnqueues=waiting,Unsent=sent.Count(success=>!success),RetireMs=timer.Elapsed.TotalMilliseconds,Reason=reason};
    }
}
