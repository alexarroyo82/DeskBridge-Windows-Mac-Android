using DeskBridge.Core;
namespace DeskBridge;

internal sealed partial class HostEngine
{
    private void RevokeMobileGrant(GrantReason reason){
        var s=mobile;
        if(s==null)return;
        s.PickerOnce=false;
        bool offered=Volatile.Read(ref s.FileGrant)!=null;
        s.RevokeGrant(reason);
        if(offered&&!s.Retired&&s.Connection.Connected)s.Send(new(){Kind="mobile-pool-offer"});
    }
}
