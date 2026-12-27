using System;
using System.Drawing;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Dtm.Editing;

sealed partial class Studio {
    readonly ComboBox clips=new(){Width=258,DropDownStyle=ComboBoxStyle.DropDownList};
    ProjectModel model;
    ProjectModel waveformOwner;
    WaveformPeakCache waveformCache;
    bool Arranged => model!=null && (model.Edited || model.Custom);
    const long UiLimit=ProjectModel.PlaybackLimit;
    sealed record Choice(Clip Item) {
        public override string ToString() => $"{Item.TrackId}  {Item.Start/48000.0:F3} – {Item.End/48000.0:F3} 秒";
    }
    Button undo,redo,split,trim,move,record;
    FlowLayoutPanel actions;
    internal bool ClipKeys => ActiveControl is not (ComboBox or NumericUpDown or TextBoxBase);
    void UpdateActions() {
        record.Enabled=!InputBlocked && !player.Pending;
        bool ready=!player.Pending && clips.SelectedItem!=null;
        split.Enabled=trim.Enabled=move.Enabled=ready;
        undo.Enabled=ready && model.Edited;
        redo.Enabled=ready && model.Audio.RedoCount>0;
        foreach(Control b in actions.Controls)
            if(b.Text=="＋ WAV") b.Enabled=!Arranged;
    }
    void SetupEditor(FlowLayoutPanel bar) {
        actions=bar;
        SetupMidi();
        var tools=new FlowLayoutPanel{Dock=DockStyle.Top,Height=48};
        Controls.Add(tools);
        tools.SendToBack();
        tools.Controls.Add(clips);
        record=ButtonFor(tools,"録音…",Record);
        record.Width=72;
        split=ButtonFor(tools,"位置で分割",()=>Edit("split"));
        trim=ButtonFor(tools,"左をトリム",()=>Edit("trim"));
        move=ButtonFor(tools,"位置に移動",()=>Edit("move"));
        undo=ButtonFor(tools,"元に戻す",()=>Edit("undo"));
        redo=ButtonFor(tools,"やり直す",()=>Edit("redo"));
    }
    void RequirePlain() {
        if(Arranged) throw new InvalidOperationException("配置のあるプロジェクトでは素材を追加・削除できません。");
    }
    void RebuildModel() {
        var previous=model;
        model=new ProjectModel(mix,previous?.Tempo);
        if(previous!=null) model.ReplaceMidi(previous.Tempo,previous.Notes.ToArray(),previous.Meter,previous.SkippedMetaEvents);
        mix.Plan=model.PlanForMix();
    }
    void RefreshChoices() {
        if(model==null) RebuildModel();
        if(!ReferenceEquals(waveformOwner,model)) {
            waveformOwner=model;
            waveformCache??=new WaveformPeakCache();
            waveformCache.Retain(model.Sources);
        }
        RefreshMidi();
        clips.Items.Clear();
        foreach(var c in model.Audio.Clips.OrderBy(x=>x.TrackId).ThenBy(x=>x.Start))
            clips.Items.Add(new Choice(c));
        if(clips.Items.Count!=0) clips.SelectedIndex=0;
    }
    internal void Edit(string command) {
        if(player.Pending || clips.SelectedItem is not Choice choice) return;
        Stop();
        var c=choice.Item;
        var timeline=model.Audio;
        if(command!="undo" && command!="redo" && timeline.UndoCount>=Timeline.MaxHistory)
            throw new InvalidOperationException("履歴の上限です。先に元に戻してください。");
        string selected=c.Id;
        switch(command) {
            case "split":
                if(frame<=c.Start || frame>=c.End || clips.Items.Count>=128)
                    throw new InvalidOperationException("選択クリップの内側を指定してください。最大128クリップです。");
                selected=Guid.NewGuid().ToString("N");
                timeline.Split(c.Id,frame,selected);
                break;
            case "trim":
                if(frame<=c.Start || frame>=c.End)
                    throw new InvalidOperationException("左端を移す位置をクリップの内側に指定してください。");
                timeline.Trim(c.Id,frame,c.End);
                break;
            case "move":
                if(frame+c.Length>UiLimit) throw new InvalidOperationException("実証版の時間上限を超えます。");
                if(frame==c.Start) return;
                timeline.Move(c.Id,c.TrackId,frame);
                break;
            case "undo": if(!model.Undo()) return; break;
            case "redo": if(!timeline.Redo()) return; break;
            default: throw new ArgumentException(nameof(command));
        }
        mix.Plan=model.PlanForMix();
        dirty=true;
        RefreshTracks();
        foreach(Choice item in clips.Items)
            if(item.Item.Id==selected) { clips.SelectedItem=item; break; }
    }
    void Peaks(Track track,int length,int[] peaks) {
        int index=mix.IndexOf(track);
        foreach(var r in (mix.Plan ?? model.Compile()).Regions)
            if(r.Track==index)
                waveformCache.Accumulate(r,length,peaks);
    }
}

// UI-only peak index. It refers to immutable per-project Source snapshots, not mutable Track.Audio.
// The index lazily stores the exact absolute sample maximum of complete 256-frame blocks.
// For a requested pixel range, scan unaligned ends and combine complete block maxima.
// Fades still need the sample-by-sample envelope; do not approximate them with the block maxima.
sealed class WaveformPeakCache {
    const int BlockFrames=256;
    readonly Dictionary<Source,ushort[]> indices=new();
    internal int CachedSources => indices.Count;
    internal int BuiltIndices {get; private set;}
    internal long ScannedBlocks {get; private set;}
    internal long IndexBytes => indices.Values.Sum(x=>2L*x.Length);

    // Keep the index of audio shared with the next model; release everything else.
    internal void Retain(IEnumerable<Source> sources) {
        var kept=sources.ToHashSet();
        foreach(var source in indices.Keys.Where(x=>!kept.Contains(x)).ToArray()) indices.Remove(source);
    }

    static int RawPeak(Source source,long start,long end) {
        int peak=0;
        for(long f=start;f<end;f++)
            for(int ch=0;ch<source.Channels;ch++)
                peak=Math.Max(peak,Math.Abs((int)source.Sample(f,ch)));
        return peak;
    }

    ushort[] Index(Source source) {
        if(indices.TryGetValue(source,out var existing)) return existing;
        var result=new ushort[checked((int)((source.Frames+BlockFrames-1)/BlockFrames))];
        // An uncomputed block is marked 65535; valid PCM16 absolute peaks are at most 32768.
        Array.Fill(result,ushort.MaxValue);
        indices.Add(source,result);
        BuiltIndices++;
        return result;
    }

    int MaxRange(Source source,long start,long end) {
        if(end-start<2*BlockFrames)
            return RawPeak(source,start,end);
        var index=Index(source);
        long firstFull=((start+BlockFrames-1)/BlockFrames)*BlockFrames;
        long pastFull=end/BlockFrames*BlockFrames;
        int peak=Math.Max(RawPeak(source,start,firstFull),RawPeak(source,pastFull,end));
        for(long f=firstFull;f<pastFull;f+=BlockFrames) {
            int block=checked((int)(f/BlockFrames));
            if(index[block]==ushort.MaxValue) {
                index[block]=(ushort)RawPeak(source,f,f+BlockFrames);
                ScannedBlocks++;
            }
            peak=Math.Max(peak,index[block]);
        }
        return peak;
    }

    internal void Accumulate(Region region,int length,int[] peaks) {
        var c=region.Clip;
        if(length<=0 || peaks.Length==0 || c.Start<0 || c.End>length ||
            c.Offset<0 || c.Offset>region.Source.Frames-c.Length)
            throw new ArgumentOutOfRangeException(nameof(length),"Waveform window outside timeline or source");
        if(c.Gain==0) return;
        if(c.FadeIn!=0 || c.FadeOut!=0) {
            for(long f=c.Start;f<c.End;f++) {
                int x=(int)(f*peaks.Length/length);
                for(int ch=0;ch<region.Source.Channels;ch++) {
                    double value=Math.Abs((double)region.Source.Sample(c.Offset+f-c.Start,ch))*c.GainAt(f);
                    peaks[x]=Math.Max(peaks[x],(int)Math.Min(value,32768));
                }
            }
            return;
        }

        // Invert x=floor(frame*pixelCount/length) using integer ceiling division.
        // Intersect each pixel window with this clip, then translate into source coordinates.
        int first=(int)(c.Start*peaks.Length/length);
        int last=(int)((c.End-1)*peaks.Length/length);
        long width=peaks.Length;
        for(int x=first;x<=last;x++) {
            long start=Math.Max(c.Start,((long)x*length+width-1)/width);
            long end=Math.Min(c.End,((x+1L)*length+width-1)/width);
            if(start>=end) continue;
            int raw=MaxRange(region.Source,c.Offset+start-c.Start,c.Offset+end-c.Start);
            peaks[x]=Math.Max(peaks[x],(int)Math.Min(raw*c.Gain,32768));
        }
    }
}
