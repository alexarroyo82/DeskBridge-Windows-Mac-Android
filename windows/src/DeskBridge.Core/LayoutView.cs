namespace DeskBridge.Core;

// View coordinates are already normalized by the Host. Receivers never use
// this packet as input-routing geometry or save it to their settings.
public sealed record LayoutDisplay(string Device, DisplayInfo Display, Box Map, bool Available);

public static class LayoutView
{
    public const int Version = 1;
    public const int IdentifyVersion = 1;

    public static string Badge(string device,int number)=>device switch {
        DeviceSlots.Surface=>"S",
        DeviceSlots.Mac=>"M"+number,
        _=>number.ToString(System.Globalization.CultureInfo.InvariantCulture)
    };

    public static bool Valid(LayoutDisplay[]? displays)
    {
        if (displays is not { Length: >= 1 and <= 33 }) return false;
        var ids = new HashSet<(string, string)>();
        int desktop = 0, surface = 0, mac = 0;
        foreach (var item in displays)
        {
            if (item?.Display is not { Id.Length: > 0 and <= 256, Name.Length: <= 256 } display ||
                display.Bounds?.Valid != true || display.DpiX is not (>= 48 and <= 960) ||
                display.DpiY is not (>= 48 and <= 960) || !ids.Add((item.Device, display.Id)) ||
                item.Map is not { Width: > 0 and <= 100000, Height: > 0 and <= 100000 } map ||
                !(Math.Abs(map.X) < 200000 && Math.Abs(map.Y) < 200000))
                return false;
            switch (item.Device)
            {
                case DeviceSlots.Desktop: desktop++; break;
                case DeviceSlots.Surface: surface++; break;
                case DeviceSlots.Mac: mac++; break;
                default: return false;
            }
        }
        return desktop is >= 1 and <= 16 && surface <= 1 && mac <= 16;
    }
}
