using System;
using System.Collections.Generic;
using System.IO;

namespace Dtm.MidiDomain {
    public sealed class SmfReadResult {
        public readonly TempoMap Tempo;
        public readonly Meter Meter;
        public readonly int SkippedMetaEvents;
        readonly Note[] notes;
        internal SmfReadResult(TempoMap tempo, Meter meter, Note[] notes, int skipped) {
            Tempo=tempo; Meter=meter; this.notes=notes; SkippedMetaEvents=skipped;
        }
        public Note[] GetNotes() { return (Note[])notes.Clone(); }
    }

    // Strict format 0, PPQ. Non-note channel messages and system messages are deliberately rejected.
    // Unknown meta events are bounded and skipped, with a count returned to callers.
    public static class SmfReader {
        public const int MaxBytes=16*1024*1024, MaxEvents=300000, MaxNotes=100000;
        sealed class Cursor {
            readonly byte[] bytes;
            public int Pos { get; private set; }
            public int Remaining { get { return bytes.Length-Pos; } }
            public Cursor(byte[] bytes) { this.bytes=bytes; }
            public int Byte() {
                if (Remaining < 1) throw Bad("Unexpected end of file.");
                return bytes[Pos++];
            }
            public int DataByte() {
                int b=Byte(); if(b>127) throw Bad("Invalid MIDI data byte."); return b;
            }
            public int U16() { return (Byte()<<8)|Byte(); }
            public uint U32() { return (uint)Byte()<<24 | (uint)Byte()<<16 | (uint)Byte()<<8 | (uint)Byte(); }
            public int Vlq() {
                int value=0;
                for(int i=0;i<4;i++) {
                    int b=Byte();
                    if(i==0 && b==128) throw Bad("Noncanonical variable-length quantity.");
                    value=(value<<7)|(b&127);
                    if((b&128)==0) return value;
                }
                throw Bad("Variable-length quantity exceeds four bytes.");
            }
            public void Skip(int count) {
                if(count<0 || count>Remaining) throw Bad("Chunk or event exceeds input boundary.");
                Pos+=count;
            }
        }
        static InvalidDataException Bad(string message) { return new InvalidDataException(message); }

        public static SmfReadResult Read(byte[] data, int sampleRate=48000) {
            if(data==null) throw new ArgumentNullException("data");
            if(sampleRate<8000 || sampleRate>384000) throw new ArgumentOutOfRangeException("sampleRate");
            if(data.Length>MaxBytes) throw Bad("SMF exceeds size limit.");
            var r=new Cursor(data);
            if(r.U32()!=0x4d546864 || r.U32()!=6) throw Bad("Unsupported MThd header.");
            if(r.U16()!=0 || r.U16()!=1) throw Bad("Only format 0 with one track is supported.");
            int ppq=r.U16();
            if(ppq<1 || ppq>32767) throw Bad("Only positive PPQ timing is supported.");
            if(r.U32()!=0x4d54726b || r.U32()!=r.Remaining) throw Bad("Invalid track length or trailing data.");

            var starts=new int[16,128];
            var velocities=new int[16,128];
            var notes=new List<Note>();
            var tempos=new List<TempoPoint>();
            Meter meter=new Meter(4,4);
            bool meterSeen=false, ended=false;
            int tick=0, running=0, total=0, skipped=0, active=0;
            while(r.Remaining>0) {
                if(++total>MaxEvents) throw Bad("Event count exceeds limit.");
                int delta=r.Vlq();
                if(delta>int.MaxValue-tick) throw Bad("Absolute tick exceeds limit.");
                tick+=delta;
                int b=r.Byte();
                if(b==0xff) {
                    running=0;
                    int meta=r.DataByte(), length=r.Vlq();
                    if(length>r.Remaining) throw Bad("Meta event exceeds track boundary.");
                    if(meta==0x2f) {
                        if(length!=0 || r.Remaining!=0 || active!=0) throw Bad("Invalid end of track or unclosed note.");
                        ended=true; break;
                    }
                    if(meta==0x51) {
                        if(length!=3 || tempos.Count>=65536 ||
                            (tempos.Count>0 && tempos[tempos.Count-1].Tick>=tick))
                            throw Bad("Invalid or duplicate tempo.");
                        int us=(r.Byte()<<16)|(r.Byte()<<8)|r.Byte();
                        if(us==0) throw Bad("Tempo cannot be zero.");
                        tempos.Add(new TempoPoint(tick,us));
                    } else if(meta==0x58) {
                        if(length!=4 || meterSeen || tick!=0) throw Bad("Unsupported time signature change or duplicate.");
                        int numerator=r.Byte(), denominatorPower=r.Byte();
                        r.Skip(2);
                        if(numerator==0 || denominatorPower>7) throw Bad("Invalid time signature.");
                        meter=new Meter(numerator,1<<denominatorPower);
                        if((ppq*4)%meter.Denominator!=0) throw Bad("Time signature has nonintegral ticks.");
                        meterSeen=true;
                    } else { r.Skip(length); skipped++; }
                    continue;
                }
                if(b>=0xf0) throw Bad("System/SysEx events are unsupported.");
                int status, pitch;
                if(b>=0x80) {
                    status=b; running=b; pitch=r.DataByte();
                } else {
                    if(running==0) throw Bad("Running status without preceding channel status.");
                    status=running; pitch=b;
                }
                int command=status&0xf0, channel=status&15;
                if(command!=0x80 && command!=0x90) throw Bad("Only note channel events are supported.");
                int velocity=r.DataByte();
                if(command==0x90 && velocity>0) {
                    if(velocities[channel,pitch]!=0) throw Bad("Overlapping same-pitch/channel notes.");
                    starts[channel,pitch]=tick; velocities[channel,pitch]=velocity; active++;
                } else {
                    int onVelocity=velocities[channel,pitch], start=starts[channel,pitch];
                    if(onVelocity==0 || tick<=start || notes.Count>=MaxNotes) throw Bad("Unmatched or zero-duration note-off, or note limit.");
                    notes.Add(new Note(pitch,onVelocity,start,tick-start,channel));
                    velocities[channel,pitch]=0; active--;
                }
            }
            if(!ended) throw Bad("End of track is required.");
            if(tempos.Count==0 || tempos[0].Tick!=0) {
                if(tempos.Count>=65536) throw Bad("Default tempo would exceed tempo point limit.");
                tempos.Insert(0,new TempoPoint(0,500000));
            }
            notes.Sort(delegate(Note a,Note b) {
                int c=a.StartTick.CompareTo(b.StartTick); if(c!=0)return c;
                c=a.Channel.CompareTo(b.Channel); return c!=0?c:a.Pitch.CompareTo(b.Pitch);
            });
            return new SmfReadResult(new TempoMap(ppq,sampleRate,tempos),meter,notes.ToArray(),skipped);
        }
    }
}
