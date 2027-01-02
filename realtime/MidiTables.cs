using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Dtm.MidiDomain;

// Separate typed ID spaces. Next values are exclusive high-water marks.
// An edit returns a candidate; ProjectModel.ApplyMidi admits it atomically.
readonly record struct MidiTrackRow(int Id,string Name,int Channel,int Gain=100,bool Mute=false,bool Solo=false);
readonly record struct MidiClipRow(int Id,int TrackId,int Start,long Length);
readonly record struct MidiNoteRow(int Id,int ClipId,int Offset,int Length,int Pitch,int Velocity);
readonly record struct MidiIds(int Track,int Clip,int Note) {
    public MidiIds Merge(MidiIds other) => new(Math.Max(Track,other.Track),
        Math.Max(Clip,other.Clip),Math.Max(Note,other.Note));
    public static int Allocate(int next) => next is >0 and <int.MaxValue ? next :
        throw new InvalidDataException("MIDI ID exhausted");
}

sealed record MidiTables(MidiIds Next, ImmutableArray<MidiTrackRow> Tracks,
    ImmutableArray<MidiClipRow> Clips, ImmutableArray<MidiNoteRow> Rows) {
    public const int Limit=65536;
    public static readonly MidiTables Empty=new(new MidiIds(1,1,1),[],[],[]);

    public MidiTables AddTrack(string name) {
        int channel=Enumerable.Range(0,16).FirstOrDefault(c=>!Tracks.Any(t=>t.Channel==c),-1);
        if(channel<0) throw new InvalidDataException("MIDI トラックは16本までです。");
        int id=MidiIds.Allocate(Next.Track);
        return this with { Next=Next with {Track=id+1}, Tracks=Tracks.Add(new(id,name,channel)) };
    }
    public MidiTables AddClip(int track,int start,long length) {
        int id=MidiIds.Allocate(Next.Clip);
        return this with { Next=Next with {Clip=id+1}, Clips=Clips.Add(new(id,track,start,length)) };
    }
    public MidiTables AddNote(int clip,int offset,int length,int pitch,int velocity) {
        int id=MidiIds.Allocate(Next.Note);
        return this with { Next=Next with {Note=id+1}, Rows=Rows.Add(new(id,clip,offset,length,pitch,velocity)) };
    }

    public static MidiTables Split(Note[] notes,int bar,MidiIds next) {
        if(notes.Length>Limit || notes.Any(n=>n==null)) throw new InvalidDataException("Invalid MIDI notes");
        if(notes.Length==0) return Empty with {Next=next};
        long end=notes.Max(n=>n.EndTick);
        long span=((end+bar-1)/bar)*bar;
        var tracks=ImmutableArray.CreateBuilder<MidiTrackRow>();
        var clips=ImmutableArray.CreateBuilder<MidiClipRow>();
        var rows=ImmutableArray.CreateBuilder<MidiNoteRow>(notes.Length);
        var byChannel=new int[16];
        foreach(int channel in notes.Select(n=>n.Channel).Distinct().OrderBy(c=>c)) {
            int track=MidiIds.Allocate(next.Track), clip=MidiIds.Allocate(next.Clip);
            tracks.Add(new(track,"MIDI "+(tracks.Count+1),channel));
            clips.Add(new(clip,track,0,span));
            byChannel[channel]=clip;
            next=next with {Track=track+1,Clip=clip+1};
        }
        // Preserve file order for simultaneous attacks, including cross-channel ties.
        foreach(var n in notes) {
            int id=MidiIds.Allocate(next.Note);
            rows.Add(new(id,byChannel[n.Channel],n.StartTick,n.Length,n.Pitch,n.Velocity));
            next=next with {Note=id+1};
        }
        return new(next,tracks.ToImmutable(),clips.ToImmutable(),rows.MoveToImmutable());
    }

    public ImmutableArray<Note> Expand(int bar) {
        static void Require(bool ok) {
            if(!ok) throw new InvalidDataException("MIDI 表のID、参照、チャンネルまたは範囲が不正です。");
        }
        Require(Next.Track>0 && Next.Clip>0 && Next.Note>0 && Tracks.Length<=16 &&
            Clips.Length<=Limit && Rows.Length<=Limit);
        var tracks=new Dictionary<int,MidiTrackRow>();
        var channels=new HashSet<int>();
        foreach(var t in Tracks) {
            Require(t.Id>0 && t.Id<Next.Track && tracks.TryAdd(t.Id,t) && t.Gain is >=0 and <=200 &&
                t.Channel is >=0 and <=15 && channels.Add(t.Channel));
            Dtm2.ValidateName(t.Name);
        }
        var clips=new Dictionary<int,MidiClipRow>();
        foreach(var c in Clips) {
            // A migrated final partial bar may extend beyond Int32.MaxValue.
            Require(c.Id>0 && c.Id<Next.Clip && clips.TryAdd(c.Id,c) && tracks.ContainsKey(c.TrackId) &&
                c.Start>=0 && c.Length>0 && c.Length<=(long)int.MaxValue+bar-1-c.Start);
        }
        var ids=new HashSet<int>();
        var expanded=ImmutableArray.CreateBuilder<Note>(Rows.Length);
        foreach(var n in Rows) {
            Require(n.Id>0 && n.Id<Next.Note && ids.Add(n.Id) && clips.ContainsKey(n.ClipId));
            var clip=clips[n.ClipId];
            Require(n.Offset>=0 && n.Length>=1 && (long)n.Offset+n.Length<=clip.Length &&
                (long)clip.Start+n.Offset+n.Length<=int.MaxValue &&
                n.Pitch is >=0 and <=127 && n.Velocity is >=1 and <=127);
            expanded.Add(new Note(n.Pitch,n.Velocity,clip.Start+n.Offset,n.Length,tracks[clip.TrackId].Channel));
        }
        return expanded.MoveToImmutable();
    }
}
