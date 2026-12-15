using System.Runtime.InteropServices;

namespace DeskBridge;

// The broker STA remains the sole queue consumer and owner of all input state.
// This second STA may submit one wheel. It never dequeues, advances a lease or releases input.
internal sealed class WheelSender
{
    [DllImport("user32.dll", EntryPoint="PostThreadMessageW")]
    private static extern bool PostThreadMessage(uint threadId,uint message,nuint wParam,nint lParam);
    private readonly Thread thread;
    private readonly object lifetime=new();
    private readonly TaskCompletionSource<Control> ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int busy, retiring, messageThreadId;
    internal WheelSender()
    {
        thread=new Thread(Run){IsBackground=true,Name="DeskBridge local wheel submission"};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }
    private void Run()
    {
        try {
            using var window=new Control();
            _=window.Handle;
            // Publish only after the message queue exists. Either Stop sees the thread
            // or the new thread sees the prior stop before entering its message loop.
            lock(lifetime)messageThreadId=FlightRecorder.GetCurrentThreadId();
            ready.SetResult(window);
            try {if(Volatile.Read(ref retiring)==0)Application.Run();}
            finally {lock(lifetime)messageThreadId=0;}
        }catch(Exception e){ready.TrySetException(e);}
    }
    internal async Task<T> Submit<T>(Func<T> operation)
    {
        if(Interlocked.Exchange(ref busy,1)!=0)throw new InvalidOperationException("Overlapping local wheel submission");
        try {
            Control target=await ready.Task.ConfigureAwait(false);
            var completion=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            target.BeginInvoke((Action)(()=>{
                if(Volatile.Read(ref retiring)!=0){completion.TrySetCanceled();return;}
                try {completion.SetResult(operation());}
                catch(Exception e){completion.SetException(e);}
            }));
            return await completion.Task.ConfigureAwait(false);
        }finally{Volatile.Write(ref busy,0);}
    }
    internal void RequestStop()
    {
        Interlocked.Exchange(ref retiring,1);
        lock(lifetime){
            if(messageThreadId!=0)PostThreadMessage((uint)messageThreadId,0x0012,0,0); // WM_QUIT
        }
    }
    internal bool JoinedWithin(int milliseconds)=>thread.Join(milliseconds);
}
