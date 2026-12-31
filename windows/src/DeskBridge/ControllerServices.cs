using DeskBridge.Core;

namespace DeskBridge;

// Production Win32 dependencies; isolated pipeline tests supply private stores
// and a controlled paste receiver. Tests never install hooks or touch WinSta0.
internal sealed class ControllerServices
{
    internal bool NativeInput {get;init;}=true;
    internal InputEnvironment? Input {get;init;}
    internal bool SyntheticRecovery {get;init;}
    internal LifecycleWorker? Lifecycle {get;init;}
    internal System.Net.IPAddress ListenAddress {get;init;}=System.Net.IPAddress.Any;
    internal string ClientSlot {get;init;}=DeviceSlots.Surface;
    internal string ClientProfile {get;init;}=Guid.NewGuid().ToString(); // C# Mac surrogate only.
    internal InputInjector? Injector {get;init;}
    internal Func<List<DisplayInfo>> Displays {get;init;}=Native.Displays;
    internal Func<uint> Sequence {get;init;}=Native.GetClipboardSequenceNumber;
    internal Func<nint,bool> Owns {get;init;}=WindowsClipboard.OwnedBy;
    internal Func<nint,ClipboardSnapshot?> Read {get;init;}=WindowsClipboard.Read;
    internal Func<uint,ClipboardReadResult?>? BackgroundClipboardRead {get;init;}
    internal Action<Settings>? PersistPeerLayout {get;init;}
    internal CommunicationCounters? CommunicationTrace {get;init;}
    internal Action<nint,ClipboardContent> Write {get;init;}=WindowsClipboard.Write;
    internal Func<nint,string,uint,bool> ClearScreenshot {get;init;}=WindowsClipboard.ClearScreenshot;
    internal Func<bool> Interactive {get;init;}=Native.InteractiveDesktop;
    internal Func<BatchFocus,DisplayInfo,bool> OnDisplay {get;init;}=BatchEnvironment.OnDisplay;
    internal Action<int> Page {get;init;}=Native.PageKey;
    internal Action<ShortcutAction> Keys {get;init;}=Native.ShortcutKeys;
    internal Func<BatchFocus> Focus {get;init;}=BatchEnvironment.Focus;
    internal Func<Box,ClipboardPicture> Capture {get;init;}=ShortcutActions.Capture;
    internal string? VaultRoot {get;init;}
    internal MobileListenerOptions? MobileNetwork {get;init;}
    internal BatchServices? Batch {get;set;}
    internal bool Remote {get;set;}
}
