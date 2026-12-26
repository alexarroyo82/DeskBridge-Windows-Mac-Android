using DeskBridge.Core;

namespace DeskBridge;

internal sealed partial class ArrangementPanel
{
    // Each entry is a native (DPI-normalized for receivers) reference size.
    // A replacement display, orientation or DPI change never inherits a pixel size.
    private readonly Dictionary<int,(string Key,double Width,double Height)> sizes=[];
    private int editingVersion;

    private void SizeFor(int index,double width,double height,Settings settings,ref double w,ref double h)
    {
        var signature=Controller.Signature(displays);
        var key=index switch {
            -3=>"Mac:"+Controller.Signature(macDisplays),
            -1=>"Surface:"+Controller.Signature([remote!]),
            _=>"Display:"+displays[index].Id
        };
        sizes[index]=(key,width,height);
        if(signature!=settings.TopologySignature||!settings.DisplaySizes.TryGetValue(key,out double scale))return;
        if(new Box(0,0,width*scale,height*scale).Valid){w=width*scale;h=height*scale;}
    }

    private Box MapAt(int i)=>i switch {-3=>MacBox!,-1=>RemoteBox,_=>Placements[i].Map};
    internal Dictionary<string,double> SavedSizes()
    {
        var result=new Dictionary<string,double>();
        foreach(var (i,natural) in sizes) {
            var scale=MapAt(i).Width/natural.Width;
            if(Math.Abs(scale-1)>1e-8)result[natural.Key]=Math.Clamp(scale,0.25,4);
        }
        return result;
    }

    internal bool SetVirtual(int index,double scale,double x,double y)
    {
        if(!Editable||!sizes.TryGetValue(index,out var n)||scale is not (>=0.25 and <=4))return false;
        var box=new Box(x,y,n.Width*scale,n.Height*scale);
        if(!box.Valid)return false;
        if(index==-1)RemoteBox=box;
        else if(index==-3)MacBox=box;
        else Placements[index]=Placements[index] with {Map=box};
        Invalidate();return true;
    }

    private void EditDisplay(int index)
    {
        if(!sizes.TryGetValue(index,out var n))return;
        int version=editingVersion;
        string NameFor(int i)=>i switch {-3=>"Mac group",-1=>"Surface",_=>$"Host {i+1} · {displays[i].Name}"};
        var original=MapAt(index);
        using var dialog=new Form {Text=NameFor(index),StartPosition=FormStartPosition.CenterParent,
            FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false,
            AutoScaleMode=AutoScaleMode.Dpi,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Padding=new Padding(14)};
        var grid=new TableLayoutPanel {AutoSize=true,ColumnCount=2,Dock=DockStyle.Fill};
        dialog.Controls.Add(grid);
        void Row(string title,Control field) {
            grid.Controls.Add(new Label {AutoSize=true,Text=title,Anchor=AnchorStyles.Left,Margin=new Padding(4,9,12,9)});
            grid.Controls.Add(field);
        }
        NumericUpDown Number(double value,int lo,int hi)=>new(){Minimum=lo,Maximum=hi,DecimalPlaces=2,
            Value=Math.Clamp((decimal)value,lo,hi),Width=180,Anchor=AnchorStyles.Left};
        var percent=Number(original.Width/n.Width*100,25,400);
        var x=Number(original.X,-99999,99999);
        var y=Number(original.Y,-99999,99999);
        Row("Virtual size (%)",percent);Row("Left (X)",x);Row("Top (Y)",y);
        var others=sizes.Keys.Where(i=>i!=index).ToArray();
        if(others.Length>0) {
            var other=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=210};
            foreach(int i in others)other.Items.Add(NameFor(i));
            other.SelectedIndex=0;Row("Relative to",other);
            var align=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=210};
            align.Items.AddRange(["Set one axis…","Touch left","Touch right","Touch above","Touch below",
                "Align left","Center horizontally","Align right","Align top","Center vertically","Align bottom"]);
            align.SelectedIndex=0;Row("Position",align);
            align.SelectionChangeCommitted+=(_,_)=>{
                if(version!=editingVersion)return;
                var b=MapAt(others[other.SelectedIndex]);double w=n.Width*(double)percent.Value/100,h=n.Height*(double)percent.Value/100;
                var choice=align.SelectedIndex;
                double nx=choice switch {1=>b.X-w,2=>b.Right,5=>b.X,6=>b.X+(b.Width-w)/2,7=>b.Right-w,_=>(double)x.Value};
                double ny=choice switch {3=>b.Y-h,4=>b.Bottom,8=>b.Y,9=>b.Y+(b.Height-h)/2,10=>b.Bottom-h,_=>(double)y.Value};
                x.Value=Math.Clamp((decimal)nx,x.Minimum,x.Maximum);y.Value=Math.Clamp((decimal)ny,y.Minimum,y.Maximum);
                align.SelectedIndex=0;
            };
        }
        var ok=new Button{AutoSize=true,Text="Update preview",DialogResult=DialogResult.OK};
        var cancel=new Button{AutoSize=true,Text="Cancel",DialogResult=DialogResult.Cancel};
        grid.Controls.Add(cancel);grid.Controls.Add(ok);dialog.AcceptButton=ok;dialog.CancelButton=cancel;
        if(dialog.ShowDialog(FindForm())!=DialogResult.OK)return;
        if(version!=editingVersion||!SetVirtual(index,(double)percent.Value/100,(double)x.Value,(double)y.Value))
            MessageBox.Show(FindForm(),"Layout changed or size outside supported range. Check the current displays.","DeskBridge");
    }
}
