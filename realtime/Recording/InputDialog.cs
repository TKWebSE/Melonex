using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using RecordingApp;

sealed partial class Studio {
    internal Func<Mix,ProjectModel,int,InputDialog> RecordingDialog;
    internal CaptureGuard InputGuard=CaptureGuard.Hardware;
    internal bool InputBlocked => InputGuard.Blocked;
    void Record() {
        if(InputBlocked) { UpdateTime(); return; }
        if(player.Pending) throw new InvalidOperationException("シーク終了後に録音してください");
        Stop();
        using var dialog=RecordingDialog?.Invoke(mix,model,frame) ?? new InputDialog(mix,model,frame,guard:InputGuard);
        if(dialog.ShowDialog(this)!=DialogResult.OK) {
            if(InputBlocked) {
                fault="入力停止未確認・録音無効 / Windows のマイクを確認してください";
                UpdateTime();
            }
            return;
        }
        var audio=dialog.Audio;
        try {
            (mix,model)=audio.Append(mix,model);
            file=null;
            dirty=true;
            frame=(int)audio.Start;
            RefreshTracks();
            foreach(Choice choice in clips.Items)
                if(choice.Item.TrackId=="T"+mix.Count) { clips.SelectedItem=choice; break; }
            fault="録音済み・別名で保存してください / "+audio.Path;
            UpdateTime();
        } catch(Exception e) { throw new InvalidOperationException("録音 WAV: "+audio.Path,e); }
    }
}

sealed class InputDialog : Form {
    internal readonly ComboBox Devices=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=420};
    internal readonly CheckBox Arm=new StudioGlassCheckBox(){Text="録音アーム",AutoSize=true};
    internal readonly NumericUpDown Position=new(){Maximum=ProjectModel.PlaybackLimit,Width=160};
    internal readonly Button StartButton=new StudioButton(){Text="録音開始",Enabled=false,AutoSize=true};
    internal readonly Button StopButton=new StudioButton(){Text="停止して追加",Enabled=false,AutoSize=true};
    readonly Button search=new StudioButton(){Text="入力を検索",AutoSize=true};
    readonly CheckBox stereo=new StudioGlassCheckBox(){Text="ステレオ",AutoSize=true,Checked=true};
    internal readonly TextBox status=new(){ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Width=510,Height=100,Text="入力を選択してください。再生・モニターなし。"};
    readonly Timer poll=new(){Interval=100};
    readonly Mix mix;
    readonly ProjectModel model;
    readonly CaptureGuard guard;
    readonly MockCapture mock;
    readonly string folder;
    bool busy;
    Session session;
    public Recorded Audio { get; private set; }

    public InputDialog(Mix mix,ProjectModel model,int frame,MockCapture mock=null,string folder=null,CaptureGuard guard=null) {
        this.guard=guard ?? CaptureGuard.Hardware;
        this.mix=mix;
        this.model=model;
        this.mock=mock;
        this.folder=folder ?? Session.Folder;
        Position.Value=frame;
        Text="録音  /  48 kHz PCM16";
        ClientSize=new Size(604,438);
        MinimumSize=new Size(604,438);
        AutoScaleMode=AutoScaleMode.Dpi;
        Font=new Font("Yu Gothic UI",10);
        BackColor=StudioTheme.Canvas; ForeColor=StudioTheme.Text;
        StartPosition=FormStartPosition.CenterParent;
        var panel=new StudioFlowPanel { Dock=DockStyle.Fill,Padding=new Padding(StudioTheme.S16),AutoScroll=true,
            BackColor=StudioTheme.Surface,ForeColor=StudioTheme.Text };
        Controls.Add(panel);
        var heading=StudioTheme.Section("入力 / RECORDING",StudioTheme.Danger,510);
        heading.Font=new Font(Font.FontFamily,12,FontStyle.Bold);
        StudioTheme.Action(search);
        StudioTheme.Action(StartButton,destructive:true);
        StudioTheme.Action(StopButton,primary:true);
        search.MinimumSize=StartButton.MinimumSize=StopButton.MinimumSize=new Size(104,StudioTheme.ControlHeight);
        StudioTheme.Input(Devices,"録音入力デバイス");
        StudioTheme.Input(Position,"録音開始フレーム");
        StudioTheme.Input(status,"録音状態とエラーメッセージ");
        status.Width=542; status.Height=112;
        Arm.AccessibleName="録音アーム（明示確認）";
        stereo.AccessibleName="ステレオ入力";
        var warning=new Label{Text="成功時は新規トラックに追加し、編集履歴をリセットします。\n元の WAV を保持します。遅延補償はありません。",Width=542,Height=58,BackColor=Color.Transparent,ForeColor=StudioTheme.Secondary,TextAlign=ContentAlignment.MiddleLeft};
        panel.Controls.AddRange(new Control[]{heading,search,Devices,stereo,
            new Label{Text="開始フレーム",AutoSize=true,BackColor=Color.Transparent,ForeColor=StudioTheme.Secondary},Position,Arm,
            warning,StartButton,StopButton,status});
        panel.SetFlowBreak(heading,true);
        panel.SetFlowBreak(search,true);
        panel.SetFlowBreak(Devices,true);
        panel.SetFlowBreak(StopButton,true);
        if(this.guard.Blocked) ShowFailure(CaptureGuard.Warning);
        else if(mock!=null) {
            search.Enabled=false;
            Devices.Items.Add(new Endpoint("mock","合成入力"));
        }
        search.Click+=(_,_)=>{
            Arm.Checked=false;
            Devices.Items.Clear();
            try {
                foreach(var d in WindowsInput.List()) Devices.Items.Add(d);
                status.Text=Devices.Items.Count==0 ? "入力がありません" : "使用する入力を選択してください";
            } catch(Exception ex) { status.Text=ex.Message; }
        };
        Devices.SelectedIndexChanged+=(_,_)=>Arm.Checked=false;
        stereo.CheckedChanged+=(_,_)=>Arm.Checked=false;
        Arm.CheckedChanged+=(_,_)=>StartButton.Enabled=!this.guard.Blocked && !busy && Arm.Checked && Devices.SelectedIndex>=0;
        StartButton.Click+=async (_,_)=>await Begin();
        StopButton.Click+=async (_,_)=>await End();
        FormClosing+=(_,e)=>{ if(busy) e.Cancel=true; };
        FormClosed+=(_,_)=>poll.Dispose();
        poll.Tick+=async (_,_)=>{
            if(session.Failed) await End();
            else status.Text=$"録音中  {session.Frames} frames  /  {session.Frames/48000.0:F2} 秒";
        };
    }
    void ShowFailure(string message) {
        SetBusy(guard.Blocked);
        busy=false; // Permit exit, but never enable capture controls after quarantine.
        if(guard.Blocked) {
            Text="入力停止未確認 / × で戻り、保存して終了";
            status.ForeColor=StudioTheme.Danger;
        }
        status.Text=message;
    }
    void SetBusy(bool active) {
        busy=active;
        Arm.Checked=false;
        Arm.Enabled=Position.Enabled=Devices.Enabled=stereo.Enabled=!active;
        search.Enabled=!active && mock==null;
        StartButton.Enabled=StopButton.Enabled=false;
    }
    async Task Begin() {
        if(guard.Blocked || busy || !Arm.Checked || Devices.SelectedItem is not Endpoint device) return;
        int channels=stereo.Checked ? 2 : 1;
        long start=(long)Position.Value;
        if(mock==null && MessageBox.Show(this,$"入力: {device.Name}\n{(channels==2 ? "ステレオ" : "モノラル")} / 48 kHz PCM16"+
            $"\n開始: {start} フレーム ({start/48000.0:F3} 秒)\n成功時に編集履歴をリセットします。\n機器異常時は停止を確認できない場合があります。\n{folder}\n録音しますか？",
            "入力の確認",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
            return;
        SetBusy(true);
        try {
            long budget=Session.Budget(mix,model,start,channels);
            status.Text="入力を準備中…";
            session=await Task.Run(()=>new Session((ICapture)mock ?? new WindowsInput(device.Id,channels),
                folder,channels,start,budget,guard:guard));
            StopButton.Enabled=true;
            poll.Start();
        } catch(Exception e) { ShowFailure(e.Message); }
    }
    async Task End() {
        if(!StopButton.Enabled) return;
        poll.Stop();
        StopButton.Enabled=false;
        status.Text="入力停止と WAV 保存を待っています…";
        try {
            Audio=await Task.Run(session.Finish);
            busy=false;
            DialogResult=DialogResult.OK;
        } catch(Exception e) { ShowFailure(e.Message); }
    }
}
