using System;
using System.Drawing;
using System.Windows.Forms;
using System.IO;

sealed partial class Studio : Form {
    internal Mix mix=new Mix();
    readonly Player player=new Player();
    readonly Timer timer=new Timer{Interval=40};
    readonly FlowLayoutPanel lanes=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,
        FlowDirection=FlowDirection.TopDown,WrapContents=false};
    readonly TrackBar seek=new TrackBar{Dock=DockStyle.Top,Maximum=1,TickStyle=TickStyle.None};
    readonly Label status=new Label{Dock=DockStyle.Top,Height=32,TextAlign=ContentAlignment.MiddleLeft};
    int frame;
    bool dirty;
    string file;
#if M15
    string fault;
    internal Studio(Player output=null) {
        if(output!=null) player=output;
#else
    internal Studio() {
#endif
        Text="DTM   /   48 kHz   •   PCM 16";
        Font=new Font("Yu Gothic UI",10);
        BackColor=Color.FromArgb(22,26,36); ForeColor=Color.WhiteSmoke;
        ClientSize=new Size(990,540); MinimumSize=new Size(920,400);
        var bar=new FlowLayoutPanel{Dock=DockStyle.Top,Height=54};
        Controls.AddRange(new Control[]{lanes,seek,status,bar});
#if M15
        SetupEditor(bar);
#endif
        ButtonFor(bar,"新規",()=>{ if(CanLeave()) ResetMix(new Mix(),null); });
        ButtonFor(bar,"開く",Open);
        ButtonFor(bar,"＋ WAV",Import);
        ButtonFor(bar,"保存",()=>Save(false,false));
        ButtonFor(bar,"別名保存",()=>Save(false,true));
        ButtonFor(bar,"WAV 出力",()=>Save(true,true));
        ButtonFor(bar,"先頭",()=>Jump(0));
        ButtonFor(bar,"再生 / 停止",Toggle);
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
        var b=new Button{Text=text,Width=102,Height=38,FlatStyle=FlatStyle.Flat,
            BackColor=Color.FromArgb(37,58,77)};
        b.FlatAppearance.BorderSize=0;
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
        status.Text=String.Format("   {0}    {1:F2} / {2:F2} 秒     |     {3}   {4}      Space 再生/停止（ボタン・入力欄以外）    Ctrl+S 保存",
            player.Running?"再生中":"停止",frame/48000.0,mix.Frames/48000.0,
            Path.GetFileName(file)??"新規",dirty?"* 未保存":"");
#if M15
        UpdateActions();
        Text=(InputBlocked?"入力停止未確認・録音無効 / Windowsのマイクを確認し保存後に終了 / ":"")+
            (Arranged?"DTM   /   クリップ配置・DTM2保存対応   /   ":"DTM   /   ")+(fault ?? player.Status)+(player.Pending?"   シーク待機中":"");
        foreach(Control row in lanes.Controls)
            foreach(Control child in row.Controls)
                if(child is Panel) child.Invalidate();
#else
        lanes.Invalidate(true);
#endif
    }
    void RefreshTracks() {
#if M15
        RefreshChoices();
#endif
        while(lanes.Controls.Count>0) lanes.Controls[0].Dispose();
        int length=mix.Frames;
        seek.Maximum=Math.Max(1,length);
        frame=Math.Min(frame,length);
        foreach(var t in mix) {
            var row=new FlowLayoutPanel{Width=866,Height=88,Padding=new Padding(6),
                BackColor=Color.FromArgb(34,40,53)};
            var name=new Label{Text=t.Name,Width=146,AutoEllipsis=true,Height=46,UseMnemonic=false};
            var gain=new NumericUpDown{Maximum=200,Value=t.Gain,Width=64};
            var pan=new NumericUpDown{Minimum=-100,Maximum=100,Value=t.Pan,Width=64};
            var mute=new CheckBox{Text="消音",Checked=t.Mute,Width=65};
            var solo=new CheckBox{Text="ソロ",Checked=t.Solo,Width=60};
            gain.ValueChanged+=(o,e)=>{t.Gain=(int)gain.Value; Changed();};
            pan.ValueChanged+=(o,e)=>{t.Pan=(int)pan.Value; Changed();};
            mute.CheckedChanged+=(o,e)=>{t.Mute=mute.Checked; Changed();};
            solo.CheckedChanged+=(o,e)=>{t.Solo=solo.Checked; Changed();};
            var wave=new Panel{Width=203,Height=64,BackColor=BackColor};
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
            wave.Paint+=(o,e)=>{
                for(int i=0;i<203;i++) if(peaks[i]>0)
                    e.Graphics.DrawLine(Pens.Turquoise,i,31-(int)(30*Math.Sqrt(peaks[i]/32768.0)),i,33+(int)(30*Math.Sqrt(peaks[i]/32768.0)));
                int x=(int)(frame*202L/length);
                e.Graphics.DrawLine(Pens.White,x,0,x,63);
            };
            wave.MouseDown+=(o,e)=>Safe(()=>Jump((int)(e.X*(long)length/203)));
            row.Controls.AddRange(new Control[]{name,new Label{Text="音量%",Width=51},gain,
                new Label{Text="パン",Width=40},pan,mute,solo,wave});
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
#endif
            lanes.Controls.Add(row);
        }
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
        if(ActiveControl is ComboBox && key==Keys.Space) return base.ProcessCmdKey(ref msg,key);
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
