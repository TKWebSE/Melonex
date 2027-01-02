using System;
using System.IO;
using System.Windows.Forms;
using System.Drawing;
using Dtm.MidiDomain;

sealed partial class Studio {
    readonly ComboBox score=new(){Width=CardWidth-28,DropDownStyle=ComboBoxStyle.DropDownList};
    internal Func<string> PickMidiPath;
    readonly Label midiWorkspaceStatus=new(){AutoSize=true,ForeColor=Theme.TextDim,Margin=new Padding(10,12,0,0)};
    void SetupMidiWorkspace(Panel center) {
        var strip=new FlowLayoutPanel{Dock=DockStyle.Top,Height=48,WrapContents=false,BackColor=Theme.BaseTop,Padding=new Padding(8,5,0,0)};
        var edit=Tool(strip,"＋ MIDI / ピアノロール",OpenPianoRoll);edit.Primary=true;
        strip.Controls.Add(midiWorkspaceStatus);center.Controls.Add(strip);
    }
    internal PianoRollForm CreatePianoRoll() => new(model.Tempo,model.Meter,model.Notes.ToArray(),notes=>SetMidi(model.Tempo,notes,model.Meter,model.SkippedMetaEvents));
    void OpenPianoRoll() { Stop();using var editor=CreatePianoRoll();editor.ShowDialog(this); }
    Control CreateMidiLane() {var lane=new MidiSummaryLane(model.Notes.ToArray(),model.Tempo,mix.Frames);lane.Click+=(o,e)=>Safe(OpenPianoRoll);return lane;}

    void SetupMidi() {
        var card=new Card("MIDI");
        var strip=card.Body;
        Styled.Combo(score);
        ButtonFor(strip,"MIDI 読込",ImportMidi);
        ButtonFor(strip,"MIDI 削除",()=>{
            if(model.Notes.Count==0) return;
            Stop();
            if(MessageBox.Show(this,"MIDI ノートをすべて削除しますか？ 元に戻せません。",Theme.AppName,
                MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
                SetMidi(model.Tempo,Array.Empty<Note>(),model.Meter,model.SkippedMetaEvents);
        });
        strip.Controls.Add(score);
        strip.Controls.Add(new Caption("内蔵の正弦波で発音  ·  同時に最大64音",CardWidth-28));
        AddCard(card);
    }

    void ImportMidi() {
        Stop();
        using var picker=new OpenFileDialog{Filter="SMF 0 (PPQ)|*.mid;*.midi"};
        string path;
        if(PickMidiPath!=null) path=PickMidiPath();
        else {
            if(picker.ShowDialog(this)!=DialogResult.OK) return;
            path=picker.FileName;
        }
        if(path==null) return;
        using var stream=File.OpenRead(path);
        if(stream.Length>SmfReader.MaxBytes) throw new InvalidDataException("MIDI ファイルは16 MiBまでです。");
        var bytes=new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        var smf=SmfReader.Read(bytes);
        var notes=smf.GetNotes();
        if(notes.Length==0) throw new InvalidDataException("ノートがありません。");
        if(model.Notes.Count!=0 && MessageBox.Show(this,"現在のMIDIノートとテンポを置換しますか？ 元に戻せません。",
            Theme.AppName,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
        SetMidi(smf.Tempo,notes,smf.Meter,smf.SkippedMetaEvents);
    }

    internal void SetMidi(TempoMap tempo,Note[] notes,Meter meter=null,int skipped=0) {
        var oldMeter=model.Meter;
        int oldSkipped=model.SkippedMetaEvents;
        var oldTempo=model.Tempo;
        var oldNotes=model.Notes.ToArray();
        try {
            model.ReplaceMidi(tempo,notes,meter,skipped);
            var plan=model.Compile();
            ProjectModel.PlaybackFrames(plan.Frames);
            if(!plan.Events.IsEmpty) _=new MidiRenderer(plan,0);
            mix.Plan=model.PlanForMix();
        } catch {
            model.ReplaceMidi(oldTempo,oldNotes,oldMeter,oldSkipped);
            throw;
        }
        dirty=true;
        frame=0;
        RefreshTracks();
    }

    void RefreshMidi() {
        midiWorkspaceStatus.Text=$"MIDI 1 · 内蔵音源 · {model.Notes.Count} 音  /  {model.Meter.Numerator}/{model.Meter.Denominator}  ·  オーディオ {mix.Count} トラック";
        var points=model.Tempo.GetPoints();
        score.BeginUpdate();
        try {
            score.Items.Clear();
            score.Items.Add($"{model.Meter.Numerator}/{model.Meter.Denominator}  |  メタ {model.SkippedMetaEvents} 件除外  |  {model.Notes.Count} 音  |  PPQ {model.Tempo.Ppq}");
            score.Items.Add($"MIDI 1  |  テンポ {points.Length} 件  |  除外したメタ情報の内容は保存されません");
            for(int i=0;i<Math.Min(128,points.Length);i++)
                score.Items.Add($"Tick {points[i].Tick}   {60000000.0/points[i].MicrosecondsPerQuarter:F2} BPM");
            for(int i=0;i<Math.Min(512,model.Notes.Count);i++) {
                var n=model.Notes[i];
                score.Items.Add($"Tick {n.StartTick}–{n.EndTick}   Ch {n.Channel+1}   音高 {n.Pitch}   強さ {n.Velocity}");
            }
            if(points.Length>128 || model.Notes.Count>512) score.Items.Add("表示はテンポ128件・ノート512件まで");
            score.SelectedIndex=0;
        } finally { score.EndUpdate(); }
    }
}
