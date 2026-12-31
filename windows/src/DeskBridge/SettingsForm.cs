using DeskBridge.Core;
using Microsoft.Win32;

namespace DeskBridge;

internal sealed partial class SettingsForm : Form
{
    private readonly Settings settings;
    private sealed class RoleList : ComboBox
    {
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if(e is HandledMouseEventArgs handled)handled.Handled=true;
        }
    }
    private readonly ComboBox mode=new RoleList() {DropDownStyle=ComboBoxStyle.DropDownList,Width=110};
    private readonly TextBox address=new() {Width=220,PlaceholderText="Desktop hostname or private IPv4"};
    private readonly TextBox port=new() {Width=85};
    private readonly TextBox pairing=new() {Width=590,UseSystemPasswordChar=true};
    private readonly TextBox macPairing=new(){Width=590,UseSystemPasswordChar=true};
    private readonly CheckBox clipboard=new() {Text="Share clipboard (text and images)",AutoSize=true};
    private readonly CheckBox diagnostics=new() {Text="Diagnostic event log (no contents)",AutoSize=true};
    private readonly CheckBox automatic=new() {Text="Connect automatically after launch",AutoSize=true};
    private readonly CheckBox startup=new() {Text="Start with Windows",AutoSize=true};
    private readonly ComboBox emergency=new() {DropDownStyle=ComboBoxStyle.DropDownList,Width=80};
    private readonly CheckBox mouseShortcuts=new() {Text="Enable mouse shortcuts",AutoSize=true};
    private readonly CheckBox softwareShortcuts=new() {Text="Route recognized software shortcuts",AutoSize=true};
    private readonly CheckBox middlePaste=new() {Text="Wheel button pastes while remote",AutoSize=true};
    private readonly ComboBox captureShortcut=new() {DropDownStyle=ComboBoxStyle.DropDownList,Width=80};
    private readonly ComboBox pasteShortcut=new() {DropDownStyle=ComboBoxStyle.DropDownList,Width=80};
    private readonly Label status=new() {Dock=DockStyle.Fill,ForeColor=Color.FromArgb(0,90,158),Padding=new Padding(0,8,0,8)};
    private readonly Panel viewport=new SettingsViewport {AutoScroll=true,Tag="canvas"};
    private readonly System.Windows.Forms.Timer fitTimer=new() {Interval=45};
    private readonly Label roomTitle=new() {AutoSize=true};
    private readonly Label connectionState=new() {AutoSize=true,Padding=new Padding(8,5,8,5)};
    private readonly FlowLayoutPanel appearance=new(){AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
        WrapContents=true,Margin=Padding.Empty,Dock=DockStyle.Fill};
    private WindowPalette? palette;
    internal WindowPalette Palette => palette ?? WindowPalette.Resolve(settings.Appearance);
    private readonly Button connect=new PaletteButton() {Text="Connect",AutoSize=true};
    private readonly Button pause=new PaletteButton() {Text="Pause sharing",AutoSize=true};
    private readonly Button reset = new PaletteButton {Text="Reset layout",AutoSize=true};
    private readonly Button apply=new PaletteButton() {Text="Apply layout",AutoSize=true};
    private readonly Label applyLayoutHint=new() {Text="Changes take effect after Apply layout",AutoSize=true};
    private readonly Button generate=new PaletteButton() {Text="New host code",AutoSize=true};
    private NotifyIcon? tray;
    private readonly TrayCounter trayCounter=new();
    private CollectionCounter counter=new(0,0,0,"Fresh");
    private string trayConnection="Disconnected";
    internal Action<int>? TrayUpdated;
    private ToolStripMenuItem? trayStatus,trayConnect,trayPause;
    private bool exiting;
    private bool exitPending;
    private bool importNeedsRestart;
    private Control? macControls;
    private Control? mobileControls;
    private readonly Label mobileStatus=new(){Text="Mobile disabled",AutoSize=true,Dock=DockStyle.Fill};
    private readonly CheckBox collect=new() {Text="Collect DeskBridge screenshots automatically",AutoSize=true};
    private readonly CheckBox autoClear=new() {Text="Auto-clear after completed paste",AutoSize=true};
    private readonly Button restoreBatch=new PaletteButton() {Text="Restore Last Batch",AutoSize=true,Enabled=false};
    private readonly NumericUpDown collectionLimit=new() {Minimum=Settings.MinimumImages,Maximum=ScreenshotCollection.MaxCount,Width=64};
    private readonly NumericUpDown collectionBudget=new() {Minimum=64,Maximum=1024,Width=80};
    private readonly NumericUpDown pasteDelay=new() {Minimum=500,Maximum=10000,Increment=250,Width=80};
    private readonly Label collectionCount=new();
    private CollectionCounter? presentedCounter;
    private readonly Panel progressPanel=new() {Dock=DockStyle.Fill};
    private readonly Label collectionDetail=new() {UseMnemonic=false};
    private readonly Label batchDetail=new() {UseMnemonic=false};
    private readonly Label resumeHelp=new() {AutoSize=true,Dock=DockStyle.Fill,Visible=false,Tag="muted"};
    private readonly Button prepareResume=new PaletteButton() {Text="Prepare resume",AutoSize=true,Enabled=false,Visible=false};
    private readonly ComboBox selectedCapture=new() {DropDownStyle=ComboBoxStyle.DropDownList,Width=290};
    private bool updatingCaptureChoices;
    private readonly Label selectionSummary=new() {Tag="muted"};
    private readonly Button clearCollection=new PaletteButton() {Text="Clear Collection",AutoSize=true};
    private readonly Button cancelBatch=new PaletteButton() {Text="Cancel Batch",AutoSize=true,Enabled=false};
    private ToolStripMenuItem? trayCollection,trayClear,trayCancel,trayRestore;
    private readonly List<IdentifyOverlay> identifyOverlays=[];
    private System.Windows.Forms.Timer? identifyTimer;
    internal IReadOnlyList<IdentifyOverlay> IdentificationOverlays=>identifyOverlays;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Controller? Engine {get;set;}
    internal ArrangementPanel Arrangement {get;}=new() {Dock=DockStyle.Fill};

    private sealed class SettingsViewport : Panel
    {
        internal SettingsViewport()
        {
            // WS_EX_COMPOSITED repeatedly repaints descendants even while a
            // large settings window is idle. Buffer only this panel's paint.
            DoubleBuffered=true;
        }
    }

    internal SettingsForm(Settings settings,bool preview=false)
    {
        this.settings=settings;
        AutoScaleMode=AutoScaleMode.Dpi;AutoScaleDimensions=new SizeF(96,96);
        Text="DeskBridge";Font=new Font("Segoe UI",10);Icon=DeskBridgeIcon.Window;
        Size=new Size(1000,790);MinimumSize=new Size(620,450);StartPosition=FormStartPosition.CenterScreen;
        // Keep the current content width while the viewport is resizing.
        // Docking this root would reflow its child windows on every native size.
        var root=new FlowLayoutPanel {AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
            FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(24,20,24,20),Tag="canvas"};
        var controls=new Control[12];
        root.SuspendLayout();
        viewport.Bounds=ClientRectangle;
        Controls.Add(viewport);viewport.Controls.Add(root);
        mode.Items.AddRange(["Host","Client"]);mode.SelectedItem=settings.Mode;LoadRole();
        controls[1]=Row(Field("Mode",mode),Field("Host address",address),Field("TCP port",port));
        var show=new CheckBox {Text="Show",AutoSize=true};show.CheckedChanged+=(_,_)=>pairing.UseSystemPasswordChar=!show.Checked;
        var copy=new PaletteButton {Text="Copy",AutoSize=true};copy.Click+=(_,_)=>Guard(()=>Clipboard.SetText(pairing.Text));
        generate.Click+=(_,_)=>Guard(()=> {Engine?.Disconnect();using var cert=settings.HostCertificate();settings.PairingCode=Pairing.Create(PeerConnection.Fingerprint(cert));pairing.Text=settings.PairingCode;settings.Save();});
        var pairBlock=new TableLayoutPanel {Dock=DockStyle.Fill,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,RowCount=3,ColumnCount=1};
        pairBlock.ColumnStyles.Add(new(SizeType.Percent,100));for(int row=0;row<3;row++)pairBlock.RowStyles.Add(new(SizeType.AutoSize));
        pairBlock.Controls.Add(new Label {Text="Pairing code · generate on Host, then paste the complete code on Surface",AutoSize=true,Dock=DockStyle.Fill},0,0);
        pairing.Dock=DockStyle.Fill;pairing.MinimumSize=new Size(160,0);pairBlock.Controls.Add(pairing,0,1);
        pairBlock.Controls.Add(Row(show,copy,generate),0,2);
        {
            macPairing.Text=settings.MacPairingCode;macPairing.ReadOnly=true;macPairing.Dock=DockStyle.Fill;
            var macCopy=new PaletteButton{Text="Copy Mac code",AutoSize=true};macCopy.Click+=(_,_)=>Guard(()=>{macPairing.Text=settings.EnsureMacPairing();Clipboard.SetText(macPairing.Text);});
            var import=new PaletteButton{Text="Import 1.3.4 settings",AutoSize=true};import.Click+=(_,_)=>Guard(()=>{if(Engine?.Started==true)throw new InvalidOperationException("Disconnect first.");if(!ConfirmImport())return;Settings.ImportLegacy(settings);Imported();MessageBox.Show(this,"Copied legacy settings into DeskBridge2. Original settings unchanged. Exit from the tray and reopen 2.0 before connecting.","Import complete");});
            var macBlock=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=1,RowCount=3};
            macBlock.ColumnStyles.Add(new(SizeType.Percent,100));for(int row=0;row<3;row++)macBlock.RowStyles.Add(new(SizeType.AutoSize));
            macControls=macBlock;macBlock.Controls.Add(new Label{Text="Mac client · TCP "+settings.MacPort+" · separate pairing code",AutoSize=true,Dock=DockStyle.Fill},0,0);
            macBlock.Controls.Add(macPairing,0,1);var rotateMac=new PaletteButton{Text="Revoke Mac pairing",AutoSize=true};
            rotateMac.Click+=(_,_)=>Guard(()=>{
                if(MessageBox.Show(this,"Disconnect sharing and replace the Mac pairing code? Its remembered file approval will be removed.","Revoke Mac pairing",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
                Engine?.Disconnect();using var cert=settings.HostCertificate();
                settings.MacPairingCode=Pairing.Create(PeerConnection.Fingerprint(cert));settings.Save();macPairing.Text=settings.MacPairingCode;
            });
            macBlock.Controls.Add(Row(macCopy,rotateMac,import),0,2);pairBlock.RowCount=4;pairBlock.RowStyles.Add(new(SizeType.AutoSize));pairBlock.Controls.Add(macBlock,0,3);
        }
        controls[2]=pairBlock;
        {
            var enabled=new CheckBox{Text="Enable DeskBridge Mobile · private LAN TCP "+settings.MobilePort,Checked=settings.MobileEnabled,AutoSize=true};
            var mobileCode=new TextBox{ReadOnly=true,UseSystemPasswordChar=true,Dock=DockStyle.Fill,Text=settings.MobilePairingCode,MinimumSize=new Size(160,0)};
            var reveal=new CheckBox{Text="Show",AutoSize=true};reveal.CheckedChanged+=(_,_)=>mobileCode.UseSystemPasswordChar=!reveal.Checked;
            var copyMobile=new PaletteButton{Text="Copy Mobile code",AutoSize=true};copyMobile.Click+=(_,_)=>Guard(()=>{mobileCode.Text=settings.EnsureMobilePairing();Clipboard.SetText(mobileCode.Text);});
            var revoke=new PaletteButton{Text="Revoke / new Mobile code",AutoSize=true};revoke.Click+=(_,_)=>Guard(()=>{Engine?.RevokeMobile();mobileCode.Text=settings.MobilePairingCode;});
            var import20=new PaletteButton{Text="Copy 2.0 settings",AutoSize=true};import20.Click+=(_,_)=>Guard(()=>{if(Engine?.Started==true)throw new InvalidOperationException("Disconnect first");if(!ConfirmImport())return;Settings.Import20(settings);Imported();MessageBox.Show(this,"Copied pairing and layout into DeskBridge22. DeskBridge2 was not changed. Exit this candidate and reopen before connecting. Finish any 2.0 screenshot batch before moving to the candidate.","Restart candidate");});
            var swapped=new CheckBox{Text="Mac client has Swap Control/Command enabled",AutoSize=true,Checked=settings.MobileMacSwap};swapped.CheckedChanged+=(_,_)=>{settings.MobileMacSwap=swapped.Checked;settings.Save();};
            enabled.CheckedChanged+=(_,_)=>Guard(()=>{settings.MobileEnabled=enabled.Checked;if(enabled.Checked)mobileCode.Text=settings.EnsureMobilePairing();settings.Save();Engine?.ApplyPreferences();});
            var block=new TableLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,ColumnCount=1,RowCount=5};block.ColumnStyles.Add(new(SizeType.Percent,100));
            block.Controls.Add(Row(enabled,import20),0,0);block.Controls.Add(mobileCode,0,1);block.Controls.Add(Row(reveal,copyMobile,revoke),0,2);var pairMobile=new PaletteButton{Text="Pair Mobile Device",AutoSize=true};pairMobile.Click+=(_,_)=>Guard(()=>Engine?.PairMobile());block.Controls.Add(Row(swapped,pairMobile),0,3);block.Controls.Add(mobileStatus,0,4);
            mobileControls=block;pairBlock.RowCount=5;pairBlock.RowStyles.Add(new(SizeType.AutoSize));pairBlock.Controls.Add(block,0,4);
        }
        var identify=new PaletteButton {Text="Identify",AutoSize=true};identify.Click+=(_,_)=>Engine?.Identify();
        reset.Click+=(_,_)=>Arrangement.ResetLayout();
        apply.Click+=(_,_)=>Guard(()=> {if(Arrangement.ValidateLayout() is {} error)throw new InvalidOperationException(error);if(!SaveFields())return;Engine?.ApplyLayout();status.Text="Layout saved. Sharing uses the touching edges.";});
        controls[5]=Row(identify,reset,apply,applyLayoutHint);
        clipboard.Checked=settings.Clipboard;clipboard.CheckedChanged+=(_,_)=> {settings.Clipboard=clipboard.Checked;Engine?.ApplyPreferences();};
        for(int i=1;i<=24;i++)emergency.Items.Add("F"+i);emergency.SelectedIndex=settings.EmergencyKey-(int)Keys.F1;
        controls[6]=Row(clipboard,new Label {Text="Emergency return / pause: Ctrl + Alt +",AutoSize=true},emergency);
        if(!preview) {using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");startup.Checked=key?.GetValue("DeskBridge22") is string;}
        startup.CheckedChanged+=(_,_)=>Guard(()=> {
            using var key=Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if(startup.Checked)key.SetValue("DeskBridge22",'"'+Environment.ProcessPath+"\" --background");else key.DeleteValue("DeskBridge22",false);
        });
        diagnostics.Checked=settings.Diagnostics;diagnostics.CheckedChanged+=(_,_)=>{settings.Diagnostics=diagnostics.Checked;Engine?.ApplyPreferences();};
        controls[7]=Row(automatic,startup,diagnostics);
        mouseShortcuts.Checked=settings.MouseShortcuts;softwareShortcuts.Checked=settings.SoftwareMouseShortcuts;middlePaste.Checked=settings.MiddleButtonPaste;
        for(int i=1;i<=24;i++) {captureShortcut.Items.Add("F"+i);pasteShortcut.Items.Add("F"+i);}
        captureShortcut.SelectedIndex=settings.CaptureShortcutKey-(int)Keys.F1;pasteShortcut.SelectedIndex=settings.PasteShortcutKey-(int)Keys.F1;
        var shortcuts=new TableLayoutPanel {AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=new Padding(0,8,0,4)};
        shortcuts.ColumnStyles.Add(new(SizeType.Percent,100));for(int i=0;i<3;i++)shortcuts.RowStyles.Add(new(SizeType.AutoSize));
        shortcuts.Controls.Add(new Label {Text="Mouse shortcuts · configure on Host; see M720-SETUP.txt",AutoSize=true,Dock=DockStyle.Fill},0,0);
        shortcuts.Controls.Add(Row(mouseShortcuts,softwareShortcuts,middlePaste),0,1);
        shortcuts.Controls.Add(Row(Field("Screenshot: Ctrl + Alt + Shift +",captureShortcut),Field("Paste: Ctrl + Alt + Shift +",pasteShortcut)),0,2);
        controls[8]=shortcuts;
        connect.Click+=(_,_)=>Guard(()=> {if(Engine?.Started==true) {Engine.Disconnect();settings.AutoConnect=false;automatic.Checked=false;settings.Save();}else {if(!SaveFields(true))return;Engine?.Connect();}});
        pause.Click+=(_,_)=>Engine?.TogglePause();
        var save=new PaletteButton {Text="Save settings",AutoSize=true};save.Click+=(_,_)=>Guard(()=> {if(!SaveFields())return;status.Text="Settings saved.";});
        collect.Checked=settings.CollectScreenshots;autoClear.Checked=settings.AutoClearScreenshots;collectionLimit.Value=settings.CollectionLimit;collectionBudget.Value=settings.CollectionBudgetMiB;pasteDelay.Value=settings.BatchPasteDelayMs;
        clearCollection.Click+=(_,_)=>ConfirmClear();cancelBatch.Click+=(_,_)=>Engine?.CancelBatch();
        prepareResume.Click+=(_,_)=>Engine?.PrepareBatchResume();
        var copySelected=new PaletteButton {Text="Copy Selected",AutoSize=true};copySelected.Click+=(_,_)=> {if(selectedCapture.SelectedItem is CaptureChoice choice)Engine?.CopySelected(choice.Id);};
        var retrySelected=new PaletteButton {Text="Set retry point",AutoSize=true};retrySelected.Click+=(_,_)=> {if(selectedCapture.SelectedItem is CaptureChoice choice&&Engine?.CollectionBusy==false&&MessageBox.Show(this,"Refocus the destination after this. Next wheel Paste will start at "+choice.Label+". Earlier images are treated as handled. Previously attempted images may already be present; repeating them can duplicate attachments. Set this retry point?","Review retry point",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes)Engine.ArmCollectionRetry(choice.Id);};
        selectedCapture.SelectedIndexChanged+=(_,_)=>{if(!updatingCaptureChoices)UpdateCaptureSummary();};
        restoreBatch.Click+=(_,_)=>Engine?.RestoreLastBatch();
        var collectionPanel=new TableLayoutPanel {Dock=DockStyle.Fill,AutoSize=true,ColumnCount=1,RowCount=7,Margin=new Padding(0,8,0,4)};
        collectionPanel.ColumnStyles.Add(new(SizeType.Percent,100));for(int i=0;i<7;i++)collectionPanel.RowStyles.Add(new(SizeType.AutoSize));
        collectionCount.Font=new Font(Font.FontFamily,12,FontStyle.Bold);
        collectionPanel.Controls.Add(Row(collectionCount,prepareResume,cancelBatch,clearCollection),0,0);
        collectionPanel.Controls.Add(Row(collect,autoClear),0,1);
        collectionPanel.Controls.Add(Row(Field("Images",collectionLimit),Field("Cache limit (MiB)",collectionBudget),Field("Paste spacing (ms)",pasteDelay)),0,2);
        collectionPanel.Controls.Add(Row(Field("Selected screenshot",selectedCapture),copySelected,retrySelected,restoreBatch),0,3);
        progressPanel.Controls.AddRange([batchDetail,collectionDetail]);
        progressPanel.SizeChanged+=(_,_)=>FitProgress();
        progressPanel.FontChanged+=(_,_)=>FitProgress();
        collectionPanel.Controls.Add(progressPanel,0,4);
        collectionPanel.Controls.Add(resumeHelp,0,5);
        collectionPanel.Controls.Add(Row(selectionSummary,new Label{Text="Refocus the destination before using ordinary Ctrl+V.",AutoSize=true,Tag="muted"}),0,6);
        controls[9]=collectionPanel;
        var inspect=new PaletteButton {Text="Diagnostics…",AutoSize=true};
        inspect.Click+=(_,_)=>DiagnosticsView.Open(Settings.Folder,this);
        var files=new PaletteButton {Text="Shared Files…",AutoSize=true};files.Click+=async(_,_)=>{try{if(Engine!=null)await Engine.OpenFiles();}catch(Exception){MessageBox.Show(this,"Shared Files unavailable. Check Host permission and connection.");}};
        controls[10]=Row(connect,pause,files,save,inspect);controls[11]=status;
        BuildSections(root,controls);
        ShowCounter();
        UpdateCaptureSummary();
        if(settings.Mode=="Host"){
            // Keep changing connection text from propagating a remeasure
            // through every settings section while routing input.
            void Reserve(Control item,string longest){
                string original=item.Text;
                item.Text=longest;
                var size=item.GetPreferredSize(Size.Empty);
                item.AutoSize=false;
                item.Size=size;
                item.Text=original;
            }
            Reserve(connectionState,"Listening / connecting");
            Reserve(connect,"Disconnect");
            Reserve(pause,"Resume sharing");
        }
        root.ResumeLayout(false);
        foreach(var choice in new[]{
            ("Follow system",ThemePreference.System),("Light",ThemePreference.Light),("Dark",ThemePreference.Dark)
        }){
            var option=new RadioButton{
                Text=choice.Item1,AccessibleName="Appearance: "+choice.Item1,AutoSize=true,
                Appearance=Appearance.Button,FlatStyle=FlatStyle.Flat,Padding=new Padding(6,2,6,2),
                Checked=(Enum.IsDefined(settings.Appearance)?settings.Appearance:ThemePreference.System)==choice.Item2
            };
            option.CheckedChanged+=(_,_)=>{
                if(!option.Checked)return;
                settings.Appearance=choice.Item2;
                ApplyAppearance();
                if(!preview)Guard(settings.Save);
            };
            appearance.Controls.Add(option);
        }
        mode.SelectedIndexChanged+=(_,_)=> {Engine?.Disconnect();LoadRole();UpdateMode();};UpdateMode();
        FormClosing+=(_,e)=> {if(!exiting){e.Cancel=true;if(OwnerExit is null)Hide();else Exit();}};
        // Apply the latest width once a resize burst settles. Reflowing all of
        // the auto-sized sections for every intermediate size can starve the
        // same message loop that drains the physical-input broker.
        void QueueFit(){
            if(Disposing||IsDisposed)return;
            fitTimer.Stop();
            if(Visible&&WindowState!=FormWindowState.Minimized)fitTimer.Start();
        }
        // A fill-docked AutoScroll panel synchronously measures its children
        // on every intermediate WM_SIZE, even when FitContent is deferred.
        // Resize the viewport and fit its contents in the same settled turn.
        ClientSizeChanged+=(_,_)=>QueueFit();
        VisibleChanged+=(_,_)=>QueueFit();
        fitTimer.Tick+=(_,_)=>{
            fitTimer.Stop();
            if(!Visible||WindowState==FormWindowState.Minimized||viewport.Parent!=this)return;
            viewport.SuspendLayout();
            try{
                viewport.Bounds=ClientRectangle;
                FitContent(root);
            }finally{viewport.ResumeLayout(true);}
        };
        FitContent(root);
        ApplyAppearance();
    }

    private void BuildSections(FlowLayoutPanel root,Control[] previous)
    {

        roomTitle.Font=new Font(Font.FontFamily,24,FontStyle.Bold);
        roomTitle.Margin=new Padding(0,0,0,3);
        connect.Tag="primary";

        var arrangeCaption=new Label{Text="Host layout and connected displays",AutoSize=true,Tag="muted"};
        var displays=new TableLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
            ColumnCount=1,RowCount=4,Padding=new Padding(16,12,16,12),Margin=new Padding(0,0,0,14)};
        displays.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        displays.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        displays.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        displays.RowStyles.Add(new RowStyle(SizeType.Absolute,292));
        displays.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        displays.Controls.Add(Heading("Display arrangement"),0,0);
        displays.Controls.Add(arrangeCaption,0,1);
        displays.Controls.Add(Arrangement,0,2);
        displays.Controls.Add(previous[5],0,3);
        var pairingSection=Section(Heading("Connection and pairing"),previous[1],previous[2]);
        var shotsSection=Section(Heading("Screenshot collection"),previous[9]);
        var options=Section(Heading("Preferences"),previous[6],previous[7],previous[8]);
        var menu=Row(Jump("Displays",displays),Jump("Pairing",pairingSection),
            Jump("Screenshots",shotsSection),Jump("Preferences",options));
        // Isolate routine status text changes from the auto-sized settings tree.
        // Reserve two lines but still grow for long errors and narrow windows.
        var statusRow=new Panel();
        statusRow.Controls.Add(status);
        void FitStatus(){
            int width=statusRow.ClientSize.Width;
            if(width<=0)return;
            int height=Math.Max(status.Font.Height*2+status.Padding.Vertical,status.GetPreferredSize(new Size(width,0)).Height);
            if(statusRow.Height!=height)statusRow.Height=height;
        }
        statusRow.SizeChanged+=(_,_)=>FitStatus();
        status.FontChanged+=(_,_)=>FitStatus();
        status.TextChanged+=(_,_)=>FitStatus();
        var overview=Section(roomTitle,Row(connectionState),statusRow,previous[10],menu,
            new Label{Text="Appearance",AutoSize=true,Tag="muted",Margin=new Padding(0,8,0,2)},appearance);

        Control[] sections=[overview,displays,pairingSection,shotsSection,options];
        root.Controls.AddRange(sections);

        Button Jump(string title,Control target)
        {
            var button=new PaletteButton{Text=title,AutoSize=true};
            button.Click+=(_,_)=>viewport.AutoScrollPosition=new Point(0,target.Top+root.Top+viewport.VerticalScroll.Value);
            return button;
        }
    }

    private Label Heading(string text)=>new(){Text=text,AutoSize=true,
        Font=new Font(Font.FontFamily,15,FontStyle.Bold),Margin=new Padding(0,0,0,8)};

    private static FlowLayoutPanel Section(params Control[] rows)
    {
        var section=new FlowLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
            FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(16,12,16,12),
            Margin=new Padding(0,0,0,14)};
        section.SuspendLayout();
        foreach(Control row in rows){
            row.Dock=DockStyle.None;
            section.Controls.Add(row);
        }
        section.ResumeLayout(false);
        return section;
    }

    internal void ApplyAppearance()
    {
        var current=WindowPalette.Resolve(settings.Appearance);
        if(current==palette)return;
        palette=current;
        current.Apply(this);
        foreach(var bar in bars.Values)bar.SetPalette(current);
        current.Caption(this);
        foreach(var owned in OwnedForms)
            if(owned is PoolView pool)pool.ApplyAppearance(current);
            else {current.Apply(owned);current.Caption(owned);}
        PaintConnectionState();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Palette.Caption(this);
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        ApplyAppearance();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        if(!Visible||viewport?.Controls.Count!=1){base.OnVisibleChanged(e);return;}
        // A show propagates VisibleChanged to each control. Suspending only
        // the root still lets nested auto-sized sections measure every row
        // repeatedly. Resolve children first while their parents are held.
        List<Control> held=[];
        void Hold(Control item){
            if(!item.HasChildren)return;
            item.SuspendLayout();
            held.Add(item);
            if(item==viewport||settings.Mode=="Host")
                foreach(Control child in item.Controls)Hold(child);
        }
        try{
            Hold(viewport);
            base.OnVisibleChanged(e);
        }finally{
            Exception? failure=null;
            for(int i=held.Count-1;i>=0;i--){
                try{held[i].ResumeLayout(true);}
                catch(Exception ex){failure??=ex;}
            }
            if(failure!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
    }

    private void PaintConnectionState()
    {
        connectionState.BackColor=Palette.Field;
        connectionState.ForeColor=connectionState.Text switch
        {
            "Paused"=>Palette.Caution,
            "Connected"=>Palette.Positive,
            _=>Palette.Muted
        };
    }

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var row=new FlowLayoutPanel {Dock=DockStyle.Fill,WrapContents=true,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Padding=new Padding(0,3,0,3),Margin=new Padding(0,3,0,3)};
        foreach(var c in controls) {if(c is Button)c.Padding=new Padding(8,3,8,3);c.Margin=new Padding(0,3,10,3);row.Controls.Add(c);}return row;
    }
    private static FlowLayoutPanel Field(string label,Control input)
    {
        var group=new FlowLayoutPanel {AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
            FlowDirection=FlowDirection.TopDown,WrapContents=false,Margin=Padding.Empty};
        input.AccessibleName=label;
        group.Controls.Add(new Label {Text=label,AutoSize=true,Tag="muted",Margin=new Padding(0,0,0,4)});
        input.Margin=Padding.Empty;group.Controls.Add(input);return group;
    }
    internal static void FitContent(FlowLayoutPanel root)
    {
        if(root.Parent is not Panel panel)return;
        int width=Math.Max(1,panel.ClientSize.Width-SystemInformation.VerticalScrollBarWidth);
        if(root.MaximumSize.Width==width)return;
        using var operation=FlightRecorder.Measure(Op.WindowFit);
        root.SuspendLayout();
        root.MaximumSize=new Size(width,0);
        root.MinimumSize=new Size(width,0);
        foreach(Control section in root.Controls){
            int body=Math.Max(1,width-root.Padding.Horizontal-section.Margin.Horizontal);
            section.SuspendLayout();
            section.MaximumSize=new Size(body,0);
            section.MinimumSize=new Size(body,0);
            if(section is FlowLayoutPanel)
                foreach(Control row in section.Controls){
                    int content=Math.Max(1,body-section.Padding.Horizontal-row.Margin.Horizontal);
                    row.MaximumSize=new Size(content,row.MaximumSize.Height);
                    row.MinimumSize=new Size(content,row.MinimumSize.Height);
                    row.Width=content;
                }
            section.ResumeLayout(true);
        }
        root.ResumeLayout(true);
    }
    protected override void OnShown(EventArgs e) {base.OnShown(e);FitWorkingArea();}
    protected override void OnDpiChanged(DpiChangedEventArgs e) {base.OnDpiChanged(e);RefreshTray();if(IsHandleCreated)BeginInvoke(FitWorkingArea);}
    private void FitWorkingArea()
    {
        var work=Screen.FromControl(this).WorkingArea;
        MinimumSize=new Size(Math.Min(MinimumSize.Width,work.Width),Math.Min(MinimumSize.Height,work.Height));
        Size=new Size(Math.Min(Width,work.Width),Math.Min(Height,work.Height));
        Location=new Point(Math.Clamp(Left,work.Left,Math.Max(work.Left,work.Right-Width)),Math.Clamp(Top,work.Top,Math.Max(work.Top,work.Bottom-Height)));
    }
    private void UpdateMode()
    {
        bool host=(string?)mode.SelectedItem=="Host";roomTitle.Text=host?"DeskBridge Host":"DeskBridge Client";pairing.ReadOnly=host;address.Enabled=!host;Arrangement.Editable=host;apply.Enabled=host;reset.Enabled=host;generate.Enabled=host&&settings.Mode=="Host";
        apply.Visible=reset.Visible=applyLayoutHint.Visible=host;
        if(macControls is not null)macControls.Visible=host&&settings.Mode=="Host";
        if(mobileControls is not null)mobileControls.Visible=host&&settings.Mode=="Host";
        foreach(var c in new Control[] {mouseShortcuts,softwareShortcuts,middlePaste,captureShortcut,pasteShortcut})c.Enabled=host;
        collectionLimit.Minimum=host?Settings.MinimumImages:1;collect.Enabled=host;autoClear.Enabled=host;collectionLimit.Enabled=collectionBudget.Enabled=host;pasteDelay.Enabled=host;
        Arrangement.AccessibleDescription=host?"Host display arrangement":"Display arrangement is controlled by the Host";
        if(connectionState.Text.Length==0){connectionState.Text="Disconnected";PaintConnectionState();}
        if(status.Text.Length==0)status.Text="Ready to configure your connection.";
    }
    private void Guard(Action action)
    {
        try {action();}catch(Exception e) {MessageBox.Show(this,e.Message,"DeskBridge",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
    }
    private void LoadRole()
    {
        var profile=settings.ForRole((string)mode.SelectedItem!);
        address.Text=settings.Host;
        port.Text=profile.Port==0?"":profile.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        pairing.Text=profile.Pairing;
        automatic.Checked=profile.Automatic;
        if(profile.Port==0)status.Text="No saved TCP port. Enter the correct port before connecting.";
    }
    private Func<string,bool>? fixtureConfirm;
    private bool ConfirmEndpoint(string prompt)=>fixtureConfirm?.Invoke(prompt)??
        MessageBox.Show(this,prompt,"DeskBridge connection settings",MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    private bool ConfirmImport()=>ConfirmEndpoint("Replace settings including the saved endpoint and pairing with the imported profile?");
    private void Imported()
    {
        importNeedsRestart=true;
        mode.SelectedItem=settings.Mode;
        LoadRole();UpdateMode();settings.NoteEndpoint(5);
    }
    private bool SaveFields(bool connecting=false)
    {
        if(importNeedsRestart)throw new InvalidOperationException("Exit this candidate and reopen it to use copied settings.");
        string newMode=(string)mode.SelectedItem!;string code=pairing.Text.Trim();
        if(code.Length>0)_=Pairing.Parse(code);
        string host=newMode=="Client"?address.Text.Trim():settings.Host;
        if(!int.TryParse(port.Text.Trim(),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out int requested)||!settings.ValidPort(requested))
            throw new InvalidOperationException("Enter a TCP port from 1024 through 65535 distinct from the Mac and mobile ports.");
        if(newMode=="Client" && (!Settings.ValidAddress(host)||code.Length==0))throw new InvalidOperationException("Enter the desktop hostname/IP and its full pairing code.");
        int screenshot=(int)Keys.F1+captureShortcut.SelectedIndex,paste=(int)Keys.F1+pasteShortcut.SelectedIndex,escape=(int)Keys.F1+emergency.SelectedIndex;
        Settings.ValidateShortcuts(new Settings {CaptureShortcutKey=screenshot,PasteShortcutKey=paste,EmergencyKey=escape});
        bool modeChange=settings.Mode!=newMode;
        var prior=settings.ForRole(newMode);
        bool changed=host!=settings.Host||requested!=prior.Port;
        bool connectionChange=modeChange||changed||settings.PairingCode!=code;
        if(modeChange&&!settings.ValidPort(settings.Port))throw new InvalidOperationException("Save a valid port for the current role first.");
        if(modeChange&&Engine?.CanChangeMode==false)throw new InvalidOperationException("Wait for screenshot collection work to finish before changing mode.");
        if(modeChange||changed){
            string target=newMode=="Client"?$"Client destination {host} on TCP {requested}":$"Host listener on TCP {requested}";
            if(!ConfirmEndpoint($"Save {target}?")){
                settings.NoteEndpoint(4,prior.Port,host!=settings.Host);
                mode.SelectedItem=settings.Mode;LoadRole();return false;
            }
        }
        if(connectionChange&&!modeChange)Engine?.Disconnect();
        var current=settings.ForRole(settings.Mode);
        var previous=settings.OtherConnection;
        var approvals=settings.RememberedFiles;
        string oldHost=settings.Host;
        try{
            if(modeChange)settings.OtherConnection=current;
            settings.Mode=newMode;settings.Host=host;settings.Port=requested;settings.PairingCode=code;
            settings.AutoConnect=connecting||automatic.Checked;
            settings.Clipboard=clipboard.Checked;settings.EmergencyKey=(int)Keys.F1+emergency.SelectedIndex;
            settings.MouseShortcuts=mouseShortcuts.Checked;settings.SoftwareMouseShortcuts=softwareShortcuts.Checked;settings.MiddleButtonPaste=middlePaste.Checked;
            settings.CaptureShortcutKey=screenshot;settings.PasteShortcutKey=paste;
            if(newMode=="Host") {settings.CollectScreenshots=collect.Checked;settings.AutoClearScreenshots=autoClear.Checked;settings.CollectionLimit=(int)collectionLimit.Value;settings.CollectionBudgetMiB=(int)collectionBudget.Value;settings.BatchPasteDelayMs=(int)pasteDelay.Value;}
            settings.Save();
        }catch{
            settings.OtherConnection=previous;settings.Mode=current.Mode;settings.Host=oldHost;settings.Port=current.Port;
            settings.PairingCode=current.Pairing;settings.AutoConnect=current.Automatic;settings.RememberedFiles=approvals;
            LoadRole();throw;
        }
        if(modeChange||changed)settings.NoteEndpoint(2,prior.Port,host!=oldHost);
        automatic.Checked=settings.AutoConnect;
        if(modeChange)UpdateMode();
        if(modeChange&&Engine is not null)Engine=Engine.RecreateForMode();else Engine?.ApplyPreferences();
        if(connectionChange && newMode=="Host") {using var cert=settings.HostCertificate();pairing.Text=settings.PairingCode;}
        return true;
    }
    internal void CreateTray()
    {
        if(tray is not null)return; // One registration per application instance.
        trayStatus=new(status.Text) {Enabled=false};trayConnect=new(connect.Text,null,(_,_)=>connect.PerformClick());trayPause=new("Pause sharing",null,(_,_)=>Engine?.TogglePause());
        var menu=new ContextMenuStrip();menu.Items.Add("Open Settings",null,(_,_)=>Open());menu.Items.Add(trayConnect);menu.Items.Add(trayStatus);menu.Items.Add(trayPause);
        trayCollection=new(collectionCount.Text) {Enabled=false};trayClear=new("Clear Collection",null,(_,_)=>ConfirmClear()) {Enabled=clearCollection.Enabled};trayCancel=new("Cancel Batch",null,(_,_)=>Engine?.CancelBatch()) {Enabled=cancelBatch.Enabled};
        menu.Items.Add(new ToolStripSeparator());menu.Items.Add(trayCollection);menu.Items.Add(trayClear);menu.Items.Add(trayCancel);menu.Items.Add(new ToolStripMenuItem("Ordinary paste: physical Ctrl+V") {Enabled=false});
        trayRestore=new("Restore Last Batch",null,(_,_)=>Engine?.RestoreLastBatch()) {Enabled=restoreBatch.Enabled};menu.Items.Add(trayRestore);
        AddCaptureBar(menu);
        menu.Items.Add("Start with Windows",null,(_,_)=>startup.Checked=!startup.Checked);menu.Items.Add(new ToolStripSeparator());menu.Items.Add("Exit",null,(_,_)=>Exit());
        tray=new NotifyIcon {Text="DeskBridge",ContextMenuStrip=menu};RefreshTray();tray.Visible=true;tray.DoubleClick+=(_,_)=>Open();
    }
    internal void ConnectionChanged(string message,bool started)
    {
        status.Text=message;connect.Text=started?"Disconnect":"Connect";pause.Text=Engine?.Paused==true?"Resume sharing":"Pause sharing";
        if(trayStatus is not null)trayStatus.Text=message;
        if(trayConnect is not null)trayConnect.Text=started?"Disconnect":"Connect";
        if(trayPause is not null)trayPause.Text=pause.Text;
        trayConnection=message.StartsWith("Connected",StringComparison.Ordinal)?"Connected":message.StartsWith("Disconnected",StringComparison.Ordinal)?"Disconnected":Engine?.Connected==true?"Connected":started?"Connecting":"Disconnected";
        if(Engine?.Paused==true)trayConnection="Paused";
        connectionState.Text=Engine?.Paused==true?"Paused":
            !started?"Disconnected":Engine?.Connected==true||
            Engine is null&&message.StartsWith("Connected",StringComparison.Ordinal)?"Connected":"Listening / connecting";
        PaintConnectionState();
        RefreshTray();
    }
    private void RefreshTray()
    {
        TrayUpdated?.Invoke(counter.Captured);
        if(tray is null)return;
        trayCounter.Update(counter.Captured,DeviceDpi,icon=>tray.Icon=icon);
        string tooltip=counter.Tooltip(trayConnection);tray.Text=tooltip[..Math.Min(63,tooltip.Length)];
    }
    internal void ShowIdentification(string device,IReadOnlyList<DisplayInfo> displays,IReadOnlyList<LayoutDisplay>? layout=null)
    {
        if(IsDisposed||identifyTimer is not null)return;
        var targets=layout is null
            ?displays.Select((display,index)=>(display.Id,Label:device==DeviceSlots.Surface?$"Local {index+1}":LayoutView.Badge(device,index+1)))
            :layout.Where(item=>item.Device==device).Select((item,index)=>(item,Number:index+1))
                .Where(target=>target.item.Available)
                .Select(target=>(target.item.Display.Id,Label:LayoutView.Badge(device,target.Number)));
        try {
            foreach(var (id,label) in targets){
                var display=displays.FirstOrDefault(local=>local.Id==id);
                if(display is null)continue;
                var overlay=new IdentifyOverlay(display,label,device,Palette);
                identifyOverlays.Add(overlay);
                overlay.Show();
            }
            if(identifyOverlays.Count==0)return;
            identifyTimer=new(){Interval=IdentifyOverlay.DurationMs};
            identifyTimer.Tick+=(_,_)=>DismissIdentification();
            identifyTimer.Start();
        }catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException){
            DismissIdentification();
            FlightRecorder.Note(FlightId.Exception,e.HResult,FlightRecorder.GetCurrentThreadId());
        }
    }
    internal void DismissIdentification()
    {
        identifyTimer?.Dispose();identifyTimer=null;
        foreach(var overlay in identifyOverlays)overlay.Dispose();
        identifyOverlays.Clear();
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing) {DisposeBars();fitTimer.Dispose();DismissIdentification();if(tray is not null) {var menu=tray.ContextMenuStrip;tray.Visible=false;tray.Dispose();tray=null;menu?.Dispose();}trayCounter.Dispose();}
        base.Dispose(disposing);
    }
    internal void Open() {Show();WindowState=FormWindowState.Normal;Activate();}
    internal Action? OwnerExit;
    internal async void Exit(bool fromRecovery=false)
    {
        if(!fromRecovery&&OwnerExit is {} request){request();return;}
        if(exiting||exitPending)return;
        exitPending=true;
        try {
            if(Engine is not null&&!await Engine.PrepareCollectionExit()){
                CollectionNotification("Cleanup is pending; DeskBridge stays open. See Settings for details.");return;
            }
            exiting=true;Engine?.Dispose();tray?.Dispose();Close();Application.ExitThread();
        }catch(Exception e){
            if(!fromRecovery)MessageBox.Show(this,"Collection save failed: "+e.Message+". DeskBridge stays open to protect queued screenshots.","DeskBridge");
        }finally{exitPending=false;}
    }
    private sealed record CaptureChoice(string Id,string Label) {public override string ToString()=>Label;}
    internal void MobileStatus(string text)=>mobileStatus.Text=text;
    // Keep cancellation available immediately. Rendering may follow on a
    // later turn without enabling destructive actions against an active batch.
    internal void SetCollectionState(CollectionState state,bool busy)
    {
        counter=CollectionCounter.From(state);
        if(busy||state.Batch is null)prepareResume.Enabled=false;
        clearCollection.Enabled=!busy&&state.Entries.Count>0;cancelBatch.Enabled=busy;
        restoreBatch.Enabled=!busy&&state.Entries.Count==0&&state.Recovery is not null;if(trayRestore is not null)trayRestore.Enabled=restoreBatch.Enabled;
        if(trayClear is not null)trayClear.Enabled=clearCollection.Enabled;
        if(trayCancel is not null)trayCancel.Enabled=busy;
    }
    internal void CollectionChanged(CollectionState state,string detail,bool busy)
    {
        SetCollectionState(state,busy);
        if(presentedCounter!=counter){
            presentedCounter=counter;
            ShowCounter();
            if(trayCollection is not null)trayCollection.Text=collectionCount.Text;
            RefreshTray();
        }
        collectionDetail.Text=detail;
        PresentBatch(state,busy);
        FitProgress();
        if((string?)mode.SelectedItem=="Client") {collect.Checked=state.Enabled;autoClear.Checked=state.AutoClear;collectionLimit.Minimum=1;collectionLimit.Value=state.Limit;collectionBudget.Value=state.BudgetMiB;pasteDelay.Value=state.PasteDelayMs;}
        UpdateCaptureChoices(state.Entries);
    }

    private void UpdateCaptureChoices(List<ScreenshotEntry> entries)
    {
        var choices=entries.OrderBy(entry=>entry.Sequence)
            .Select(entry=>new CaptureChoice(entry.Id,$"#{entry.Sequence} · {entry.Device} · {entry.State}")).ToArray();
        var items=selectedCapture.Items;
        if(choices.SequenceEqual(items.Cast<CaptureChoice>()))return;

        // Keep native rows that are still present and restore selection by ID.
        // A count or status update does not need to reset the drop-down.
        string? selected=(selectedCapture.SelectedItem as CaptureChoice)?.Id;
        var retained=choices.Select(choice=>choice.Id).ToHashSet();
        updatingCaptureChoices=true;
        selectedCapture.BeginUpdate();
        try{
            for(int i=items.Count-1;i>=0;i--)
                if(items[i] is CaptureChoice current&&!retained.Contains(current.Id))items.RemoveAt(i);
            for(int i=0;i<choices.Length;i++){
                var choice=choices[i];
                if(i<items.Count&&items[i] is CaptureChoice current&&current.Id==choice.Id){
                    if(current!=choice)items[i]=choice;
                }else{
                    for(int next=i+1;next<items.Count;next++)
                        if(items[next] is CaptureChoice moved&&moved.Id==choice.Id){items.RemoveAt(next);break;}
                    items.Insert(i,choice);
                }
            }
            int index=Array.FindIndex(choices,choice=>choice.Id==selected);
            selectedCapture.SelectedIndex=index>=0?index:choices.Length>0?0:-1;
        }finally{
            updatingCaptureChoices=false;
            selectedCapture.EndUpdate();
        }
        UpdateCaptureSummary();
    }

    // Changing AutoSize labels in these nested flow/table panels measures
    // the entire settings form. Reserve a common line, growing for longer
    // captions (e.g. restored collections) without clipping their text.
    private static void Caption(Label label,string text,string reserve)
    {
        if(label.Text==text)return;
        label.Text=text;
        var actual=label.GetPreferredSize(Size.Empty);
        var space=TextRenderer.MeasureText(reserve,label.Font);
        label.Size=new Size(Math.Max(actual.Width,space.Width),Math.Max(actual.Height,space.Height));
    }
    private void ShowCounter()=>Caption(collectionCount,counter.Label,"Screenshots: 20/20 · 20 pending");
    private void UpdateCaptureSummary()=>Caption(selectionSummary,selectedCapture.SelectedItem is CaptureChoice choice
        ?"Selected: "+choice.Label:"No screenshot selected","Selected: #0000000000 · Desktop · Captured");

    // Changing an AutoSize label or toggling a table row remeasures the
    // entire settings form. Keep space for ordinary wrapped progress. Grow
    // for longer messages, including interrupted batches, at the actual DPI.
    private void FitProgress()
    {
        int width=progressPanel.ClientSize.Width;
        if(width<=0)return;
        int HeightFor(Label label)=>label.Text.Length==0?0:label.GetPreferredSize(new Size(width,0)).Height;
        int batch=HeightFor(batchDetail),detail=HeightFor(collectionDetail);
        batchDetail.SetBounds(0,0,width,batch);
        collectionDetail.SetBounds(0,batch,width,detail);
        int height=Math.Max(3*progressPanel.Font.Height,batch+detail);
        if(progressPanel.Height!=height)progressPanel.Height=height;
    }
    private void PresentBatch(CollectionState state,bool busy)
    {
        var batch=state.Batch;
        var interrupted=batch?.State is "Cancelled" or "Uncertain" or "Failed";
        prepareResume.Visible=interrupted&&(string?)mode.SelectedItem=="Host";
        resumeHelp.Visible=interrupted;
        if(batch is null){batchDetail.Text="";prepareResume.Enabled=false;return;}

        bool needReceipt=batch.Remote&&batch.Dispatched&&!batch.ReceiptConfirmed;
        int remaining=batch.Entries.Count-batch.Issued;
        var status=interrupted?"Interrupted":batch.State=="Completed"?"Dispatched":batch.State;
        string pending=needReceipt||batch.Prepared>batch.Issued?"not confirmed dispatched":"remaining";
        string summary=$"{status} · {batch.Issued}/{batch.Entries.Count} paste commands dispatched · {remaining} {pending}";
        if(interrupted&&batch.Detail.Length>0&&batch.Detail!=collectionDetail.Text)
            summary+="\n"+batch.Detail;
        batchDetail.Text=summary;
        prepareResume.Enabled=interrupted&&state.Enabled&&!busy&&state.RetryFromId is null&&
            (needReceipt||remaining>0&&batch.Prepared==batch.Issued);
        if(!interrupted)return;

        string target=batch.Target.Length>0?batch.Target:batch.Remote?"Surface":"Desktop";
        resumeHelp.Text=needReceipt
            ?"Receipt pending. Use Prepare resume on the Host, or refocus the original destination and use screenshot Paste to check the receipt first."
            :batch.Prepared>batch.Issued
                ?"One paste may have been issued. Review what arrived before choosing Set retry point."
                :remaining==0?"All commands were issued. Check what the application accepted before retrying."
                :$"Return to {target}, refocus the original application, and use screenshot Paste (wheel button or configured shortcut).";
    }
    internal CollectionCounter CounterForTest=>counter;
    private void ConfirmClear() {if(Engine?.CollectionSlots>0&&MessageBox.Show(this,"Begin a fresh collection by discarding active screenshots and pending/failed slots? Ordinary clipboard and completed recovery stay unchanged.","Clear Collection",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes)Engine.ClearCollection();}
    internal void CollectionNotification(string message)=>tray?.ShowBalloonTip(5000,"DeskBridge screenshots",message,ToolTipIcon.Info);
    protected override void WndProc(ref Message m)
    {
        FlightRecorder.NoteWindowAction(settings.Mode=="Host"?1:2,m.Msg,m.WParam);
        if((m.Msg==0x305||m.Msg==0x306)&&Engine?.CollectionMessage(m.Msg,m.WParam)==true)return;
        if(m.Msg==0x31D)Engine?.ClipboardChanged();
        if(m.Msg==0x2B1)Engine?.SessionChanged((int)m.WParam);
        base.WndProc(ref m);
        if(m.Msg is 0x007e or 0x02e0 or 0x001a)ScheduleBars();
        if(m.Msg is 0x001A or 0x031A)ApplyAppearance();
    }
}
