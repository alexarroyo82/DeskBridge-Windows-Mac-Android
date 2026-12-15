using System.Net;

namespace DeskBridge;

internal static class PoolBoundaryQualification
{
    // All inputs are literal policy facts. No fixture adapter, socket or listener is installed.
    internal static void Run(Action<string,bool> check)
    {
        string[] none=[];
        var granted=true;
        check("Retirement during the external policy read fences its result",
            !PoolGrant.HasAuthority(()=>granted,()=>{granted=false;return true;}));
        check("A retired generation cannot start a policy query",
            !PoolGrant.HasAuthority(()=>false,()=>throw new InvalidOperationException()));
        check("Effective private firewall covers the selected adapter",
            PoolBoundary.FirewallApplies(1,none,"Ethernet")&&
            PoolBoundary.FirewallApplies(1,new[]{"Wi-Fi"},"Ethernet"));
        check("Disabled, unknown and excluded firewall states deny",
            !PoolBoundary.FirewallApplies(0,none,"Ethernet")&&
            !PoolBoundary.FirewallApplies(2,none,"Ethernet")&&
            !PoolBoundary.FirewallApplies(1,new[]{"Wi-Fi","ETHERNET"},"Ethernet"));
        check("Ambiguous adapter identities and exclusion values deny",
            !PoolBoundary.FirewallApplies(1,none,"")&&
            !PoolBoundary.FirewallApplies(1,null,"Ethernet")&&
            !PoolBoundary.FirewallApplies(1,"invalid","Ethernet")&&
            !PoolBoundary.FirewallApplies(1,new[]{"*"},"Ethernet"));
        check("Only direct routes with the on-link next hop qualify",
            PoolBoundary.DirectRoute(3,0)&&!PoolBoundary.DirectRoute(4,0)&&
            !PoolBoundary.DirectRoute(3,1)&&!PoolBoundary.DirectRoute(0,0));
        var local=IPAddress.Parse("192.168.43.7");
        var remote=IPAddress.Parse("192.168.43.8");
        var approved=new PoolBoundary(local,remote,"fixture-adapter-a");
        check("Changed adapter or peer invalidates an existing boundary",
            approved.Matches(approved)&&!approved.Matches(approved with {Adapter="fixture-adapter-b"})&&
            !approved.Matches(approved with {Remote=IPAddress.Parse("192.168.43.9")}));
        check("Private-to-public profile changes deny",PoolBoundary.PrivateProfiles([1])&&!PoolBoundary.PrivateProfiles([0]));
        bool DeniedBeforeRouteLookup(IPAddress source,IPAddress peer)
        {
            try{PoolBoundary.Inspect(source,peer);return false;}
            catch(IOException){return true;}
        }
        check("IPv6 and mapped IPv6 endpoints deny at admission",
            DeniedBeforeRouteLookup(IPAddress.IPv6Loopback,remote)&&
            DeniedBeforeRouteLookup(local,IPAddress.Parse("fd00::8"))&&
            DeniedBeforeRouteLookup(local,remote.MapToIPv6()));
    }
}
