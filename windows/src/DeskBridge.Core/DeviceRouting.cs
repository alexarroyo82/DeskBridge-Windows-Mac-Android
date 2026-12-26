namespace DeskBridge.Core;

public static class DeviceSlots
{
    public const string Desktop="Desktop", Surface="Surface", Mac="Mac";
    public static bool Client(string value)=>value is Surface or Mac;
}

public sealed record RemoteRegion(string Device,DisplayInfo Display,Box Map);

// A bounded three-computer layout, using the existing Box/Portal math.
public static class DeviceEdges
{
    public static bool Touches(Box a,Box b)=>
        Math.Min(a.Bottom,b.Bottom)-Math.Max(a.Y,b.Y)>=32&&(Math.Abs(a.Right-b.X)<2||Math.Abs(b.Right-a.X)<2)||
        Math.Min(a.Right,b.Right)-Math.Max(a.X,b.X)>=32&&(Math.Abs(a.Bottom-b.Y)<2||Math.Abs(b.Bottom-a.Y)<2);
    public static bool Cross(Box from,Box to,Vec next,Vec delta,out Vec entry)
    {
        entry=next;
        if(!Touches(from,to))return false;
        if(Math.Abs(from.Right-to.X)<2&&delta.X>0&&next.X>=from.Right&&next.Y>=to.Y&&next.Y<to.Bottom)entry=new(to.X+3,Math.Clamp(next.Y,to.Y+2,to.Bottom-3));
        else if(Math.Abs(from.X-to.Right)<2&&delta.X<0&&next.X<from.X&&next.Y>=to.Y&&next.Y<to.Bottom)entry=new(to.Right-4,Math.Clamp(next.Y,to.Y+2,to.Bottom-3));
        else if(Math.Abs(from.Bottom-to.Y)<2&&delta.Y>0&&next.Y>=from.Bottom&&next.X>=to.X&&next.X<to.Right)entry=new(Math.Clamp(next.X,to.X+2,to.Right-3),to.Y+3);
        else if(Math.Abs(from.Y-to.Bottom)<2&&delta.Y<0&&next.Y<from.Y&&next.X>=to.X&&next.X<to.Right)entry=new(Math.Clamp(next.X,to.X+2,to.Right-3),to.Bottom-4);
        else return false;
        return true;
    }
    public static bool Reachable(IReadOnlyList<Box> hosts,IReadOnlyList<RemoteRegion> remotes,Func<Box,bool>? exposed=null)
    {
        var reached=new HashSet<int>();
        for(int pass=0;pass<remotes.Count;pass++)for(int i=0;i<remotes.Count;i++)
            if((exposed?.Invoke(remotes[i].Map)??hosts.Any(h=>Touches(h,remotes[i].Map)))||reached.Any(j=>Touches(remotes[j].Map,remotes[i].Map)))reached.Add(i);
        return reached.Count==remotes.Count;
    }
}
