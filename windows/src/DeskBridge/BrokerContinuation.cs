using System.Runtime.InteropServices;

namespace DeskBridge;

// Owned and destroyed by the broker STA. A successor is a separate Windows
// message, so it cannot run in the current WinForms BeginInvoke callback drain.
internal sealed class BrokerContinuation : NativeWindow, IDisposable
{
    private const int ResumeMessage = 0x8000 + 73;
    private readonly Action service;
    private bool pending;

    internal BrokerContinuation(Action service)
    {
        this.service = service;
        CreateHandle(new CreateParams { Parent = new nint(-3) });
    }

    internal void Request()
    {
        if (!pending) pending = PostMessage(Handle, ResumeMessage, 0, 0);
        // On post failure, the ordinary timer and the independent wake remain armed.
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg != ResumeMessage) { base.WndProc(ref message); return; }
        if (!pending) return;
        pending = false;
        service();
    }

    public void Dispose() => DestroyHandle();

    [DllImport("user32.dll", EntryPoint="PostMessageW")]
    private static extern bool PostMessage(nint window, int message, nint wParam, nint lParam);
}
