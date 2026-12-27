using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Dtm.Editing;
using Dtm.MidiDomain;

readonly record struct ScheduledNote(Note Note,long Start,long End);
readonly record struct Source(int Channels,ImmutableArray<byte> Data) {
    public long Frames => Data.Length/(2*Channels);
    public short Sample(long frame,int channel) =>
        BitConverter.ToInt16(Data.AsSpan(checked((int)(frame*2*Channels))+2*(channel%Channels),2));
}
readonly record struct Region(Clip Clip,int Track,Source Source);
sealed record RenderSnapshot(long Frames,ImmutableArray<Region> Regions,ImmutableArray<ScheduledNote> Events);

// Only the editor mutates the timeline. Freeze source bytes once per session.
sealed class ProjectModel {
    public const int PlaybackLimit=Mix.Limit/2;
    public static int PlaybackFrames(long frames) =>
        frames is >=0 and <=PlaybackLimit ? (int)frames : throw new InvalidDataException("Playback timeline too long");
    public readonly Timeline Audio=new(48000);
    public readonly TempoMap Tempo;
    public readonly List<Note> Notes=new();
    readonly Dictionary<string,Source> sources=new();
    readonly Dictionary<string,int> tracks=new();
    readonly int baseline;
    public long Frames => Audio.Length;
    public bool Edited => Audio.EvictedCount+Audio.UndoCount>baseline;
    public bool Undo() => Edited && Audio.Undo();
    public readonly bool Custom;
    public int AssetCount => sources.Count;
    public Source Asset(int index) => sources["S"+(index+1)];
    public ProjectModel(Mix mix,TempoMap tempo=null,Clip[] restored=null) {
        Tempo=tempo ?? new TempoMap(960,48000,new[]{TempoPoint.FromBpm(0,120)});
        if(Tempo.SampleRate!=48000) throw new InvalidDataException("Tempo sample rate");
        long bytes=0;
        if(mix.Count>16) throw new InvalidDataException("Track limit");
        for(int i=0;i<mix.Count;i++) {
            var t=mix[i];
            if(t.Channels is not (1 or 2) || t.Audio==null || t.Audio.Length==0 ||
               t.Audio.Length%(2*t.Channels)!=0 || (bytes+=t.Audio.Length)>Mix.Limit)
                throw new InvalidDataException("PCM format or size");
            string track="T"+(i+1),source="S"+(i+1);
            sources.Add(source,new Source(t.Channels,ImmutableArray.CreateRange(t.Audio)));
            tracks.Add(track,i);
            if(restored==null) Audio.Add(new Clip("C"+(i+1),track,source,t.Frames,0,0,t.Frames));
        }
        if(restored!=null) {
            foreach(var c in restored) Audio.Add(c);
            Custom=restored.Length!=mix.Count;
            for(int i=0;i<mix.Count;i++) {
                var c=restored.SingleOrDefault(x=>x.Id=="C"+(i+1));
                if(c==null || c.TrackId!="T"+(i+1) || c.SourceId!="S"+(i+1) ||
                   c.Start!=0 || c.Offset!=0 || c.Length!=mix[i].Frames ||
                   c.Gain!=1 || c.FadeIn!=0 || c.FadeOut!=0) Custom=true;
            }
        }
        baseline=Audio.UndoCount;
    }
    public RenderSnapshot Compile() {
        var regions=ImmutableArray.CreateBuilder<Region>();
        foreach(var clip in Audio.Clips.OrderBy(c=>c.Start).ThenBy(c=>c.Id,StringComparer.Ordinal)) {
            if(!tracks.TryGetValue(clip.TrackId,out int track) ||
               !sources.TryGetValue(clip.SourceId,out var source) || source.Frames!=clip.SourceLength ||
               clip.Offset>source.Frames-clip.Length || clip.End>Audio.MaxEnd)
                throw new InvalidDataException("Clip source or track mismatch");
            regions.Add(new Region(clip,track,source));
        }
        if(Notes.Count>65536) throw new InvalidDataException("Event limit");
        var events=ImmutableArray.CreateBuilder<ScheduledNote>();
        foreach(var note in Notes.OrderBy(n=>n?.StartTick)) {
            if(note==null) throw new InvalidDataException("Missing note");
            long start=Tempo.TickToFrame(note.StartTick);
            long end=Math.Max(checked(start+1),Tempo.TickToFrame(note.EndTick));
            if(end>Audio.MaxEnd) throw new InvalidDataException("Note outside timeline");
            events.Add(new ScheduledNote(note,start,end));
        }
        return new RenderSnapshot(Frames,regions.ToImmutable(),events.ToImmutable());
    }
}
