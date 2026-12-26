using System;
using System.Drawing;
using System.Windows.Forms;
using System.IO;

sealed class Studio : Form {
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
    internal Studio() {
        Text="DTM   /   48 kHz   •   PCM 16";
        Font=new Font("Yu Gothic UI",10);
        BackColor=Color.FromArgb(22,26,36); ForeColor=Color.WhiteSmoke;
        ClientSize=new Size(990,540); MinimumSize=new Size(920,400);
        var bar=new FlowLayoutPanel{Dock=DockStyle.Top,Height=54};
        Controls.AddRange(new Control[]{lanes,seek,status,bar});
        ButtonFor(bar,"新規",()=>{ if(Discard()) ResetMix(new Mix(),null); });
        ButtonFor(bar,"開く",Open);
        ButtonFor(bar,"＋ WAV",Import);
        ButtonFor(bar,"保存",()=>Save(false,false));
        ButtonFor(bar,"別名保存",()=>Save(false,true));
        ButtonFor(bar,"WAV 出力",()=>Save(true,true));
        ButtonFor(bar,"先頭",()=>Jump(0));
        ButtonFor(bar,"再生 / 停止",Toggle);
        seek.Scroll+=(o,e)=>Safe(()=>Jump(seek.Value));
        timer.Tick+=(o,e)=>{
            frame=Math.Min(player.Position,mix.Frames);
            if(frame>=mix.Frames) Stop();
            UpdateTime();
        };
        FormClosing+=(o,e)=>{ Stop(); e.Cancel=!Discard(); };
        FormClosed+=(o,e)=>timer.Dispose();
        RefreshTracks();
    }
    void Safe(Action a) {
        try { a(); } catch(Exception ex) {
            Stop();
            MessageBox.Show(this,"操作に失敗しました。PCM 16 bit / 48 kHz、最大16本、合計64 MiB。出力には新しい名前を指定してください。\n"+ex.Message,"DTM");
        }
    }
    void ButtonFor(Control panel,string text,Action action) {
        var b=new Button{Text=text,Width=102,Height=38,FlatStyle=FlatStyle.Flat,
            BackColor=Color.FromArgb(37,58,77)};
        b.FlatAppearance.BorderSize=0;
        b.Click+=(o,e)=>Safe(action);
        panel.Controls.Add(b);
    }
    bool Discard() {
        return !dirty || MessageBox.Show(this,"未保存の変更を破棄しますか？","DTM",MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    }
    internal void ResetMix(Mix next,string path) {
        Stop(); mix=next; file=path; frame=0; dirty=false; RefreshTracks();
    }
    void Open() {
        Stop();
        using(var d=new OpenFileDialog{Filter="DTM|*.dtm"}) {
            if(d.ShowDialog(this)==DialogResult.OK && Discard()) ResetMix(Project.Load(d.FileName),d.FileName);
        }
    }
    void Import() {
        Stop();
        using(var d=new OpenFileDialog{Filter="PCM 16 bit / 48 kHz|*.wav",Multiselect=true}) {
            if(d.ShowDialog(this)!=DialogResult.OK) return;
            var next=new Mix(); next.AddRange(mix);
            foreach(string path in d.FileNames) next.Import(path);
            mix=next; dirty=true; RefreshTracks();
        }
    }
    void Save(bool export,bool choose) {
        Stop();
        string path=file;
        if(choose || path==null) {
            using(var d=new SaveFileDialog{Filter=export?"WAV|*.wav":"DTM|*.dtm",OverwritePrompt=!export}) {
                if(d.ShowDialog(this)!=DialogResult.OK) return;
                path=d.FileName;
            }
        }
        Project.Save(path,mix,export,true);
        if(!export) { dirty=false; file=path; }
        UpdateTime();
    }
    void Stop() {
        if(player.Running) frame=Math.Min(mix.Frames,player.Position);
        timer.Stop(); player.Dispose(); UpdateTime();
    }
    internal void Jump(int target) {
        bool resume=player.Running;
        Stop(); frame=target;
        if(resume && frame<mix.Frames) Toggle();
        UpdateTime();
    }
    internal void Toggle() {
        if(player.Running) { Stop(); return; }
        if(mix.Frames==0) return;
        if(frame>=mix.Frames) frame=0;
        player.Start(mix,frame); timer.Start(); UpdateTime();
    }
    void Changed() {
        dirty=true;
        if(player.Running) Safe(()=>Jump(Math.Min(player.Position,mix.Frames)));
        UpdateTime();
    }
    void UpdateTime() {
        seek.Value=Math.Min(frame,seek.Maximum);
        status.Text=String.Format("   {0}    {1:F2} / {2:F2} 秒     |     {3}   {4}      Space 再生/停止    Ctrl+S 保存",
            player.Running?"再生中":"停止",frame/48000.0,mix.Frames/48000.0,
            Path.GetFileName(file)??"新規",dirty?"* 未保存":"");
        lanes.Invalidate(true);
    }
    void RefreshTracks() {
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
            for(int i=0;i<t.Frames;i++) {
                int x=(int)(i*203L/length);
                for(int c=0;c<t.Channels;c++)
                    peaks[x]=Math.Max(peaks[x],Math.Abs((int)BitConverter.ToInt16(t.Audio,2*(i*t.Channels+c))));
            }
            wave.Paint+=(o,e)=>{
                for(int i=0;i<203 && i*1L*length<t.Frames*203L;i++)
                    e.Graphics.DrawLine(Pens.Turquoise,i,31-(int)(30*Math.Sqrt(peaks[i]/32768.0)),i,33+(int)(30*Math.Sqrt(peaks[i]/32768.0)));
                int x=(int)(frame*202L/length);
                e.Graphics.DrawLine(Pens.White,x,0,x,63);
            };
            wave.MouseDown+=(o,e)=>Safe(()=>Jump((int)(e.X*(long)length/203)));
            row.Controls.AddRange(new Control[]{name,new Label{Text="音量%",Width=51},gain,
                new Label{Text="パン",Width=40},pan,mute,solo,wave});
            ButtonFor(row,"削除",()=>{Stop(); mix.Remove(t); dirty=true; RefreshTracks();});
            lanes.Controls.Add(row);
        }
        UpdateTime();
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys key) {
        if(key==Keys.Space) { Safe(Toggle); return true; }
        if(key==(Keys.Control|Keys.S)) { Safe(()=>Save(false,false)); return true; }
        return base.ProcessCmdKey(ref msg,key);
    }
    [STAThread] static void Main(string[] args) {
        Application.EnableVisualStyles();
        using(var studio=new Studio()) {
            if(args.Length==1 && args[0]=="--smoke")
                studio.Shown+=(o,e)=>studio.BeginInvoke(new Action(studio.Close));
            Application.Run(studio);
        }
    }
}

