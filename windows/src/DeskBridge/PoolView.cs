using System.Diagnostics;

namespace DeskBridge;

internal sealed class PoolView : Form
{
    readonly PoolCall rpc;
    readonly Stack<(long Id,string Name)> path=new();
    internal readonly FlowLayoutPanel Tools=Toolbar();
    readonly FlowLayoutPanel navigation=Toolbar();
    readonly FlowLayoutPanel fileActions=Toolbar();
    readonly Label location=new(){Text="Shared pool",AutoSize=true,Tag="muted"};
    readonly Label empty=new(){Text="Loading files…",Dock=DockStyle.Top,AutoSize=true,Padding=new Padding(10,8,10,8)};
    readonly Label activity=new(){Text="Ready",AutoSize=true,Padding=new Padding(0,5,0,0)};
    WindowPalette palette=WindowPalette.Resolve(ThemePreference.System);
    long activityGeneration;
    readonly ListView list=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AllowDrop=true};
    readonly Label status=new(){Dock=DockStyle.Bottom,AutoSize=true,Padding=new(4)};
    readonly Button cancel=new PaletteButton(){Text="Cancel",AccessibleName="Cancel transfer",AutoSize=true,Enabled=false};
    readonly System.Windows.Forms.Timer fitTimer=new(){Interval=45};
    CancellationTokenSource? busy;
    long cursor,last;
    long ParentId=>path.Count==0?1:path.Peek().Id;
    internal PoolView(PoolCall rpc){
        this.rpc=rpc;Text="DeskBridge · Shared Files";Icon=DeskBridgeIcon.Window;ClientSize=new(820,570);MinimumSize=new(520,390);
        AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;Font=new Font("Segoe UI",10);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(20,16,20,14),ColumnCount=1,RowCount=8,Tag="canvas"};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<8;i++)layout.RowStyles.Add(new RowStyle(i==5?SizeType.Percent:SizeType.AutoSize,i==5?100:0));
        var title=new Label{Text="Shared Files",AutoSize=true,Font=new Font(Font.FontFamily,22,FontStyle.Bold)};
        layout.Controls.Add(title,0,0);
        layout.Controls.Add(location,0,1);
        layout.Controls.Add(navigation,0,2);
        layout.Controls.Add(fileActions,0,3);
        layout.Controls.Add(Tools,0,4);
        var listing=new Panel{Dock=DockStyle.Fill,Margin=new Padding(0,8,0,8)};
        list.AccessibleName="Files in current pool folder";
        list.Columns.Add("Name",400);list.Columns.Add("Size / type",130);
        list.OwnerDraw=true;
        list.DrawColumnHeader+=(_,e)=>{
            using var fill=new SolidBrush(palette.Surface);e.Graphics.FillRectangle(fill,e.Bounds);
            TextRenderer.DrawText(e.Graphics,e.Header?.Text??"",list.Font,Rectangle.Inflate(e.Bounds,-8,0),
                palette.Text,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
            using var line=new Pen(palette.Border);e.Graphics.DrawLine(line,e.Bounds.Left,e.Bounds.Bottom-1,e.Bounds.Right,e.Bounds.Bottom-1);
        };
        list.DrawItem+=(_,e)=>e.DrawDefault=true;
        list.DrawSubItem+=(_,e)=>e.DrawDefault=true;
        listing.Controls.Add(list);listing.Controls.Add(empty);layout.Controls.Add(listing,0,5);
        layout.Controls.Add(status,0,6);
        var footer=Toolbar();footer.Controls.AddRange([activity,cancel]);layout.Controls.Add(footer,0,7);
        Controls.Add(layout);
        // Apply derived widths after native resize messages settle. Column
        // changes and AutoSize constraints can synchronously restart layout.
        void QueueFit(){
            if(Disposing||IsDisposed)return;
            fitTimer.Stop();
            if(Visible&&WindowState!=FormWindowState.Minimized)fitTimer.Start();
        }
        void FitContent(){
            using var timing=FlightRecorder.Measure(Op.WindowFit);
            int width=Math.Max(1,layout.ClientSize.Width-layout.Padding.Horizontal-8);
            var locationLimit=new Size(width,0);
            var activityLimit=new Size(Math.Max(1,width-cancel.PreferredSize.Width-16),0);
            if(location.MaximumSize!=locationLimit||activity.MaximumSize!=activityLimit){
                layout.SuspendLayout();footer.SuspendLayout();
                try{location.MaximumSize=locationLimit;activity.MaximumSize=activityLimit;}
                finally{try{footer.ResumeLayout(true);}finally{layout.ResumeLayout(true);}}
            }
            int type=Math.Min(list.ClientSize.Width/3,150*DeviceDpi/96);
            int name=Math.Max(32,list.ClientSize.Width-type-SystemInformation.VerticalScrollBarWidth-3);
            if(list.Columns[0].Width==name&&list.Columns[1].Width==type)return;
            list.BeginUpdate();
            try{
                if(list.Columns[1].Width!=type)list.Columns[1].Width=type;
                if(list.Columns[0].Width!=name)list.Columns[0].Width=name;
            }finally{list.EndUpdate();}
        }
        Resize+=(_,_)=>QueueFit();
        VisibleChanged+=(_,_)=>QueueFit();
        list.SizeChanged+=(_,_)=>QueueFit();
        layout.SizeChanged+=(_,_)=>QueueFit();
        fitTimer.Tick+=(_,_)=>{
            fitTimer.Stop();
            if(Visible&&WindowState!=FormWindowState.Minimized)FitContent();
        };
        void Page(bool next){cursor=next?last:0;Run(RefreshPage);}
        Add("Up",()=>{if(path.Count>0)path.Pop();Page(false);},navigation);Add("First page",()=>Page(false),navigation);Add("Next page",()=>Page(true),navigation);Add("Refresh",()=>Run(RefreshPage),navigation);
        Add("New folder",()=>{var name=Ask("Folder name","");if(name!=null)Run(ct=>rpc(new("mkdir",Parent:ParentId,Name:name),null,ct));},fileActions);
        Add("Upload files",()=>{using var f=new OpenFileDialog{Multiselect=true};if(f.ShowDialog(this)==DialogResult.OK)Upload(f.FileNames);},fileActions,"primary");
        Add("Upload folder",()=>{string? f=Folder();if(f!=null)Upload([f]);},fileActions);
        Add("Download selected",()=>Copy(false),fileActions);Add("Copy All",()=>Copy(true),fileActions);
        Add("Delete selected",()=>{var items=Selected();if(items.Length>0&&Confirm($"Delete {items.Length} selected pool items and their contents?"))Run(async ct=>{foreach(var x in items)await rpc(new("remove",Id:x.Id),null,ct);});});
        Add("Clear All",()=>{if(Confirm("Delete every completed file and folder from the Host pool?"))Run(ct=>rpc(new("clear"),null,ct));});
        void OpenFolder(){if(Selected() is [var item]&&item.Directory){path.Push((item.Id,item.Name));Page(false);}}
        list.DoubleClick+=(_,_)=>OpenFolder();
        list.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;OpenFolder();}};
        list.DragEnter+=(_,e)=>{if(busy==null&&e.Data?.GetDataPresent(DataFormats.FileDrop)==true)e.Effect=DragDropEffects.Copy;};
        list.DragDrop+=(_,e)=>{if(e.Data?.GetData(DataFormats.FileDrop) is string[] paths)Upload(paths);};
        list.ItemDrag+=(_,_)=>{if(busy==null)PrepareDrag();};
        cancel.Click+=(_,_)=>busy?.Cancel();FormClosing+=(_,_)=>busy?.Cancel();Shown+=(_,_)=>Page(false);
        ApplyAppearance(palette);
    }
    private static FlowLayoutPanel Toolbar()=>new(){Dock=DockStyle.Fill,AutoSize=true,WrapContents=true,
        Margin=new Padding(0,3,0,3),Tag="canvas"};

    internal void ApplyAppearance(WindowPalette value)
    {
        palette=value;
        value.Apply(this);
        value.Caption(this);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyAppearance(Owner is SettingsForm settings ? settings.Palette : palette);
    }

    protected override void WndProc(ref Message message)
    {
        FlightRecorder.NoteWindowAction(3,message.Msg,message.WParam);
        base.WndProc(ref message);
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing)fitTimer.Dispose();
        base.Dispose(disposing);
    }

    void Add(string text,Action fn,FlowLayoutPanel? row=null,string? style=null)
    {
        var b=new PaletteButton{Text=text,AutoSize=true,Tag=style,Padding=new Padding(5,3,5,3)};
        b.Click+=(_,_)=>{if(busy==null)fn();};
        (row??Tools).Controls.Add(b);
    }
    bool Confirm(string text)=>MessageBox.Show(this,text,Text,MessageBoxButtons.YesNo)==DialogResult.Yes;
    PoolItem[] Selected()=>list.SelectedItems.Cast<ListViewItem>().Select(x=>(PoolItem)x.Tag!).ToArray();
    string? Folder(){using var d=new FolderBrowserDialog();return d.ShowDialog(this)==DialogResult.OK?d.SelectedPath:null;}
    string? Ask(string title,string value){
        using var f=BuildPrompt(title,value,out var t);
        return f.ShowDialog(this)==DialogResult.OK?t.Text:null;
    }

    internal Form BuildPrompt(string title,string value,out TextBox t)
    {
        var f=new Form{Text=title,ClientSize=new(400,102),StartPosition=FormStartPosition.CenterParent,
            FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,Padding=new Padding(12)};
        t=new TextBox{Dock=DockStyle.Top,Text=value,AccessibleName=title};
        var ok=new PaletteButton{Text="OK",DialogResult=DialogResult.OK,Dock=DockStyle.Fill};
        f.AutoScaleDimensions=new SizeF(96,96);f.AutoScaleMode=AutoScaleMode.Dpi;f.Font=Font;
        var close=new PaletteButton{Text="Cancel",DialogResult=DialogResult.Cancel,Dock=DockStyle.Right,Width=90};
        var actions=new Panel{Dock=DockStyle.Bottom,Height=36};ok.Dock=DockStyle.Fill;actions.Controls.Add(ok);actions.Controls.Add(close);
        f.Controls.Add(t);f.Controls.Add(actions);f.AcceptButton=ok;f.CancelButton=close;
        palette.Apply(f);f.HandleCreated+=(_,_)=>palette.Caption(f);
        return f;
    }
    internal void HostControls(){
        Add("Capacity…",()=>{var v=Ask("Capacity in GB · 10, 25, 50, 100 or custom","10");
            if(v==null)return;if(!long.TryParse(v,out var n)||n<=0||n>long.MaxValue/1_000_000_000){MessageBox.Show(this,"Enter a positive whole number of GB.");return;}
            Run(ct=>rpc(new("quota",Size:n*1_000_000_000),null,ct));});
        Add("Exit cleanup…",()=>{var choice=MessageBox.Show(this,"Clear all pool contents on a normal application quit? Choose No to keep files.",Text,MessageBoxButtons.YesNoCancel);
            if(choice!=DialogResult.Cancel)Run(ct=>rpc(new("exitPolicy",Size:choice==DialogResult.Yes?1:0),null,ct));});
    }
    async void Run(Func<CancellationToken,Task> action,string operation="Updating file list…"){
        if(busy!=null)return;
        using var source=new CancellationTokenSource();
        busy=source;activityGeneration++;Tools.Enabled=navigation.Enabled=fileActions.Enabled=false;
        cancel.Enabled=true;activity.Text=operation;
        try{
            await action(source.Token);
            if(!IsDisposed&&action!=RefreshPage)await RefreshPage(source.Token);
            if(!IsDisposed)activity.Text="Ready";
        }catch(Exception e) when(e is not OutOfMemoryException){
            if(!IsDisposed){
                empty.Text="File list unavailable";empty.Visible=list.Items.Count==0;
                activity.Text=e is OperationCanceledException?"Cancelled. Completed items are retained.":e.Message;
            }
        }finally{
            busy=null;
            if(!IsDisposed){Tools.Enabled=navigation.Enabled=fileActions.Enabled=true;cancel.Enabled=false;}
        }
    }
    internal async Task RefreshPage(CancellationToken ct){
        var result=await rpc(new("list",Parent:ParentId,Offset:cursor),null,ct);var info=(await rpc(new("status"),null,ct)).Reply;
        if(IsDisposed)return;list.Items.Clear();last=cursor;
        foreach(var item in result.Reply.Items??[]){list.Items.Add(new ListViewItem([item.Name,item.Directory?"Folder":FormatBytes(item.Size)]){Tag=item});last=item.Id;}
        location.Text=path.Count==0?"Shared pool":"Shared pool / "+string.Join(" / ",path.Reverse().Select(x=>x.Name));
        empty.Text=cursor==0?"This folder is empty.":"No more items on this page.";
        empty.Visible=list.Items.Count==0;
        status.Text=$"{FormatBytes(info.Used)} used · {FormatBytes(info.Available)} available · {FormatBytes(info.StorageBytes)} on disk";
    }
    private static string FormatBytes(long size)
    {
        double number=size;
        string[] units=["B","KiB","MiB","GiB","TiB"];
        int index=0;
        while(number>=1024&&index<units.Length-1){number/=1024;index++;}
        return $"{number:0.#} {units[index]}";
    }

    Action<long> Progress(string operation){
        long generation=activityGeneration+1;
        long total=0;var watch=Stopwatch.StartNew();
        var sink=new Progress<long>(n=>{
            if(!IsDisposed&&busy!=null&&generation==activityGeneration)
                activity.Text=$"{operation} · {FormatBytes(n)} transferred";
        });
        return n=>{total+=n;if(watch.ElapsedMilliseconds>=150){((IProgress<long>)sink).Report(total);watch.Restart();}};
    }
    void Upload(string[] files){long parent=ParentId;var show=Progress("Uploading");Run(ct=>Task.Run(async()=>{foreach(string p in files)await PoolCopies.Upload(p,parent,rpc,show,ct);},ct),"Uploading…");}
    void Copy(bool all){
        var items=Selected();if(!all&&items.Length==0)return;var dest=Folder();if(dest==null)return;var show=Progress("Downloading");
        Run(ct=>Task.Run(async()=>{if(all)await PoolCopies.Each(1,rpc,x=>PoolCopies.Download(x,dest,rpc,show,ct),ct);
            else foreach(var x in items)await PoolCopies.Download(x,dest,rpc,show,ct);},ct),"Downloading…");
    }
    void PrepareDrag(){
        var selected=Selected();if(selected.Length==0)return;
        // The user owns the staging location. Explorer may consume CF_HDROP after a drag returns.
        var dest=Folder();if(dest==null)return;var show=Progress("Downloading");
        Run(async ct=>{
            await Task.Run(async()=>{foreach(var x in selected)await PoolCopies.Download(x,dest,rpc,show,ct);},ct);
            if(IsDisposed)return;
            using var ready=new Form{Text="Drag downloaded copies to Explorer",ClientSize=new(360,90),StartPosition=FormStartPosition.CenterParent};
            var handle=new PaletteButton{Dock=DockStyle.Fill,Text="Drag these verified copies to Explorer"};
            handle.MouseDown+=(_,e)=>{if(e.Button==MouseButtons.Left){var data=new DataObject();data.SetData(DataFormats.FileDrop,selected.Select(x=>Path.Combine(dest,PoolStore.Name(x.Name))).ToArray());handle.DoDragDrop(data,DragDropEffects.Copy);}};
            ready.Controls.Add(handle);palette.Apply(ready);ready.HandleCreated+=(_,_)=>palette.Caption(ready);ready.ShowDialog(this);
        },"Preparing download…");
    }
}
