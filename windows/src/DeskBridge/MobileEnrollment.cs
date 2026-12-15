using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using DeskBridge.Core;
using QRCoder;

namespace DeskBridge;

// One window, one ephemeral endpoint, one authenticated claimant. Only the UI
// can authorize disclosure of the normal mobile credential.
internal sealed class MobileInvitation : IDisposable
{
    private readonly TcpListener listener;
    private readonly CancellationTokenSource lifetime;
    private readonly object gate=new();
    private Task? cancellation;
    private int claimed;
    internal readonly string Secret;
    internal readonly long Expires;
    internal int Port=>((IPEndPoint)listener.LocalEndpoint).Port;
    internal MobileInvitation(IPAddress local,string pin,TimeSpan? validFor=null){
        var duration=validFor??TimeSpan.FromMinutes(2);
        if(duration<=TimeSpan.Zero||duration>TimeSpan.FromMinutes(2))throw new ArgumentOutOfRangeException(nameof(validFor));
        lifetime=new(duration);Expires=DateTimeOffset.UtcNow.Add(duration).ToUnixTimeSeconds();
        Secret=Pairing.Create(pin);
        listener=new(local,0){ExclusiveAddressUse=true};listener.Start(1);
    }
    internal string Encode(IPAddress ip,int mobilePort)=>string.Join("|","DeskBridge-Join/1",ip,Port,mobilePort,Expires,Secret);
    internal async Task Serve(X509Certificate2 certificate,Action<TcpClient> verify,Func<string,IPAddress,CancellationToken,Task<Packet>> approve){
        using(certificate)try{
            var token=lifetime.Token;
            while(!token.IsCancellationRequested){
                using var socket=await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                try{
                    verify(socket);
                    using var peer=await PeerConnection.Authenticate(socket,true,Secret,certificate,token,1024).ConfigureAwait(false);
                    if(Interlocked.Exchange(ref claimed,1)!=0)throw new IOException("Invitation consumed.");
                    listener.Stop();
                    await peer.EnrollMobile(async id=>{
                        var answer=await approve(id,peer.RemoteAddress,token).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        verify(socket);
                        return answer;
                    },token).ConfigureAwait(false);
                    return;
                }catch(Exception e)when(claimed==0 && !token.IsCancellationRequested && e is AuthenticationException or IOException or OperationCanceledException or FormatException){}
            }
        }finally{listener.Stop();await CancelLifetime().ConfigureAwait(false);lifetime.Dispose();}
    }
    private Task CancelLifetime(){lock(gate)return cancellation??=lifetime.CancelAsync();}
    public void Dispose(){_=CancelLifetime();listener.Stop();}
}

internal sealed partial class HostEngine
{
    internal static void ApproveIdentity(Settings profile,string identity,Action persist){
        if(!Guid.TryParseExact(identity,"D",out _) || profile.MobileIdentity.Length!=0 && profile.MobileIdentity!=identity)
            throw new IOException("Controller identity changed.");
        if(profile.MobileIdentity.Length!=0)return;
        profile.MobileIdentity=identity;
        try{persist();}catch{profile.MobileIdentity="";throw;}
    }
    private Form? pairingWindow;
    internal void PairMobile(){
        if(pairingWindow is {IsDisposed:false}){pairingWindow.Activate();return;}
        if(Paused||!SharingLease()||mobileListener?.Listening!=true||mobileBindings is not {Length:>0})
            throw new IOException("Enable Mobile and connect the Host on a private LAN first.");
        var bindings=mobileBindings;
        var cert=settings.HostCertificate();
        var binding=bindings[0];
        // Prefer the active controller's local interface on multi-homed Hosts.
        if(mobile is {Retired:false} current)binding=bindings.FirstOrDefault(b=>b.Address.Equals(current.Connection.LocalAddress))??binding;
        MobileInvitation invite;
        try{invite=new(binding.Address,PeerConnection.Fingerprint(cert));}catch{cert.Dispose();throw;}
        var owner=mobileNetwork;
        string pairingAtStart=settings.MobilePairingCode;
        var form=new Form{Text="Pair Mobile Device",ClientSize=new Size(420,510),StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,MaximizeBox=false};
        pairingWindow=form;
        var label=new Label{Dock=DockStyle.Top,Height=55,TextAlign=ContentAlignment.MiddleCenter,Text="Scan this invitation with DeskBridge Mobile. It expires in two minutes."};
        using var qr=QRCodeGenerator.GenerateQrCode(invite.Encode(binding.Address,mobilePort),QRCodeGenerator.ECCLevel.M);
        using var encoder=new PngByteQRCode(qr);
        using var png=new MemoryStream(encoder.GetGraphic(6));
        using var decoded=Image.FromStream(png);
        var picture=new PictureBox{Dock=DockStyle.Fill,Image=new Bitmap(decoded),SizeMode=PictureBoxSizeMode.Zoom};
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true};
        var allow=new Button{Text="Approve device",AutoSize=true,Enabled=false};
        var cancel=new Button{Text="Cancel",AutoSize=true};buttons.Controls.AddRange([allow,cancel]);
        form.Controls.Add(picture);form.Controls.Add(label);form.Controls.Add(buttons);
        var response=new TaskCompletionSource<Packet>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? identity=null;
        bool Current()=>!form.IsDisposed&&!disposed&&!Paused&&os.Interactive()&&mobileNetwork==owner&&SharingLease()&&settings.MobilePairingCode==pairingAtStart&&DateTimeOffset.UtcNow.ToUnixTimeSeconds()<invite.Expires;
        allow.Click+=(_,_)=>{
            if(!Current()||identity==null||settings.MobileIdentity.Length!=0&&settings.MobileIdentity!=identity){form.Close();return;}
            try{
                ApproveIdentity(settings,identity,settings.Save);
                allow.Enabled=false;
                response.TrySetResult(new(){Kind="enrolled-mobile",Text=pairingAtStart,Code=mobilePort,Id=identity});
            }catch{form.Close();}
        };
        cancel.Click+=(_,_)=>form.Close();
        var timer=new System.Windows.Forms.Timer{Interval=500};
        timer.Tick+=(_,_)=>{if(!Current()){form.Close();return;}form.Text=$"Pair Mobile Device · {invite.Expires-DateTimeOffset.UtcNow.ToUnixTimeSeconds()} s remaining";};
        form.FormClosed+=(_,_)=>{timer.Dispose();response.TrySetCanceled();invite.Dispose();picture.Image?.Dispose();pairingWindow=null;};
        form.Show(Form.ActiveForm??view);timer.Start();
        async Task Wait(){
            try{
                await Task.Run(()=>invite.Serve(cert,socket=>PoolBoundary.CheckPeer(socket,binding),(id,address,token)=>{
                    form.BeginInvoke(()=>{
                        if(!Current()||token.IsCancellationRequested){form.Close();return;}
                        if(settings.MobileIdentity.Length!=0&&settings.MobileIdentity!=id){
                            label.Text="Another controller is paired. Cancel and revoke it explicitly before pairing a replacement.";response.TrySetCanceled();return;
                        }
                        identity=id;label.Text=$"Approve controller {id[..8]} from {address}? Compare the ID on your phone.";allow.Enabled=true;
                    });
                    return response.Task;
                }));
            }catch(Exception e)when(e is IOException or SocketException or OperationCanceledException or InvalidOperationException or AuthenticationException){}
            finally{if(!form.IsDisposed)form.Close();}
        }
        _=Wait();
    }
}
