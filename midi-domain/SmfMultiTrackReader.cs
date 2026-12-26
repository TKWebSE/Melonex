using System;
using System.Collections.Generic;
using System.IO;

namespace Dtm.MidiDomain {
    public sealed class TrackNote {
        public readonly int TrackIndex;
        public readonly Note Note;
        internal TrackNote(int track,Note note) { TrackIndex=track; Note=note; }
    }
    public sealed class TrackInfo {
        public readonly int TrackIndex, EndTick, SkippedMetaEvents;
        internal TrackInfo(int track,int endTick,int skipped) {
            TrackIndex=track; EndTick=endTick; SkippedMetaEvents=skipped;
        }
    }
    public sealed class MultiTrackSmf {
        public readonly int Format;
        public readonly TempoMap Tempo;
        public readonly Meter Meter;
        public readonly bool InitialTempoDefaulted, MeterDefaulted;
        readonly TrackNote[] notes;
        readonly TrackInfo[] tracks;
        internal MultiTrackSmf(int format,TempoMap tempo,Meter meter,bool defaultTempo,bool defaultMeter,
                               List<TrackNote> notes,List<TrackInfo> tracks) {
            Format=format; Tempo=tempo; Meter=meter; InitialTempoDefaulted=defaultTempo; MeterDefaulted=defaultMeter;
            this.notes=notes.ToArray(); this.tracks=tracks.ToArray();
        }
        public TrackNote[] GetNotes() { return (TrackNote[])notes.Clone(); }
        public TrackInfo[] GetTracks() { return (TrackInfo[])tracks.Clone(); }
        // Explicit tempo/meter metadata can only originate in track zero in this subset.
        public const int ConductorTrackIndex=0;
    }

    // Strict, independent, note-oriented SMF 0/1 parser. The existing SmfReader is not changed.
    public static class SmfMultiTrackReader {
        public const int MaxTracks=256, MaxTempoPoints=65536;
        static InvalidDataException Bad(string text) { return new InvalidDataException(text); }
        sealed class Cursor {
            readonly byte[] data;
            int end;
            public int Position { get; private set; }
            public int Remaining { get { return end-Position; } }
            public Cursor(byte[] data) { this.data=data;end=data.Length; }
            public int Byte() {
                if(Remaining==0)throw Bad("Truncated header or track.");
                return data[Position++];
            }
            public int DataByte() {
                int b=Byte();if(b>127)throw Bad("Invalid MIDI data byte.");return b;
            }
            public int U16() { return (Byte()<<8)|Byte(); }
            public uint U32() { return (uint)Byte()<<24|(uint)Byte()<<16|(uint)Byte()<<8|(uint)Byte(); }
            public int Vlq() {
                int n=0;
                for(int i=0;i<4;i++) {
                    int b=Byte();
                    if(i==0 && b==128)throw Bad("Noncanonical VLQ.");
                    n=(n<<7)|(b&127);
                    if((b&128)==0)return n;
                }
                throw Bad("VLQ exceeds four bytes.");
            }
            public void Skip(int n) {
                if(n<0||n>Remaining)throw Bad("Event exceeds track boundary.");Position+=n;
            }
            public void EnterTrack() {
                if(U32()!=0x4d54726b)throw Bad("Invalid MTrk chunk.");
                uint len=U32();
                if(len>Remaining)throw Bad("Track exceeds file boundary.");
                end=Position+(int)len;
            }
            public void ExitTrack() {
                if(Remaining!=0)throw Bad("Unconsumed track data.");
                end=data.Length;
            }
        }
        sealed class Parsed {
            public readonly List<TrackNote> Notes=new List<TrackNote>();
            public readonly List<TrackInfo> Tracks=new List<TrackInfo>();
            public readonly List<TempoPoint> Tempos=new List<TempoPoint>();
            public readonly int Ppq;
            public Meter Meter=new Meter(4,4);
            public bool MeterSeen;
            public int Events;
            public Parsed(int ppq) { Ppq=ppq; }
        }
        static void Track(Cursor r,int index,Parsed result) {
            r.EnterTrack();
            int tick=0,running=0,active=0,skipped=0;
            var starts=new int[16,128];var velocities=new int[16,128];
            bool ended=false;
            while(r.Remaining>0) {
                if(++result.Events>SmfReader.MaxEvents)throw Bad("Aggregate event limit exceeded.");
                int delta=r.Vlq();
                if(delta>int.MaxValue-tick)throw Bad("Absolute tick exceeds limit.");
                tick+=delta;
                int b=r.Byte();
                if(b==0xff) {
                    running=0;
                    int kind=r.DataByte(),length=r.Vlq();
                    if(length>r.Remaining)throw Bad("Meta event exceeds track boundary.");
                    if(kind==0x2f) {
                        if(length!=0 || r.Remaining!=0 || active!=0)throw Bad("Invalid EOT or unclosed notes.");
                        ended=true;break;
                    }
                    if(kind==0x51) {
                        if(index!=0)throw Bad("Tempo metadata outside conductor track.");
                        var tempos=result.Tempos;
                        if(length!=3 || tempos.Count>=MaxTempoPoints ||
                            (tempos.Count>0 && tempos[tempos.Count-1].Tick>=tick))
                            throw Bad("Invalid, duplicate or excess tempo points.");
                        int us=(r.Byte()<<16)|(r.Byte()<<8)|r.Byte();
                        if(us==0)throw Bad("Tempo cannot be zero.");
                        tempos.Add(new TempoPoint(tick,us));
                    } else if(kind==0x58) {
                        if(index!=0)throw Bad("Time signature metadata outside conductor track.");
                        if(length!=4 || result.MeterSeen || tick!=0)throw Bad("Time signature change/duplicate unsupported.");
                        int numerator=r.Byte(),power=r.Byte();r.Skip(2);
                        if(numerator==0||power>7)throw Bad("Invalid time signature.");
                        var meter=new Meter(numerator,1<<power);
                        if((result.Ppq*4)%meter.Denominator!=0)throw Bad("Nonintegral meter ticks.");
                        result.Meter=meter;result.MeterSeen=true;
                    } else {r.Skip(length);skipped++;}
                    continue;
                }
                if(b>=0xf0)throw Bad("System and SysEx events unsupported.");
                int status,pitch;
                if(b>=0x80){status=b;running=b;pitch=r.DataByte();}
                else {
                    if(running==0)throw Bad("Missing track-local running status.");
                    status=running;pitch=b;
                }
                int cmd=status&0xf0,channel=status&15;
                if(cmd!=0x80 && cmd!=0x90)throw Bad("Non-note channel events unsupported.");
                int velocity=r.DataByte();
                if(cmd==0x90 && velocity>0) {
                    if(velocities[channel,pitch]!=0)throw Bad("Overlapping notes in track.");
                    velocities[channel,pitch]=velocity;starts[channel,pitch]=tick;active++;
                } else {
                    int on=velocities[channel,pitch],start=starts[channel,pitch];
                    if(on==0 || tick<=start)throw Bad("Unmatched or zero-duration note-off.");
                    if(result.Notes.Count>=SmfReader.MaxNotes)throw Bad("Aggregate note limit exceeded.");
                    result.Notes.Add(new TrackNote(index,new Note(pitch,on,start,tick-start,channel)));
                    velocities[channel,pitch]=0;active--;
                }
            }
            if(!ended)throw Bad("Missing end of track.");
            result.Tracks.Add(new TrackInfo(index,tick,skipped));
            r.ExitTrack();
        }
        public static MultiTrackSmf Read(byte[] data,int sampleRate=48000) {
            if(data==null)throw new ArgumentNullException("data");
            if(sampleRate<8000||sampleRate>384000)throw new ArgumentOutOfRangeException("sampleRate");
            if(data.Length>SmfReader.MaxBytes)throw Bad("SMF exceeds aggregate byte limit.");
            var r=new Cursor(data);
            if(r.U32()!=0x4d546864||r.U32()!=6)throw Bad("Unsupported MThd header.");
            int format=r.U16(), trackCount=r.U16(),ppq=r.U16();
            if(format!=0 && format!=1)throw Bad("Only format 0 and 1 supported.");
            if(trackCount<1||trackCount>MaxTracks||(format==0&&trackCount!=1))
                throw Bad("Invalid or excess track count.");
            if(ppq<1||ppq>32767)throw Bad("Positive PPQ required.");
            var result=new Parsed(ppq);
            for(int i=0;i<trackCount;i++)Track(r,i,result);
            if(r.Remaining!=0)throw Bad("Extra bytes after specified tracks.");
            bool defaultTempo=result.Tempos.Count==0||result.Tempos[0].Tick!=0;
            if(defaultTempo) {
                if(result.Tempos.Count>=MaxTempoPoints)throw Bad("Default tempo exceeds limit.");
                result.Tempos.Insert(0,new TempoPoint(0,500000));
            }
            // Stable ordering: tick, track, channel, pitch. Adjacent same-pitch notes are permitted.
            result.Notes.Sort(delegate(TrackNote a,TrackNote b) {
                int c=a.Note.StartTick.CompareTo(b.Note.StartTick);if(c!=0)return c;
                c=a.TrackIndex.CompareTo(b.TrackIndex);if(c!=0)return c;
                c=a.Note.Channel.CompareTo(b.Note.Channel);return c!=0?c:a.Note.Pitch.CompareTo(b.Note.Pitch);
            });
            var ends=new int[16,128];
            foreach(var origin in result.Notes) {
                Note n=origin.Note;
                if(n.StartTick<ends[n.Channel,n.Pitch])throw Bad("Overlapping same-channel/pitch notes across tracks.");
                ends[n.Channel,n.Pitch]=n.EndTick;
            }
            return new MultiTrackSmf(format,new TempoMap(ppq,sampleRate,result.Tempos),result.Meter,
                                    defaultTempo,!result.MeterSeen,result.Notes,result.Tracks);
        }
    }
}
