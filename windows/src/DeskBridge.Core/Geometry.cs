namespace DeskBridge.Core;

public readonly record struct Vec(double X, double Y);
public sealed record Box(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public bool Contains(Vec p) => p.X >= X && p.X < Right && p.Y >= Y && p.Y < Bottom;
    public bool Overlaps(Box b) => X < b.Right - 1 && Right > b.X + 1 && Y < b.Bottom - 1 && Bottom > b.Y + 1;
    public bool Valid => double.IsFinite(X) && double.IsFinite(Y) && Width is >= 100 and <= 32768 && Height is >= 100 and <= 32768 && Math.Abs(X) < 100000 && Math.Abs(Y) < 100000;
}
public sealed record DisplayInfo(string Id, string Name, Box Bounds, double DpiX, double DpiY, bool Primary);
public sealed record Placement(string Id, Box Map);
public enum Edge { Left, Right, Top, Bottom }
public sealed record Portal(DisplayInfo Local, Box LocalMap, Box RemoteMap, Edge Edge, double Start, double End, string Target="Surface", string? RemoteDisplayId=null)
{
    public bool Vertical => Edge is Edge.Left or Edge.Right;
    public bool AtEdge(Vec physical, Vec delta)
    {
        var b = Local.Bounds;
        // A point on a different physical monitor cannot enter this portal.
        if (!b.Contains(physical)) return false;
        double along = Vertical ? LocalMap.Y + (physical.Y - b.Y) * (LocalMap.Height / b.Height) : LocalMap.X + (physical.X - b.X) * (LocalMap.Width / b.Width);
        if (along < Start || along >= End) return false;
        return Edge switch {
            Edge.Left => physical.X <= b.X + 1 && delta.X < 0,
            Edge.Right => physical.X >= b.Right - 2 && delta.X > 0,
            Edge.Top => physical.Y <= b.Y + 1 && delta.Y < 0,
            _ => physical.Y >= b.Bottom - 2 && delta.Y > 0
        };
    }
    public bool TryEntryPoint(Vec origin, Vec sample, Vec delta, out Vec point)
    {
        point = sample;
        var bounds = Local.Bounds;
        if (!bounds.Contains(sample)) {
            // A fast move can skip the last pixel. Only accept an edge that
            // the segment actually crosses from inside this physical monitor.
            if (!bounds.Contains(origin)) return false;
            double boundary = Edge switch {
                Edge.Left => bounds.X, Edge.Right => bounds.Right,
                Edge.Top => bounds.Y, _ => bounds.Bottom
            };
            double normal = Vertical ? delta.X : delta.Y;
            if (normal == 0) return false;
            double fraction = (boundary - (Vertical ? origin.X : origin.Y)) / normal;
            if (fraction < 0 || fraction > 1) return false;
            point = Vertical
                ? new(Edge == Edge.Right ? bounds.Right - 1 : bounds.X, origin.Y + fraction * delta.Y)
                : new(origin.X + fraction * delta.X, Edge == Edge.Bottom ? bounds.Bottom - 1 : bounds.Y);
        }
        return AtEdge(point, delta);
    }
    public Vec Enter(Vec physical)
    {
        double x = LocalMap.X + (physical.X - Local.Bounds.X) * (LocalMap.Width / Local.Bounds.Width);
        double y = LocalMap.Y + (physical.Y - Local.Bounds.Y) * (LocalMap.Height / Local.Bounds.Height);
        return Edge switch {
            Edge.Left => new(RemoteMap.Right - 4, Math.Clamp(y, RemoteMap.Y + 2, RemoteMap.Bottom - 3)),
            Edge.Right => new(RemoteMap.X + 3, Math.Clamp(y, RemoteMap.Y + 2, RemoteMap.Bottom - 3)),
            Edge.Top => new(Math.Clamp(x, RemoteMap.X + 2, RemoteMap.Right - 3), RemoteMap.Bottom - 4),
            _ => new(Math.Clamp(x, RemoteMap.X + 2, RemoteMap.Right - 3), RemoteMap.Y + 3)
        };
    }
    public bool Returns(Vec p, Vec delta)
    {
        double along = Vertical ? p.Y : p.X;
        if (along < Start || along >= End) return false;
        return Edge switch {
            Edge.Left => p.X >= RemoteMap.Right && delta.X > 0,
            Edge.Right => p.X < RemoteMap.X && delta.X < 0,
            Edge.Top => p.Y >= RemoteMap.Bottom && delta.Y > 0,
            _ => p.Y < RemoteMap.Y && delta.Y < 0
        };
    }
    public Vec ReturnPosition(Vec p)
    {
        var b = Local.Bounds;
        double x = Math.Clamp(b.X + (p.X - LocalMap.X) * (b.Width / LocalMap.Width), b.X + 10, b.Right - 11);
        double y = Math.Clamp(b.Y + (p.Y - LocalMap.Y) * (b.Height / LocalMap.Height), b.Y + 10, b.Bottom - 11);
        return Edge switch { Edge.Left => new(b.X + 10, y), Edge.Right => new(b.Right - 11, y), Edge.Top => new(x, b.Y + 10), _ => new(x, b.Bottom - 11) };
    }
}
public static class Layout
{
    public static List<Portal> Portals(IReadOnlyList<DisplayInfo> locals, IReadOnlyList<Placement> placements, Box remote)
    {
        var result = new List<Portal>();
        foreach (var local in locals) {
            var m = placements.FirstOrDefault(p => p.Id == local.Id)?.Map ?? local.Bounds;
            double ys = Math.Max(m.Y, remote.Y), ye = Math.Min(m.Bottom, remote.Bottom);
            double xs = Math.Max(m.X, remote.X), xe = Math.Min(m.Right, remote.Right);
            if (ye - ys >= 32) {
                if (Math.Abs(m.Right - remote.X) < 2) result.Add(new(local, m, remote, Edge.Right, ys, ye));
                if (Math.Abs(m.X - remote.Right) < 2) result.Add(new(local, m, remote, Edge.Left, ys, ye));
            }
            if (xe - xs >= 32) {
                if (Math.Abs(m.Bottom - remote.Y) < 2) result.Add(new(local, m, remote, Edge.Bottom, xs, xe));
                if (Math.Abs(m.Y - remote.Bottom) < 2) result.Add(new(local, m, remote, Edge.Top, xs, xe));
            }
        }
        return result;
    }
    public static Box Snap(Box remote, IEnumerable<Box> locals)
    {
        var boxes = locals.ToArray();
        var candidates = boxes.SelectMany(b => new[] {
            remote with { X = b.Right, Y = Math.Clamp(remote.Y, b.Y - remote.Height + 64, b.Bottom - 64) },
            remote with { X = b.X - remote.Width, Y = Math.Clamp(remote.Y, b.Y - remote.Height + 64, b.Bottom - 64) },
            remote with { Y = b.Bottom, X = Math.Clamp(remote.X, b.X - remote.Width + 64, b.Right - 64) },
            remote with { Y = b.Y - remote.Height, X = Math.Clamp(remote.X, b.X - remote.Width + 64, b.Right - 64) }
        }).Where(c => !boxes.Any(c.Overlaps)).OrderBy(c => Math.Pow(c.X-remote.X,2)+Math.Pow(c.Y-remote.Y,2));
        return candidates.FirstOrDefault() ?? remote;
    }
    public static Vec Normalize(Vec p, Box map) => new(Math.Clamp((p.X-map.X)/(map.Width-1),0,1),Math.Clamp((p.Y-map.Y)/(map.Height-1),0,1));
    public static Vec Denormalize(Vec p, Box physical) => new(physical.X+Math.Clamp(p.X,0,1)*(physical.Width-1),physical.Y+Math.Clamp(p.Y,0,1)*(physical.Height-1));
}
