using System.Runtime.InteropServices;
using DeskBridge.Core;

namespace DeskBridge;

internal static class TrayFeatureTests
{
    internal static void Run(Action<string,Action> test,string previews)
    {
        static void Check(bool value) {if(!value)throw new Exception("Tray assertion failed");}
        test("One projection excludes pending failed and recovery entries from every displayed count",()=> {
            var state=new CollectionState {Entries=[new(){State="Captured"},new(){State="Pending"},new(){State="Failed"}],Recovery=new(){Entries=[new(){State="Captured"}]}};
            var count=CollectionCounter.From(state);Check(count.Captured==1&&count.Pending==1&&count.Failed==1&&count.Label.Contains("1/15")&&count.Tooltip("Connected").Contains("1/15"));
        });
        test("Settings and tray projection update immediately on capture clear and restore without tray registration",()=> {
            using var form=new SettingsForm(new(),true);var updates=new List<int>();form.TrayUpdated=updates.Add;
            var state=new CollectionState();form.CollectionChanged(state,"Fresh",false);
            state.Entries.Add(new(){State="Pending"});form.CollectionChanged(state,"Pending",false);
            state.Entries[0].State="Captured";form.CollectionChanged(state,"Captured",false);
            state.Entries.Clear();form.CollectionChanged(state,"Cleared",false);
            state.Entries.Add(new(){State="Captured"});state.Origin="Recovery";form.CollectionChanged(state,"Restored",false);
            Check(updates.SequenceEqual(new[]{0,0,1,0,1})&&form.CounterForTest.Label.Contains("restored recovery"));
        });
        Directory.CreateDirectory(previews);
        foreach(int size in new[]{16,20,24,32,40,48})test($"Numeric icon renders all 0–15 counts at {size}px",()=> {
            using var sheet=new Bitmap(size*16,size);
            using var graphics=Graphics.FromImage(sheet);
            for(int n=0;n<=15;n++) {using var bitmap=TrayCounter.Render(n,size);int white=0;for(int y=2;y<size-2;y++)for(int x=2;x<size-2;x++){var p=bitmap.GetPixel(x,y);if(p.R>180&&p.G>180&&p.B>180)white++;}Check(white>3);graphics.DrawImageUnscaled(bitmap,n*size,0);}
            sheet.Save(Path.Combine(previews,$"counts-{size}px.png"));
        });
        test("Icon updates reuse current instance value and release handles including failed assignments",()=> {
            using var tracker=new TrayCounter();int assigned=0;tracker.Update(0,96,_=>assigned++);int baseline=GetGuiResources(System.Diagnostics.Process.GetCurrentProcess().Handle,1);
            Check(!tracker.Update(0,96,_=>assigned++));
            for(int i=0;i<300;i++)tracker.Update(i%16,96,_=>assigned++);
            Check(assigned==300&&tracker.RenderCount==300); // first repeated zero is reused
            try {tracker.Update(15,192,_=>throw new IOException("controlled sink failure"));throw new Exception("Expected failure");}catch(IOException){}
            Check(GetGuiResources(System.Diagnostics.Process.GetCurrentProcess().Handle,1)<=baseline+3);
            tracker.Dispose();tracker.Dispose();
            try {tracker.Update(0,96,_=>{});throw new Exception("Disposed tracker accepted update");}catch(ObjectDisposedException){}
        });
        test("Tooltip remains concise and preserves disconnected plus restored count state",()=> {
            string text=new CollectionCounter(15,0,0,"Restart").Tooltip("Disconnected");Check(text.Length<=63&&text.Contains("15/15")&&text.Contains("Disconnected")&&text.Contains("restored"));
        });
    }
    [DllImport("user32.dll")] private static extern int GetGuiResources(nint process,uint flags);
}
