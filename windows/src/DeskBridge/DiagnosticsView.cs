namespace DeskBridge;
internal sealed class DiagnosticsView : Form
{
    private static DiagnosticsView? open;
    private readonly Label status=new(){Dock=DockStyle.Fill,AutoSize=false,Padding=new(14)};
    private readonly Button refresh=new PaletteButton(){Text="Refresh",AutoSize=true};
    private readonly Button export=new PaletteButton(){Text="Export Diagnostics",AutoSize=true};
    private readonly TextBox location=new(){ReadOnly=true,Dock=DockStyle.Bottom,Visible=false};
    private DiagnosticsView(string store)
    {
        Text="DeskBridge Diagnostics";AutoScaleMode=AutoScaleMode.Dpi;ClientSize=new(540,320);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,Padding=new(8)};
        buttons.Controls.AddRange([refresh,export]);Controls.Add(status);Controls.Add(location);Controls.Add(buttons);
        async Task Read(bool bundle){
            refresh.Enabled=export.Enabled=false;
            try{
                if(bundle){
                    string path=await Task.Run(()=>DiagnosticBundle.Export(store));
                    if(!IsDisposed){location.Text=path;location.Visible=true;}
                }
                var summary=await Task.Run(()=>DiagnosticBundle.Status(store));
                if(!IsDisposed)status.Text=summary;
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException){
                if(!IsDisposed)status.Text="Diagnostic storage unavailable. Sharing continues.";
            }finally{if(!IsDisposed)refresh.Enabled=export.Enabled=true;}
        }
        Shown+=async(_,_)=>await Read(false);
        refresh.Click+=async(_,_)=>await Read(false);
        export.Click+=async(_,_)=>await Read(true);
    }
    internal static void Open(string store,Form? parent=null)
    {
        if(open is {IsDisposed:false}){open.Activate();return;}
        open=new(store);
        var palette=(parent as SettingsForm)?.Palette??WindowPalette.Resolve(ThemePreference.System);
        palette.Apply(open);
        open.HandleCreated+=(_,_)=>{if(open is not null)palette.Caption(open);};
        if(parent==null)open.Show();else open.Show(parent);
    }
}
