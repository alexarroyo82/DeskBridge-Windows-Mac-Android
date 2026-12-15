using DeskBridge.Core;

namespace DeskBridge;

internal static class UiFeatureTests
{
    private static readonly (int Percent,int Width,int Height)[] cases=[(100,1004,811),(125,1004,720),(150,944,680),(175,900,640),(200,1004,811),(250,900,640),(300,760,500)];
    internal static void Run(Action<string,Action> test)
    {
        foreach(var c in cases)test($"Settings fit and scroll at {c.Percent}% synthetic scaling",()=>WithContent(c.Percent,c.Width,c.Height,(panel,root)=> {
            CheckLayout(root);
            if(Descendants(root).OfType<ArrangementPanel>().Single().Height<200*c.Percent/100)
                throw new Exception("Display arrangement is inaccessible");
            if(panel.HorizontalScroll.Visible)throw new Exception("Unexpected horizontal scroll");
            if(root.Height>panel.ClientSize.Height) {
                panel.AutoScrollPosition=new Point(0,root.Height);
                if(panel.AutoScrollPosition.Y>=0)throw new Exception("Lower settings are not reachable by scrolling");
            }
        }));
        foreach(int percent in new[]{125,150,200})test($"Client controls fit at {percent}% synthetic scaling",()=>
            WithContent(percent,680,500,(panel,root)=>{
                CheckLayout(root);
                if(panel.HorizontalScroll.Visible)throw new Exception("Unexpected horizontal scroll");
                var arrangement=Descendants(root).OfType<ArrangementPanel>().Single();
                if(arrangement.Height<200*percent/100||arrangement.Editable)
                    throw new Exception("Client arrangement must remain read-only");
            },"Client",ThemePreference.Dark));
        test("Theme follows the system input and respects explicit choices",()=>{
            if(!WindowPalette.Resolve(ThemePreference.System,true,false).Dark ||
                WindowPalette.Resolve(ThemePreference.System,false,false).Dark ||
                WindowPalette.Resolve(ThemePreference.Light,true,false).Dark ||
                !WindowPalette.Resolve(ThemePreference.Dark,false,false).Dark ||
                WindowPalette.Resolve(ThemePreference.Dark,true,true).Text!=SystemColors.WindowText)
                throw new Exception("Wrong appearance choice");
        });
        test("Appearance is stored in the disposable settings profile",()=>{
            string profile=Path.Combine(Path.GetTempPath(),"deskbridge-ui-"+Guid.NewGuid().ToString("N"));
            try {
                var settings=new Settings();
                using var form=new SettingsForm(settings,true);
                var selector=Descendants(form).OfType<RadioButton>().Where(c=>c.AccessibleName?.StartsWith("Appearance:")==true).ToArray();
                for(int index=0;index<3;index++){
                    selector[index].Checked=true;
                    settings.SaveTo(profile);
                    if(Settings.LoadFrom(profile).Appearance!=(ThemePreference)index)
                        throw new Exception("Appearance did not persist");
                }
                if(Settings.Parse("{}"u8.ToArray()).Appearance!=ThemePreference.System)
                    throw new Exception("Old profiles must default to Follow system");
            }finally{if(Directory.Exists(profile))Directory.Delete(profile,true);}
        });
        foreach(int percent in new[]{125,150,200})test($"Shared Files dialog keyboard controls fit at {percent}% synthetic scaling",()=>{
            using var pool=new PoolView((_,_,_)=>throw new Exception("The modal fixture must not make a file request"));
            using var dialog=pool.BuildPrompt("Folder name","Example",out var field);
            float scale=percent/100f;
            dialog.Scale(new SizeF(scale,scale));
            dialog.PerformLayout();
            if(dialog.AcceptButton is not Button ok||dialog.CancelButton is not Button cancel||
                ok.DialogResult!=DialogResult.OK||cancel.DialogResult!=DialogResult.Cancel||
                field.AccessibleName!="Folder name"||!field.TabStop||!ok.TabStop||!cancel.TabStop||
                ok.Bounds.IntersectsWith(cancel.Bounds)||ok.Right>ok.Parent!.ClientSize.Width||
                cancel.Right>cancel.Parent!.ClientSize.Width)
                throw new Exception("Folder dialog controls are unavailable or overlap");
        });
        test("UI scaling does not mutate saved display coordinates",()=>WithContent(250,760,500,(_,root)=> {
            var p=Descendants(root).OfType<ArrangementPanel>().Single();
            if(p.Placements[0].Map!=new Box(0,0,2560,1440) || p.RemoteBox.Width!=1800 || p.RemoteBox.Height!=1200)throw new Exception("UI scaling changed physical routing geometry");
        }));
    }
    internal static void Render(string directory)
    {
        Directory.CreateDirectory(directory);
        CaptureWindow("host-dark","Host",ThemePreference.Dark);
        CaptureWindow("host-light","Host",ThemePreference.Light);
        CaptureWindow("client-light","Client",ThemePreference.Light);
        CaptureWindow("client-dark","Client",ThemePreference.Dark);
        CaptureWindow("host-follow-system","Host",ThemePreference.System);
        WithContent(100,920,535,(panel,root)=>{
            var collection=Descendants(root).First(c=>c is Label&&c.Text=="Screenshot collection").Parent!;
            panel.AutoScrollPosition=new Point(0,collection.Top+root.Top);
            Save(panel,"screenshot-collection");
        },"Host",ThemePreference.Dark);
        using var pool=new PoolView((request,_,_)=>Task.FromResult<(PoolReply,byte[]?)>((request.Op=="list"?
            new PoolReply(Items:[
                new PoolItem(2,"Meeting notes",true,0,""),
                new PoolItem(3,"Project brief.pdf",false,1781563,""),
                new PoolItem(4,"Reference images.zip",false,42258142,""),
                new PoolItem(5,"Storyboard.png",false,671312,"")]):
            new PoolReply(Used:56290000,Available:9943710000,StorageBytes:58900000),null)));
        pool.HostControls();
        pool.ApplyAppearance(WindowPalette.Resolve(ThemePreference.Dark,false,false));
        pool.RefreshPage(default).GetAwaiter().GetResult();
        var content=pool.Controls[0];
        pool.Controls.Remove(content);
        using(content){
            content.Dock=DockStyle.None;
            content.Size=pool.ClientSize;
            content.CreateControl();
            content.PerformLayout();
            Save(content,"shared-files-dark");
        }

        void CaptureWindow(string name,string mode,ThemePreference theme)
        {
            WithContent(100,920,760,(panel,_)=>Save(panel,name),mode,theme);
        }
        void Save(Control control,string filename)
        {
            using var image=new Bitmap(control.Width,control.Height);
            control.DrawToBitmap(image,new Rectangle(Point.Empty,control.Size));
            image.Save(Path.Combine(directory,filename+".png"));
        }
    }
    private static void WithContent(int percent,int width,int height,Action<Panel,Control> action,string mode="Host",ThemePreference theme=ThemePreference.System)
    {
        var s=new Settings {Mode=mode,Appearance=theme,Host=mode=="Client"?"deskbridge-host.local":"",MobileEnabled=mode=="Host"};
        using var form=new SettingsForm(s,true);
        var local=new List<DisplayInfo> {new("demo","Desktop · Display 1",new(0,0,2560,1440),120,120,true),new("demo2","Desktop · Display 2",new(-1920,0,1920,1080),96,96,false)};
        form.Arrangement.SetDisplays(local,new("surface","Surface · Display 1",new(0,0,2880,1920),192,192,true),s,true);
        form.Arrangement.SetMacDisplays([new("mac","Mac · Display 1 · logical points",new(0,0,1512,982),96,96,true)],s);
        form.Arrangement.SetAvailability(true,true);
        if(mode=="Client")form.Arrangement.PresentHostLayout(form.Arrangement.DescribeLayout(),true);
        form.ConnectionChanged(mode=="Host"?"Connected · Desktop · Surface: ready · Mac: ready · Active: Desktop":"Connected · Host is ready for mouse, keyboard and clipboard sharing.",true);
        form.CollectionChanged(new CollectionState {Entries=Enumerable.Range(1,6).Select(i=>new ScreenshotEntry {
            Sequence=i,Device=i%2==0?"Surface":"Host",State=i==6?"Pending":"Captured"}).ToList()},
            "The collection is available. Use the screenshot paste shortcut at the intended destination.",false);
        var panel=(Panel)form.Controls[0];form.Controls.Remove(panel);panel.Dock=DockStyle.None;panel.Size=new Size(width,height);panel.CreateControl();
        var controls=Descendants(panel).Prepend(panel).ToArray();
        var fonts=controls.Select(c=>(Control:c,Font:c.Font)).ToArray();List<Font> scaledFonts=[];
        try {
            float scale=percent/100f;
            if(percent!=100) {
                foreach(var c in controls)c.SuspendLayout();
                panel.Scale(new SizeF(scale,scale));
                foreach(var item in fonts) {var f=new Font(item.Font.FontFamily,item.Font.Size*scale,item.Font.Style,item.Font.Unit);scaledFonts.Add(f);item.Control.Font=f;}
                panel.Size=new Size((int)(width*scale),(int)(height*scale));
                foreach(var c in controls.Reverse())c.ResumeLayout(false);
            }
            SettingsForm.FitContent((FlowLayoutPanel)panel.Controls[0]);
            if(percent!=100)foreach(var c in controls.Reverse().OfType<FlowLayoutPanel>())c.PerformLayout();
            panel.PerformLayout();
            action(panel,panel.Controls[0]);
        } finally {panel.Dispose();foreach(var font in scaledFonts)font.Dispose();}
    }
    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach(Control child in parent.Controls) {yield return child;foreach(var c in Descendants(child))yield return c;}
    }
    private static void CheckLayout(Control parent)
    {
        var children=parent.Controls.Cast<Control>().Where(c=>c.Visible&&c.Width>0&&c.Height>0).ToArray();
        foreach(var c in children) {
            if(c.Left<0 || c.Right>parent.ClientSize.Width+2)throw new Exception($"Horizontal clipping: {c.GetType().Name} {c.Text} {c.Bounds} in {parent.ClientSize}");
            if(c.Top<0 || c.Bottom>parent.ClientSize.Height+2)throw new Exception($"Vertical clipping: {c.GetType().Name} {c.Text} {c.Bounds} in {parent.ClientSize}");
            if(c is Label label && label.AutoSize) {
                int needed=label.GetPreferredSize(new Size(label.Width,0)).Height;
                if(label.Height+2<needed)throw new Exception("Clipped label: "+label.Text);
            }
            CheckLayout(c);
        }
        for(int i=0;i<children.Length;i++)for(int j=i+1;j<children.Length;j++)if(children[i].Bounds.IntersectsWith(children[j].Bounds))throw new Exception($"Overlapping settings: {children[i].Text} / {children[j].Text}");
    }
}
