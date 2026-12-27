using System;
using System.Drawing;
using System.Windows.Forms;
using System.IO;

sealed partial class Studio : Form {
    internal Mix mix=new Mix();
    readonly Player player=new Player();
    readonly Timer timer=new Timer{Interval=40};
#if M15
    readonly FlowLayoutPanel lanes=new StudioFlowPanel{Role=GlassPaneRole.Canvas,Dock=DockStyle.Fill,
        AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false};
    readonly Label status=new StudioGlassLabel{Dock=DockStyle.Top,Height=32,TextAlign=ContentAlignment.MiddleLeft};
#else
    readonly FlowLayoutPanel lanes=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,
        FlowDirection=FlowDirection.TopDown,WrapContents=false};
    readonly Label status=new Label{Dock=DockStyle.Top,Height=32,TextAlign=ContentAlignment.MiddleLeft};
#endif
    readonly TrackBar seek=new TrackBar{Dock=DockStyle.Top,Maximum=1,TickStyle=TickStyle.None};
    int frame;
    bool dirty;
    string file;
#if M15
    string fault;
    readonly Label header=new StudioGlassLabel{Header=true,Dock=DockStyle.Top,Height=44,TextAlign=ContentAlignment.MiddleLeft,
        Text="DTM  /  STUDIO    ・    オーディオワークスペース",AutoEllipsis=true};
    readonly Label notice=new StudioGlassLabel{Dock=DockStyle.Bottom,Height=48,TextAlign=ContentAlignment.MiddleLeft};
    StudioButton transportButton;
    readonly ToolTip help=new ToolTip();
    bool resizingLanes;
    internal Studio(Player output=null) {
        if(output!=null) player=output;
#else
    internal Studio() {
#endif
        Text="DTM   /   48 kHz   •   PCM 16";
        Font=new Font("Yu Gothic UI",10);
        BackColor=Color.FromArgb(22,26,36); ForeColor=Color.WhiteSmoke;
        ClientSize=new Size(990,540); MinimumSize=new Size(920,400);
#if M15
        var bar=new StudioFlowPanel{Role=GlassPaneRole.Strip,Dock=DockStyle.Top,Height=54};
#else
        var bar=new FlowLayoutPanel{Dock=DockStyle.Top,Height=54};
#endif
        Controls.AddRange(new Control[]{lanes,seek,status,bar});
#if M15
        // Native WinForms typography and per-monitor scaling; palette from DESIGN.md.
        AutoScaleMode=AutoScaleMode.Dpi;
        var work=Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0,0,1280,800);
        ClientSize=new Size(Math.Min(1200,Math.Max(900,work.Width-32)),
            Math.Min(720,Math.Max(580,work.Height-56)));
        MinimumSize=new Size(940,620);
        BackColor=StudioTheme.Canvas; ForeColor=StudioTheme.Text;
        lanes.BackColor=StudioTheme.Canvas; lanes.ForeColor=StudioTheme.Text;
        lanes.Padding=new Padding(StudioTheme.S8);
        lanes.AccessibleName="オーディオトラック一覧";
        lanes.ClientSizeChanged+=(o,e)=>ResizeLanes();
        lanes.Layout+=(o,e)=>ResizeLanes();
        Resize+=(o,e)=>ResizeLanes();
        seek.BackColor=StudioTheme.Surface;
        seek.AccessibleName="再生位置（フレーム）";
        status.Height=40;
        status.Padding=new Padding(StudioTheme.S12,0,StudioTheme.S12,0);
        status.BackColor=StudioTheme.Surface;
        status.Font=new Font(Font.FontFamily,12,FontStyle.Bold);
        status.AutoEllipsis=true;
        status.AccessibleName="再生位置・プロジェクト状態";
        header.BackColor=StudioTheme.Canvas; header.ForeColor=StudioTheme.Text;
        header.Padding=new Padding(StudioTheme.S16,0,StudioTheme.S16,0);
        header.Font=new Font(Font.FontFamily,14,FontStyle.Bold);
        notice.BackColor=StudioTheme.Surface; notice.ForeColor=StudioTheme.Secondary;
        notice.Padding=new Padding(StudioTheme.S12,0,StudioTheme.S12,0);
        notice.AccessibleName="状態・キーボード操作・安全上の注意";
        Controls.Add(notice);
        notice.SendToBack();
        StudioTheme.Strip(bar,"プロジェクト",StudioTheme.Secondary,88);
        SetupEditor(bar);
#endif
        ButtonFor(bar,"新規",()=>{ if(CanLeave()) ResetMix(new Mix(),null); });
        ButtonFor(bar,"開く",Open);
        ButtonFor(bar,"＋ WAV",Import);
        ButtonFor(bar,"保存",()=>Save(false,false));
        ButtonFor(bar,"別名保存",()=>Save(false,true));
        ButtonFor(bar,"WAV 出力",()=>Save(true,true));
#if M15
        bar.Controls.Add(StudioTheme.Section("再生操作",StudioTheme.Accent,72));
#endif
        ButtonFor(bar,"先頭",()=>Jump(0));
#if M15
        transportButton=(StudioButton)ButtonFor(bar,"再生 / 停止",Toggle);
#else
        ButtonFor(bar,"再生 / 停止",Toggle);
#endif
#if M15
        bar.SendToBack();
        Controls.Add(header);
        header.SendToBack();
        FormClosed+=(o,e)=>help.Dispose();
#endif
        seek.Scroll+=(o,e)=>Safe(()=>Jump(seek.Value));
#if M15
        timer.Tick+=(o,e)=>Poll();
#else
        timer.Tick+=(o,e)=>Safe(()=>{
            frame=Math.Min(player.Position,mix.Frames);
            if(frame>=mix.Frames) Stop();
            UpdateTime();
        });
#endif
        FormClosing+=(o,e)=>{ e.Cancel=true; Safe(()=>{ Stop(); e.Cancel=!CanLeave(); }); };
        FormClosed+=(o,e)=>timer.Dispose();
        RefreshTracks();
    }
    void Safe(Action a) {
        try { a(); } catch(Exception ex) {
            try { Stop(); } catch(Exception cleanup) { ex=new AggregateException(ex,cleanup); }
            string reason=ex is UnauthorizedAccessException ? "書き込み・読み取り権限を確認してください。" :
                ex is InvalidDataException || ex is EndOfStreamException ? "データ形式や長さを確認してください。WAV は 48 kHz・16 bit PCM のみ対応です。" :
                ex is IOException ? "ファイルの競合、空き容量、使用状況を確認してください。" :
                "操作に失敗しました。";
            MessageBox.Show(this,reason+"\n"+ex.Message,"DTM",MessageBoxButtons.OK,MessageBoxIcon.Error);
        }
    }
    Button ButtonFor(Control panel,string text,Action action) {
#if M15
        var b=new StudioButton{Text=text,Width=102,Height=38,FlatStyle=FlatStyle.Flat,
#else
        var b=new Button{Text=text,Width=102,Height=38,FlatStyle=FlatStyle.Flat,
#endif
            BackColor=Color.FromArgb(37,58,77)};
        b.FlatAppearance.BorderSize=0;
#if M15
        b.Height=StudioTheme.ControlHeight;
        b.Width=panel.Name=="プロジェクト" ? (text=="再生 / 停止" ? 112 : 88)
            : text=="録音…" ? 76 : 92;
        StudioTheme.Action(b,primary:text=="再生 / 停止",destructive:text=="録音…" || text=="削除" || text=="MIDI 削除");
#endif
        b.Click+=(o,e)=>Safe(action);
        panel.Controls.Add(b);
        return b;
    }
    internal static bool ResolveChanges(DialogResult choice,Func<bool> save) {
        return choice==DialogResult.No || (choice==DialogResult.Yes && save());
    }
    bool CanLeave() {
        if(!dirty) return true;
        var choice=MessageBox.Show(this,"変更を保存しますか？\n「いいえ」で変更を破棄します。","DTM",
            MessageBoxButtons.YesNoCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button3);
        return ResolveChanges(choice,()=>Save(false,false));
    }
    internal void ResetMix(Mix next,string path) {
#if M15
        fault=null;
#endif
        Stop(); mix=next; file=path; frame=0; dirty=false;
#if M15
        model=null;
        RebuildModel();
#endif
        RefreshTracks();
    }
#if M15
    internal void OpenFile(string path) {
        if(!string.Equals(Path.GetExtension(path),".dtm2",StringComparison.OrdinalIgnoreCase)) {
            ResetMix(Project.Load(path),null);
            dirty=true;
            UpdateTime();
            return;
        }
        var loaded=Dtm2.Load(path);
        Stop();
        mix=loaded.Mix; model=loaded.Model; file=path;
        frame=0; dirty=false; fault=null;
        RefreshTracks();
    }
#endif
    void Open() {
        Stop();
#if M15
        using(var d=new OpenFileDialog{Filter="DTM2 / DTM1|*.dtm2;*.dtm"}) {
            if(d.ShowDialog(this)==DialogResult.OK && CanLeave()) OpenFile(d.FileName);
        }
#else
        using(var d=new OpenFileDialog{Filter="DTM|*.dtm"}) {
            if(d.ShowDialog(this)==DialogResult.OK && CanLeave()) ResetMix(Project.Load(d.FileName),d.FileName);
        }
#endif
    }
    void Import() {
#if M15
        RequirePlain();
#endif
        Stop();
        using(var d=new OpenFileDialog{Filter="PCM 16 bit / 48 kHz|*.wav",Multiselect=true}) {
            if(d.ShowDialog(this)!=DialogResult.OK) return;
            var next=new Mix(); next.AddRange(mix);
            foreach(string path in d.FileNames) next.Import(path);
            mix=next; dirty=true;
#if M15
            RebuildModel();
#endif
            RefreshTracks();
        }
    }
#if M15
    internal Func<string> PickProjectPath;
#endif
    internal bool Save(bool export,bool choose) {
        if(!export && !choose && !dirty && file!=null && File.Exists(file)) return true;
        Stop();
        string path=file;
        if(choose || path==null) {
#if M15
            if(!export && PickProjectPath!=null) {
                path=PickProjectPath();
                if(path==null) return false;
            } else
            using(var d=new SaveFileDialog{Filter=export?"WAV|*.wav":"DTM2|*.dtm2",OverwritePrompt=false}) {
#else
            using(var d=new SaveFileDialog{Filter=export?"WAV|*.wav":"DTM|*.dtm",OverwritePrompt=false}) {
#endif
                if(d.ShowDialog(this)!=DialogResult.OK) return false;
                path=d.FileName;
            }
        }
        bool replace=!export && File.Exists(path);
        if(replace && MessageBox.Show(this,path+"\n既存のファイルを置き換えますか？","DTM",
            MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
            return false;
#if M15
        if(!export) Dtm2.Save(path,mix,model,replace);
        else Project.Save(path,mix,true,false);
#else
        Project.Save(path,mix,export,replace);
#endif
        if(!export) { dirty=false; file=path; }
        UpdateTime();
        return true;
    }
#if M15
    internal void Poll() {
        if(!player.Running) return;
        try {
            frame=player.Position;
            if(frame>=mix.Frames && !player.Pending && !seek.Capture) Stop();
            else UpdateTime();
        } catch(Exception ex) {
            timer.Stop();
            fault="出力停止 / "+ex.Message+" "+ex.InnerException?.Message;
            try { player.Dispose(); } catch(Exception cleanup) { fault+=" / "+cleanup.Message; }
            UpdateTime();
        }
    }
#endif
    void Stop() {
#if M15
        try { if(player.Running) frame=Math.Min(mix.Frames,player.Position); }
        catch(Exception ex) {
            fault="出力停止 / "+ex.Message+" "+ex.InnerException?.Message;
            timer.Stop();
            UpdateTime();
            throw;
        }
#else
        if(player.Running) frame=Math.Min(mix.Frames,player.Position);
#endif
        timer.Stop(); player.Dispose(); UpdateTime();
    }
    internal void Jump(int target) {
#if M15
        if(player.Running) {
            player.Seek(target);
            UpdateTime();
            return;
        }
#endif
        bool resume=player.Running;
        Stop(); frame=target;
        if(resume && frame<mix.Frames) Toggle();
        UpdateTime();
    }
    internal void Toggle() {
        if(player.Running) { Stop(); return; }
        if(mix.Frames==0) return;
        if(frame>=mix.Frames) frame=0;
#if M15
        fault=null;
#endif
        player.Start(mix,frame); timer.Start(); UpdateTime();
    }
    void Changed() {
        dirty=true;
#if M15
        if(player.Running) player.Change(mix);
#else
        if(player.Running) Safe(()=>Jump(Math.Min(player.Position,mix.Frames)));
#endif
        UpdateTime();
    }
    void UpdateTime() {
#if M15
        if(!seek.Capture || !player.Running)
#endif
            seek.Value=Math.Min(frame,seek.Maximum);
#if M15
        status.Text=$"{(player.Running ? "▶ 再生中" : "■ 停止")}   {frame/48000.0:F2} / {mix.Frames/48000.0:F2} 秒     |     {mix.Count:00} トラック   |   {Path.GetFileName(file)??"新規"}   {(dirty?"● 未保存":file==null?"変更なし":"保存済み")}";
        status.ForeColor=player.Running ? StudioTheme.Accent : StudioTheme.Text;
        if(transportButton!=null) transportButton.Active=player.Running;
        string banner=InputBlocked
            ? "入力停止未確認・録音無効。Windowsのマイクを確認し、保存後に終了してください。"
            : fault ?? (player.Pending ? "シーク待機中・位置変更を反映中" : "Space 再生/停止（ボタン・入力欄以外）  ・  Ctrl+S 保存  ・  Ctrl+Z / Y 編集を戻す・やり直す");
        // Keep quarantine and output failures prominent even if the long title bar cannot fit.
        notice.Text=banner;
        notice.ForeColor=InputBlocked || fault!=null ? StudioTheme.Danger : StudioTheme.Secondary;
        if(help.GetToolTip(notice)!=banner) help.SetToolTip(notice,banner);
        UpdateActions();
        Text=(InputBlocked?"入力停止未確認・録音無効 / Windowsのマイクを確認し保存後に終了 / ":"")+
            (Arranged?"DTM   /   クリップ配置・DTM2保存対応   /   ":"DTM   /   ")+(fault ?? player.Status)+(player.Pending?"   シーク待機中":"");
        foreach(Control row in lanes.Controls)
            foreach(Control child in row.Controls)
                if(child is Panel) child.Invalidate();
#else
        status.Text=String.Format("   {0}    {1:F2} / {2:F2} 秒     |     {3}   {4}      Space 再生/停止（ボタン・入力欄以外）    Ctrl+S 保存",
            player.Running?"再生中":"停止",frame/48000.0,mix.Frames/48000.0,
            Path.GetFileName(file)??"新規",dirty?"* 未保存":"");
        lanes.Invalidate(true);
#endif
    }
#if M15
    void ResizeLanes() {
        if(resizingLanes) return;
        resizingLanes=true;
        try {
        int viewport=Math.Min(lanes.ClientSize.Width,ClientSize.Width);
        int available=Math.Max(StudioTheme.Px(lanes,820),viewport-lanes.Padding.Horizontal-SystemInformation.VerticalScrollBarWidth-StudioTheme.Px(lanes,8));
        foreach(Control c in lanes.Controls) {
            if(c is not FlowLayoutPanel row) continue;
            // The waveform owns all spare horizontal space. On very narrow/high-DPI
            // layouts the track list can scroll horizontally rather than hiding controls.
            Panel wave=null;
            int used=row.Padding.Horizontal;
            foreach(Control child in row.Controls) {
                if(child is Panel p && p.Name=="waveform") { wave=p; used+=p.Margin.Horizontal; }
                else used+=child.Width+child.Margin.Horizontal;
            }
            if(wave!=null) {
                int minimum=StudioTheme.Px(row,160);
                int target=Math.Max(available,used+minimum);
                if(wave.Width!=target-used) wave.Width=target-used;
                if(row.Width!=target) row.Width=target;
            }
        }
        } finally { resizingLanes=false; }
    }
#endif
    void RefreshTracks() {
#if M15
        RefreshChoices();
#endif
        while(lanes.Controls.Count>0) lanes.Controls[0].Dispose();
        int length=mix.Frames;
        seek.Maximum=Math.Max(1,length);
        frame=Math.Min(frame,length);
#if M15
        if(mix.Count==0) {
            var empty=new Label{BackColor=Color.Transparent,Text="オーディオトラックがありません。  ＋ WAV または MIDI 読込 で素材を追加してください。\nMIDIだけのプロジェクトもここから再生できます。",ForeColor=StudioTheme.Secondary,
                Width=StudioTheme.Px(lanes,780),Height=StudioTheme.Px(lanes,64),Padding=new Padding(StudioTheme.S12),TextAlign=ContentAlignment.MiddleLeft};
            lanes.Controls.Add(empty);
        }
        int trackNumber=0;
#endif
        foreach(var t in mix) {
#if M15
            var row=new StudioFlowPanel{Role=GlassPaneRole.Card,Width=866,Height=88,Padding=new Padding(6),
#else
            var row=new FlowLayoutPanel{Width=866,Height=88,Padding=new Padding(6),
#endif
                BackColor=Color.FromArgb(34,40,53)};
            var name=new Label{Text=t.Name,Width=146,AutoEllipsis=true,Height=46,UseMnemonic=false};
#if M15
            var gain=new StudioMixerControl(false,t.Gain);
            var pan=new StudioMixerControl(true,t.Pan);
            var mute=new StudioGlassCheckBox{Text="消音",Checked=t.Mute,Width=65};
            var solo=new StudioGlassCheckBox{Text="ソロ",Checked=t.Solo,Width=60};
#else
            var gain=new NumericUpDown{Maximum=200,Value=t.Gain,Width=64};
            var pan=new NumericUpDown{Minimum=-100,Maximum=100,Value=t.Pan,Width=64};
            var mute=new CheckBox{Text="消音",Checked=t.Mute,Width=65};
            var solo=new CheckBox{Text="ソロ",Checked=t.Solo,Width=60};
#endif
            gain.ValueChanged+=(o,e)=>{t.Gain=(int)gain.Value; Changed();};
            pan.ValueChanged+=(o,e)=>{t.Pan=(int)pan.Value; Changed();};
            mute.CheckedChanged+=(o,e)=>{t.Mute=mute.Checked; Changed();};
            solo.CheckedChanged+=(o,e)=>{t.Solo=solo.Checked; Changed();};
            var wave=new Panel{Width=203,Height=64,BackColor=BackColor};
#if M15
            row.BackColor=StudioTheme.Surface;
            row.Width=880; row.Height=88; row.WrapContents=false;
            row.Padding=new Padding(StudioTheme.S8);
            row.Margin=new Padding(StudioTheme.S4);
            name.Text=$"{++trackNumber:00}   {t.Name}\n{(t.Channels==2?"STEREO":"MONO")}   {t.Frames/48000.0:F2}秒";
            name.AccessibleName=$"トラック {trackNumber}: {t.Name}";
            name.Width=166; name.Height=64; name.TextAlign=ContentAlignment.MiddleLeft;
            name.BackColor=Color.Transparent;
            help.SetToolTip(name,t.Name);
            gain.AccessibleName=$"トラック {trackNumber} 音量";
            pan.AccessibleName=$"トラック {trackNumber} パン";
            help.SetToolTip(gain,"音量：横ドラッグ・矢印キー。ダブルクリックで100%。F2/右クリックで精密入力。");
            help.SetToolTip(pan,"パン：上下左右ドラッグ・矢印キー。ダブルクリック/Homeで中央。F2/右クリックで精密入力。");
            mute.ForeColor=solo.ForeColor=StudioTheme.Text;
            mute.AccessibleName=$"トラック {trackNumber} 消音";
            solo.AccessibleName=$"トラック {trackNumber} ソロ";
            wave.Name="waveform";
            wave.BackColor=StudioTheme.Field;
            wave.AccessibleName=$"トラック {trackNumber} 波形（再生位置は上部スライダーでも変更可能）";
            help.SetToolTip(wave,"波形をクリックしてシーク。上部スライダーはキーボードでも操作できます。");
#endif
            int[] peaks=new int[203];
#if M15
            Peaks(t,length,peaks);
#else
            for(int i=0;i<t.Frames;i++) {
                int x=(int)(i*203L/length);
                for(int c=0;c<t.Channels;c++)
                    peaks[x]=Math.Max(peaks[x],Math.Abs((int)BitConverter.ToInt16(t.Audio,2*(i*t.Channels+c))));
            }
#endif
#if M15
            wave.Paint+=(o,e)=>StudioTheme.PaintWave(e.Graphics,wave.ClientRectangle,peaks,frame,length,t.Channels==2);
            wave.MouseDown+=(o,e)=>Safe(()=>Jump(StudioTheme.FrameAt(e.X,wave.ClientSize.Width,length)));
#else
            wave.Paint+=(o,e)=>{
                for(int i=0;i<203;i++) if(peaks[i]>0)
                    e.Graphics.DrawLine(Pens.Turquoise,i,31-(int)(30*Math.Sqrt(peaks[i]/32768.0)),i,33+(int)(30*Math.Sqrt(peaks[i]/32768.0)));
                int x=(int)(frame*202L/length);
                e.Graphics.DrawLine(Pens.White,x,0,x,63);
            };
            wave.MouseDown+=(o,e)=>Safe(()=>Jump((int)(e.X*(long)length/203)));
#endif
#if M15
            row.Controls.AddRange(new Control[]{name,gain,pan,mute,solo,wave});
#else
            row.Controls.AddRange(new Control[]{name,new Label{Text="音量%",Width=51},gain,
                new Label{Text="パン",Width=40},pan,mute,solo,wave});
#endif
            var remove=ButtonFor(row,"削除",()=>{
#if M15
                RequirePlain();
#endif
                Stop(); mix.Remove(t); dirty=true;
#if M15
                RebuildModel();
#endif
                RefreshTracks();
            });
#if M15
            remove.Enabled=!Arranged;
            // Align labels and controls to the waveform's center line.
            foreach(Control child in row.Controls) {
                child.Margin=new Padding(StudioTheme.S4,
                    StudioTheme.S4+Math.Max(0,(64-child.Height)/2),StudioTheme.S4,StudioTheme.S4);
                if(child is Label label && child!=name) {
                    label.ForeColor=StudioTheme.Secondary;
                    label.BackColor=Color.Transparent;
                    label.TextAlign=ContentAlignment.MiddleCenter;
                }
            }
#endif
            lanes.Controls.Add(row);
        }
#if M15
        ResizeLanes();
#endif
        UpdateTime();
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys key) {
#if M15
        if((key==(Keys.Control|Keys.Z) || key==(Keys.Control|Keys.Y)) && !ClipKeys)
            return base.ProcessCmdKey(ref msg,key);
        if(key==(Keys.Control|Keys.Z) || key==(Keys.Control|Keys.Y)) {
            Safe(()=>Edit(key==(Keys.Control|Keys.Z)?"undo":"redo"));
            return true;
        }
        if((ActiveControl is ComboBox || ActiveControl is StudioMixerControl) && key==Keys.Space)
            return base.ProcessCmdKey(ref msg,key);
#endif
        if(key==Keys.Space && !(ActiveControl is ButtonBase) && !(ActiveControl is NumericUpDown)) { Safe(Toggle); return true; }
        if(key==(Keys.Control|Keys.S)) { Safe(()=>Save(false,false)); return true; }
        return base.ProcessCmdKey(ref msg,key);
    }
    [STAThread] static void Main(string[] args) {
#if M15
        ApplicationConfiguration.Initialize();
        if(args.Length==1 && args[0].StartsWith("--test",StringComparison.Ordinal)) {
            Checks.Run(args[0]=="--test-device");
            return;
        }
#else
        Application.EnableVisualStyles();
#endif
        using(var studio=new Studio()) {
            if(args.Length==1 && args[0]=="--smoke")
                studio.Shown+=(o,e)=>studio.BeginInvoke(new Action(studio.Close));
            Application.Run(studio);
        }
    }
}
