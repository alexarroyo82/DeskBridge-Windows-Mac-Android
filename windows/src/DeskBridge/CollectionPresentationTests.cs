using System.Text.Json;
using DeskBridge.Core;

namespace DeskBridge;

internal static partial class ClipboardPipelineTests
{
    private static void VerifyCollectionPresentation(string output)
    {
        var records=new List<object>();
        int failures=0;
        foreach(string mode in new[]{"Host","Client"})
        foreach(var theme in new[]{ThemePreference.Dark,ThemePreference.Light})
        foreach(int percent in new[]{125,150,200})
        {
            using var form=new SettingsForm(new Settings{Mode=mode,Appearance=theme},true);
            form.Show();
            form.Scale(new SizeF(percent/100f,percent/100f));
            Application.DoEvents();
            var viewport=(Panel)form.Controls[0];
            const long composited=0x02000000;
            bool buffered=typeof(Control).GetProperty("DoubleBuffered",
                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(viewport) is true&&
                (GetFixtureWindowStyle(viewport.Handle,-20).ToInt64()&composited)==0&&
                (GetFixtureWindowStyle(form.Handle,-20).ToInt64()&composited)==0;
            var root=(FlowLayoutPanel)viewport.Controls[0];
            // The test changes the layout scale explicitly. Let the queued
            // resize fit settle before attributing bounds changes to captures.
            PumpUntil(()=>root.Width==
                Math.Max(1,viewport.ClientSize.Width-SystemInformation.VerticalScrollBarWidth));
            var overview=root.Controls[0];
            var pairing=root.Controls[2];
            Control[] unrelated=[overview,pairing,form.Arrangement];
            var combo=Children(root).OfType<ComboBox>().Single(c=>c.AccessibleName=="Selected screenshot");
            var first=new ScreenshotEntry{Sequence=1,Device="Desktop",State="Captured"};
            var second=new ScreenshotEntry{Sequence=2,Device="Surface",State="Captured"};
            var state=new CollectionState{Entries=[first,second]};
            form.CollectionChanged(state,"Receiving screenshot updates.",false);
            combo.SelectedIndex=1;
            Application.DoEvents();
            using var messages=new CollectionChoiceMessages(combo.Handle);
            int changes=0,layout=0,hidden=0,destroyed=0;
            combo.SelectedIndexChanged+=(_,_)=>changes++;
            root.Layout+=(_,_)=>layout++;
            foreach(var control in unrelated){
                control.VisibleChanged+=(_,_)=>{if(!control.Visible)hidden++;};
                control.HandleDestroyed+=(_,_)=>destroyed++;
            }
            var handles=unrelated.Select(c=>c.Handle).ToArray();
            var bounds=unrelated.Select(c=>c.Bounds).ToArray();
            for(int i=0;i<8;i++){
                form.CollectionChanged(state,"Receiving screenshot updates.",false);
                Application.DoEvents();
            }
            int redundantResets=messages.Resets,redundantChanges=changes,redundantLayouts=layout;
            var third=new ScreenshotEntry{Sequence=3,Device="Surface"};
            state.Entries.Add(third);
            form.CollectionChanged(state,"Receiving screenshot updates.",false);
            third.State="Captured";
            form.CollectionChanged(state,"Receiving screenshot updates.",false);
            Application.DoEvents();
            bool retained=combo.SelectedItem?.ToString()=="#2 · Surface · Captured"&&combo.Items.Count==3&&
                combo.Items[2]?.ToString()=="#3 · Surface · Captured"&&form.CounterForTest.Captured==3;
            bool stable=hidden==0&&destroyed==0&&unrelated.Select(c=>c.Handle).SequenceEqual(handles)&&
                unrelated.Select(c=>c.Bounds).SequenceEqual(bounds);
            int resetsDuringArrival=messages.Resets;
            second.State="Failed";
            form.CollectionChanged(state,"Receiving screenshot updates.",false);
            bool updated=combo.SelectedItem?.ToString()=="#2 · Surface · Failed";
            state.Entries.Remove(first);
            form.CollectionChanged(state,"Receiving screenshot updates.",false);
            bool moved=combo.SelectedIndex==0&&combo.SelectedItem?.ToString()=="#2 · Surface · Failed";
            state.Entries.Remove(second);
            form.CollectionChanged(state,"Receiving screenshot updates.",false);
            bool fellBack=combo.SelectedIndex==0&&combo.SelectedItem?.ToString()=="#3 · Surface · Captured";
            var jump=Children(overview).OfType<Button>().Single(button=>button.Text=="Screenshots");
            jump.PerformClick();
            Application.DoEvents();
            bool navigation=viewport.VerticalScroll.Value>0;
            int arrivalLayouts=layout-redundantLayouts;
            var cancel=Children(root).OfType<Button>().Single(c=>c.Text=="Cancel Batch");
            var clear=Children(root).OfType<Button>().Single(c=>c.Text=="Clear Collection");
            var batch=new CollectionBatch{Entries=[third.Id],Remote=true};
            state.Batch=batch;
            int beforeBatch=layout;
            form.SetCollectionState(state,true);
            bool gates=cancel.Enabled&&!clear.Enabled;
            bool Fits(Label label)=>label.Width>0&&label.Height>=label.GetPreferredSize(new Size(label.Width,0)).Height&&
                label.Parent!.ClientRectangle.Contains(label.Bounds);
            bool textFits=true;
            foreach(string stage in new[]{"Waiting","Staging","Pasting","Completed"}){
                batch.State=stage;
                if(stage=="Completed")batch.Prepared=batch.Issued=1;
                form.CollectionChanged(state,"Delivery in progress.",true);
                var summary=Children(root).OfType<Label>().Single(l=>l.Text.Contains("paste commands dispatched"));
                var detail=Children(root).OfType<Label>().Single(l=>l.Text=="Delivery in progress.");
                textFits&=Fits(summary)&&Fits(detail)&&summary.Bottom<=detail.Top;
            }
            state.Batch=null;
            form.CollectionChanged(state,"Delivery sequence completed. Recovery available. Check the destination.",false);
            int progressLayouts=layout-beforeBatch;
            gates&=!cancel.Enabled&&clear.Enabled;
            batch.State="Uncertain";batch.Dispatched=true;batch.Issued=0;
            batch.Detail="Verify the original destination.\nOne paste might already have been issued.\nCheck the receipt before trying again.";
            state.Batch=batch;
            form.CollectionChanged(state,"Collection retained.",false);
            var warning=Children(root).OfType<Label>().Single(l=>l.Text.StartsWith("Interrupted ·"));
            textFits&=Fits(warning)&&warning.Text.EndsWith(batch.Detail,StringComparison.Ordinal);
            state.Batch=null;
            form.CollectionChanged(state,"Receiving screenshot updates.",false);
            bool passed=buffered&&retained&&stable&&updated&&moved&&fellBack&&navigation&&
                progressLayouts==0&&textFits&&gates&&
                redundantResets==0&&redundantChanges==0&&messages.Resets==0;
            if(!passed)failures++;
            records.Add(new{Mode=mode,Theme=theme.ToString(),LayoutScalePercent=percent,form.DeviceDpi,
                RedundantResets=redundantResets,RedundantChanges=redundantChanges,RedundantRootLayouts=redundantLayouts,
                NativeResets=resetsDuringArrival,SelectionPreserved=retained,UnrelatedControlsStable=stable,Hidden=hidden,Destroyed=destroyed,
                SelectedRowUpdated=updated,SelectionMovedWithRow=moved,RemovedSelectionFallsBack=fellBack,NavigationWorks=navigation,
                BufferedViewportOnly=buffered,RootLayoutsDuringArrival=arrivalLayouts,progressLayouts,textFits,gates,Passed=passed});
            if(mode=="Client"&&percent==150){
                var section=root.Controls[3];
                using var image=new Bitmap(section.Width,section.Height);
                section.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));
                image.Save(Path.Combine(output,$"collection-{theme.ToString().ToLowerInvariant()}.png"));
            }
        }
        File.WriteAllText(Path.Combine(output,"collection-presentation.json"),JsonSerializer.Serialize(records,
            new JsonSerializerOptions{WriteIndented=true}));
        if(failures>0)throw new InvalidOperationException($"{failures} of {records.Count} collection presentation cases rebuilt the selector or disturbed unrelated controls.");

        static IEnumerable<Control> Children(Control parent)
        {
            foreach(Control child in parent.Controls){
                yield return child;
                foreach(var descendant in Children(child))yield return descendant;
            }
        }
    }

    private sealed class CollectionChoiceMessages : NativeWindow,IDisposable
    {
        internal int Resets {get;private set;}
        internal CollectionChoiceMessages(nint handle)=>AssignHandle(handle);
        protected override void WndProc(ref Message message)
        {
            if(message.Msg==0x014b)Resets++; // CB_RESETCONTENT
            base.WndProc(ref message);
        }
        public void Dispose()=>ReleaseHandle();
    }
}
