using System;
using System.IO;
using Dtm.MidiDomain;

class SmfReaderTests {
    static int passed;
    static void Check(bool ok, string name) { if(!ok)throw new Exception(name); passed++; }
    static void Reject(byte[] b, string name) {
        try { SmfReader.Read(b); } catch(InvalidDataException) { passed++; return; }
        throw new Exception("Accepted: "+name);
    }
    static byte[] File(params byte[] track) {
        byte[] h={77,84,104,100,0,0,0,6,0,0,0,1,1,224,77,84,114,107,0,0,0,0};
        int n=track.Length; h[18]=(byte)(n>>24);h[19]=(byte)(n>>16);h[20]=(byte)(n>>8);h[21]=(byte)n;
        byte[] b=new byte[h.Length+n];h.CopyTo(b,0);track.CopyTo(b,h.Length);return b;
    }
    static void Main() {
        var tempo=new TempoMap(480,48000,new []{TempoPoint.FromBpm(0,120),TempoPoint.FromBpm(960,60),TempoPoint.FromBpm(1440,180)});
        var meter=new Meter(6,8);
        var input=new []{new Note(60,95,0,480,2),new Note(60,80,480,480,2),new Note(60,100,960,480,3)};
        byte[] file=SmfWriter.Write(tempo,meter,input);
        var round=SmfReader.Read(file);
        Check(round.Tempo.GetPoints().Length==3 && round.Tempo.TickToFrame(1920)==112000,"tempo map");
        Check(round.Meter.Numerator==6 && round.Meter.Denominator==8,"meter");
        var notes=round.GetNotes();
        Check(notes.Length==3,"count");
        for(int i=0;i<notes.Length;i++)
            Check(notes[i].Pitch==input[i].Pitch && notes[i].StartTick==input[i].StartTick && notes[i].Length==input[i].Length &&
                notes[i].Velocity==input[i].Velocity && notes[i].Channel==input[i].Channel,"note "+i);
        notes[0]=null;Check(round.GetNotes()[0]!=null,"result immutable");
        byte[] same=SmfWriter.Write(round.Tempo,round.Meter,round.GetNotes());
        Check(Convert.ToBase64String(file)==Convert.ToBase64String(same),"byte roundtrip");
        var rs=SmfReader.Read(File(0,0x90,60,99,0x83,0x60,60,0,0,60,88,0x83,0x60,60,0,0,0xff,0x2f,0));
        Check(rs.GetNotes().Length==2 && rs.GetNotes()[1].StartTick==480,"running status + zero velocity");
        Check(rs.Tempo.TickToFrame(480)==24000 && rs.Meter.Numerator==4,"defaults");
        var meta=SmfReader.Read(File(0,0xff,1,3,65,66,67,0,0xff,0x2f,0));
        Check(meta.SkippedMetaEvents==1,"ignored metadata counted");
        var later=SmfReader.Read(File(0x83,0x60,0xff,0x51,3,15,66,64,0,0xff,0x2f,0));
        Check(later.Tempo.GetPoints().Length==2 && later.Tempo.TickToFrame(480)==24000 && later.Tempo.TickToFrame(960)==72000,"initial default tempo");
        Reject(new byte[0],"empty");
        Reject(new byte[SmfReader.MaxBytes+1],"size");
        var malformed=(byte[])file.Clone();malformed[9]=1;Reject(malformed,"format1");
        malformed=(byte[])file.Clone();malformed[11]=2;Reject(malformed,"two tracks");
        malformed=(byte[])file.Clone();malformed[12]=0x80;Reject(malformed,"SMPTE");
        malformed=(byte[])file.Clone();malformed[21]++;Reject(malformed,"track boundary");
        Reject(File(0,0xff,0x2f,0,0),"trailing bytes");
        Reject(File(0,0xff,0x2f,1,0),"nonzero EOT");
        Reject(File(0,0xff,1,0),"missing EOT");
        Reject(File(0,0xff,1,5,0),"meta length");
        Reject(File(0,0x90,60,100,0,0xff,0x2f,0),"unclosed note");
        Reject(File(0,0x80,60,0,0,0xff,0x2f,0),"unmatched note-off");
        Reject(File(0,0x90,60,100,0,0x80,60,0,0,0xff,0x2f,0),"zero note duration");
        Reject(File(0,0x90,60,100,1,0x90,60,80,0,0xff,0x2f,0),"overlap");
        Reject(File(0,60,100,0,0xff,0x2f,0),"missing running status");
        Reject(File(0,0x90,60,100,0,0xff,1,0,1,60,0,0,0xff,0x2f,0),"running status cleared by meta");
        Reject(File(0,0x90,0x80,100,0,0xff,0x2f,0),"invalid MIDI data");
        Reject(File(0,0xf0,0,0,0xff,0x2f,0),"unsupported system");
        Reject(File(0,0xb0,1,1,0,0xff,0x2f,0),"unsupported CC");
        Reject(File(0x81,0x80,0x80,0x80,0,0xff,0x2f,0),"overlong VLQ");
        Reject(File(0x80,0,0xff,0x2f,0),"noncanonical VLQ");
        Reject(File(0,0xff,0x51,3,0,0,0,0,0xff,0x2f,0),"zero tempo");
        Reject(File(0,0xff,0x51,3,7,161,32,0,0xff,0x51,3,7,161,32,0,0xff,0x2f,0),"duplicate tempo");
        Reject(File(1,0xff,0x58,4,4,2,24,8,0,0xff,0x2f,0),"meter change");
        var mem=new MemoryStream();
        for(int i=0;i<9;i++) { byte[] e={0xff,0xff,0xff,0x7f,0xff,1,0};mem.Write(e,0,e.Length); }
        Reject(File(mem.ToArray()),"absolute tick overflow");
        mem=new MemoryStream();
        for(int i=0;i<=SmfReader.MaxEvents;i++) { byte[] e={0,0xff,1,0};mem.Write(e,0,e.Length); }
        Reject(File(mem.ToArray()),"event count");
        // Roundtrip maximum legal tempo map, including a point at tick zero.
        var maxTempos=new TempoPoint[65536];
        for(int i=0;i<maxTempos.Length;i++) maxTempos[i]=new TempoPoint(i,500000);
        byte[] maxTempoFile=SmfWriter.Write(new TempoMap(480,48000,maxTempos),new Meter(4,4),new Note[0]);
        var maxMap=SmfReader.Read(maxTempoFile).Tempo.GetPoints();
        Check(maxMap.Length==65536 && maxMap[0].Tick==0 && maxMap[65535].Tick==65535,"maximum tempo map roundtrip");
        mem=new MemoryStream();
        byte[] tempoAtNextTick={1,0xff,0x51,3,7,161,32};
        for(int i=0;i<65535;i++) mem.Write(tempoAtNextTick,0,tempoAtNextTick.Length);
        var maxWithDefault=new MemoryStream();
        mem.WriteTo(maxWithDefault);
        byte[] eot={0,0xff,0x2f,0};
        maxWithDefault.Write(eot,0,eot.Length);
        Check(SmfReader.Read(File(maxWithDefault.ToArray())).Tempo.GetPoints().Length==65536,"default tempo fits at limit");
        mem.Write(tempoAtNextTick,0,tempoAtNextTick.Length);
        mem.Write(eot,0,eot.Length);
        Reject(File(mem.ToArray()),"default tempo would exceed limit");
        // Exhaustively truncate a valid but small SMF.
        for(int i=0;i<file.Length;i++) { var b=new byte[i]; Array.Copy(file,b,i); Reject(b,"truncation "+i); }
        Console.WriteLine("PASS "+passed+" SMF reader checks");
    }
}
