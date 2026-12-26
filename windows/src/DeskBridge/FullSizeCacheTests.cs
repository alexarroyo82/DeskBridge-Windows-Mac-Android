using System.Diagnostics;
using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    private static int FullSizeCache(string root)
    {
        try {
            using var proc=Process.GetCurrentProcess();
            long initial=proc.WorkingSet64;
            var c=new ScreenshotCollection(new(){Limit=20});
            c.StartSession();
            var folder=Path.Combine(root,"vault");
            var storage=new ScreenshotVault(folder);
            using(var canvas=new Bitmap(3840,2160)){
                using(var g=Graphics.FromImage(canvas)){
                    g.Clear(Color.White);
                    for(int i=0;i<2160;i+=15)g.DrawLine(Pens.DimGray,0,i,3839,i);
                }
                for(int i=0;i<20;i++){
                    canvas.SetPixel(0,0,Color.FromArgb(i,0,0));
                    using var encoded=new MemoryStream();
                    canvas.Save(encoded,System.Drawing.Imaging.ImageFormat.Png);
                    var png=encoded.ToArray();
                    var e=c.Reserve("Host");
                    storage.SaveImage(e,png,c.State.BudgetMiB,c.State.Entries);
                    Expect(c.Complete(e.Id,png),"Complete");
                    storage.Save(c.State);
                }
            }
            var restarted=new ScreenshotVault(folder);
            var saved=restarted.Load();
            Expect(saved.Limit==20&&saved.CapturedCount==20,"Restart");
            for(int i=0;i<20;i++){
                using var data=new MemoryStream(restarted.Read(saved.Entries[i]));
                using var bitmap=new Bitmap(data);
                Expect(bitmap.Width==3840&&bitmap.Height==2160&&bitmap.GetPixel(0,0).R==i,"PNG mismatch");
            }
            var batch=c.RequestBatch(false)!;
            Expect(batch.Entries.SequenceEqual(saved.Entries.Select(x=>x.Id)),"Order");
            c.Cancel("Interrupted");Expect(!c.Busy&&c.State.CapturedCount==20,"Cancel lost images");
            var bytes=Directory.GetFiles(folder,"*.image.dpapi").Sum(p=>new FileInfo(p).Length);
            c.Clear();storage.Save(c.State);
            Expect(!Directory.EnumerateFiles(folder,"*.image.dpapi").Any(),"Cleanup");
            proc.Refresh();
            File.WriteAllText(Path.Combine(root,"memory.json"),JsonSerializer.Serialize(new {
                initial,peak=proc.PeakWorkingSet64,bytes,encoded=saved.Entries.Sum(e=>e.Bytes),saved.CapturedCount}));
            return 0;
        }catch(Exception e){File.WriteAllText(Path.Combine(root,"failure.txt"),e.ToString());return 1;}
    }
}
