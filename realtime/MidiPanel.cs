using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Drawing;
using Dtm.MidiDomain;

sealed partial class Studio {
    readonly ComboBox score=new(){Width=460,DropDownStyle=ComboBoxStyle.DropDownList};
    internal Func<string> PickMidiPath;
    internal Func<string,bool> ConfirmMerge;

    void SetupMidi() {
        var strip=new FlowLayoutPanel{Dock=DockStyle.Top,Height=46};
        Controls.Add(strip);
        strip.SendToBack();
        ButtonFor(strip,"MIDI 読込",ImportMidi);
        ButtonFor(strip,"MIDI 削除",()=>{
            if(model.Notes.Count==0) return;
            Stop();
            if(MessageBox.Show(this,"MIDI ノートをすべて削除しますか？ 元に戻せません。","DTM",
                MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
                SetMidi(model.Tempo,Array.Empty<Note>(),model.Meter,model.SkippedMetaEvents);
        });
        strip.Controls.Add(score);
        strip.Controls.Add(new Label{Text="正弦波  /  最大64音",Width=160,Height=36,TextAlign=ContentAlignment.MiddleCenter});
    }

    void ImportMidi() {
        Stop();
        using var picker=new OpenFileDialog{
            Title="MIDI 読込（ノート主体 / SMF 0・1 PPQ）",
            Filter="SMF 0 / 1 (ノート主体・PPQ)|*.mid;*.midi"};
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
        var smf=ReadNoteOrientedMidi(bytes);
        var notes=smf.GetNotes().Select(t=>t.Note).ToArray();
        var tracks=smf.GetTracks();
        int skipped=tracks.Sum(t=>t.SkippedMetaEvents);
        if(notes.Length==0) throw new InvalidDataException("ノートがありません。");
        if(smf.Format==1) {
            string message=$"SMF 1 の {tracks.Length} トラックを単一の正弦波音源にまとめます。\n"+
                $"拍子 {smf.Meter.Numerator}/{smf.Meter.Denominator}、除外メタ {skipped} 件。\n"+
                "チャンネルは維持します。トラック区分・名前・終端の無音は保存されません。続けますか？";
            if(!(ConfirmMerge?.Invoke(message) ?? (MessageBox.Show(this,message,"MIDI 読込",
                MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes))) return;
        }
        if(model.Notes.Count!=0 && MessageBox.Show(this,"現在のMIDIノートとテンポを置換しますか？ 元に戻せません。",
            "DTM",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
        SetMidi(smf.Tempo,notes,smf.Meter,skipped);
    }

    // Deliberately reject unsupported channel/system events instead of silently
    // losing pedal, program or pitch changes and creating an incorrect rendition.
    internal static MultiTrackSmf ReadNoteOrientedMidi(byte[] bytes) {
        try { return SmfMultiTrackReader.Read(bytes); }
        catch(InvalidDataException ex) {
            throw new InvalidOperationException(
                "読み込めるのはノート主体の SMF 形式0・1（PPQ）です。\n"+
                "プログラム変更・CC（ペダル等）・ピッチベンド・アフタータッチ・SysEx・SMPTE等は非対応です。\n"+
                "破損・上限超過・未対応イベントのあるファイルは拒否します。既存の編集データは変更していません。\n"+
                "技術詳細: "+ex.Message,ex);
        }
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
        var points=model.Tempo.GetPoints();
        score.BeginUpdate();
        try {
            score.Items.Clear();
            score.Items.Add($"{model.Meter.Numerator}/{model.Meter.Denominator}  |  メタ {model.SkippedMetaEvents} 件除外  |  {model.Notes.Count} 音  |  PPQ {model.Tempo.Ppq}");
            score.Items.Add($"統合MIDI（ノート主体）  |  テンポ {points.Length} 件  |  除外したメタ情報の内容は保存されません");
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
