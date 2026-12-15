namespace DeskBridge;

internal static class DeskBridgeIcon
{
    internal static Icon Window {get;}=Load();

    private static Icon Load()
    {
        using var resource=typeof(DeskBridgeIcon).Assembly.GetManifestResourceStream("DeskBridge.ApplicationIcon")!;
        return new Icon(resource);
    }
}
