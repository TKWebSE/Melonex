using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Dtm.Editing;
using Dtm.MidiDomain;

readonly record struct ScheduledNote(int Id,Note Note,long Start,long End) {
    public int Track => 0; // single DTM2 MIDI bus, including confirmed SMF 1 imports
    public int Channel => Note.Channel;
}
readonly record struct Source(int Channels,ImmutableArray<byte> Data) {
    public long Frames => Data.Length/(2*Channels);
    public short Sample(long frame,int channel) =>
        BitConverter.ToInt16(Data.AsSpan(checked((int)(frame*2*Channels))+2*(channel%Channels),2));
}
readonly record struct Region(Clip Clip,int Track,Source Source);
sealed record RenderSnapshot(long Frames,ImmutableArray<Region> Regions,ImmutableArray<ScheduledNote> Events,TempoMap Tempo);

// Only the editor mutates the timeline. Freeze source bytes once per session.
sealed class ProjectModel {
    public const int PlaybackLimit=Mix.Limit/2;
    public static int PlaybackFrames(long frames) =>
        frames is >=0 and <=PlaybackLimit ? (int)frames : throw new InvalidDataException("Playback timeline too long");
    public readonly Timeline Audio=new(48000);
    public TempoMap Tempo { get; private set; }
    public Meter Meter { get; private set; }=new(4,4);
    public int SkippedMetaEvents { get; private set; }
    public void ReplaceMidi(TempoMap map,Note[] notes,Meter meter=null,int skipped=0) {
        meter??=new Meter(4,4);
        meter.TicksPerBar(map.Ppq);
        if(skipped<0 || skipped>SmfReader.MaxEvents) throw new InvalidDataException("MIDI meta count");
        if(map.SampleRate!=48000 || notes.Length>65536) throw new InvalidDataException("MIDI 上限を超えています。");
        Tempo=map;
        Meter=meter;
        SkippedMetaEvents=skipped;
        Notes.Clear();
        Notes.AddRange(notes);
    }
    public RenderSnapshot PlanForMix() => Custom || Edited || Notes.Count!=0 ? Compile() : null;
    public readonly List<Note> Notes=new();
    readonly Dictionary<string,Source> sources=new();
    readonly Dictionary<string,int> tracks=new();
    readonly int baseline;
    // Notes, clips and tempo maps are immutable, so comparing references finds every
    // edit, including direct changes to Notes or Audio. Editor thread only.
    RenderSnapshot compiled;
    ImmutableArray<Note> compiledNotes;
    ImmutableArray<Clip> compiledClips;
    bool Current => compiled!=null && ReferenceEquals(compiled.Tempo,Tempo) &&
        CollectionsMarshal.AsSpan(Notes).SequenceEqual(compiledNotes.AsSpan()) &&
        Audio.Clips.SequenceEqual(compiledClips);
    internal int Compilations { get; private set; }
    internal IEnumerable<Source> Sources => sources.Values;
    public long Frames => Notes.Count==0 ? Audio.Length : Compile().Frames;
    public bool Edited => Audio.EvictedCount+Audio.UndoCount>baseline;
    public bool Undo() => Edited && Audio.Undo();
    public readonly bool Custom;
    public int AssetCount => sources.Count;
    public Source Asset(int index) => sources["S"+(index+1)];
    public ProjectModel(Mix mix,TempoMap tempo=null,Clip[] restored=null,ProjectModel previous=null) {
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
            // Share the frozen bytes of an unchanged track. Track.Audio is a mutable array,
            // so compare the content instead of trusting its identity.
            sources.Add(source,previous!=null && previous.sources.TryGetValue(source,out var kept) &&
                kept.Channels==t.Channels && kept.Data.AsSpan().SequenceEqual(t.Audio)
                ? kept : new Source(t.Channels,ImmutableArray.Create(t.Audio)));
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
        if(Current) return compiled;
        var result=Build();
        compiledNotes=ImmutableArray.CreateRange(Notes);
        compiledClips=ImmutableArray.CreateRange(Audio.Clips);
        Compilations++;
        return compiled=result;
    }
    RenderSnapshot Build() {
        var regions=ImmutableArray.CreateBuilder<Region>();
        foreach(var clip in Audio.Clips.OrderBy(c=>c.Start).ThenBy(c=>c.Id,StringComparer.Ordinal)) {
            if(!tracks.TryGetValue(clip.TrackId,out int track) ||
               !sources.TryGetValue(clip.SourceId,out var source) || source.Frames!=clip.SourceLength ||
               clip.Offset>source.Frames-clip.Length || clip.End>Audio.MaxEnd)
                throw new InvalidDataException("Clip source or track mismatch");
            regions.Add(new Region(clip,track,source));
        }
        if(Notes.Count>65536) throw new InvalidDataException("Event limit");
        long length=Audio.Length;
        var events=ImmutableArray.CreateBuilder<ScheduledNote>();
        foreach(var note in Notes.OrderBy(n=>n?.StartTick)) {
            if(note==null) throw new InvalidDataException("Missing note");
            long start=Tempo.TickToFrame(note.StartTick);
            long end=Math.Max(checked(start+1),Tempo.TickToFrame(note.EndTick));
            if(end>Audio.MaxEnd) throw new InvalidDataException("Note outside timeline");
            length=Math.Max(length,checked(end+MidiRenderer.Tail));
            events.Add(new ScheduledNote(events.Count,note,start,end));
        }
        return new RenderSnapshot(length,regions.ToImmutable(),events.ToImmutable(),Tempo);
    }
}
