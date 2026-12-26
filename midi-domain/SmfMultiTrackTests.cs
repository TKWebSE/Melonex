using System;
using System.Collections.Generic;
using System.IO;
using Dtm.MidiDomain;

class SmfMultiTrackTests {
    static int passed;
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);passed++;}
    static void Reject(byte[] bytes,string name){
        try{SmfMultiTrackReader.Read(bytes);}catch(InvalidDataException){passed++;return;}
        throw new Exception("Accepted "+name);
    }
    static readonly byte[] Eot={0,0xff,0x2f,0};
    static void Write(Stream s,params byte[] b){s.Write(b,0,b.Length);}
    static byte[] File(int format,params byte[][] tracks){
        using(var s=new MemoryStream()){
            Write(s,77,84,104,100,0,0,0,6,0,(byte)format,(byte)(tracks.Length>>8),(byte)tracks.Length,1,224);
            foreach(var track in tracks){
                int n=track.Length;Write(s,77,84,114,107,(byte)(n>>24),(byte)(n>>16),(byte)(n>>8),(byte)n);
                Write(s,track);
            }
            return s.ToArray();
        }
    }
    static byte[] Repeated(byte[] evt,int count){
        using(var s=new MemoryStream()){
            for(int i=0;i<count;i++)Write(s,evt);
            Write(s,Eot);return s.ToArray();
        }
    }
    static void Main(){
        // No melody: isolated fixed-pitch synthetic MIDI events.
        byte[] conductor={0,0xff,0x51,3,7,161,32,0,0xff,0x58,4,6,3,24,8,
                          0x87,0x40,0xff,0x51,3,15,66,64,0,0xff,0x2f,0};
        byte[] one={0,0x90,60,80,0x83,0x60,60,0,0,0xff,0x2f,0};
        byte[] two={0,0x91,60,90,0x87,0x40,0x81,60,0,0,0xff,0x2f,0};
        var multi=SmfMultiTrackReader.Read(File(1,conductor,one,two));
        Check(multi.Format==1 && multi.GetTracks().Length==3,"format and track count");
        var n=multi.GetNotes();var tracks=multi.GetTracks();
        Check(n.Length==2 && n[0].TrackIndex==1 && n[1].TrackIndex==2,"stable origin order");
        Check(n[0].Note.Length==480 && n[0].Note.Velocity==80 && n[0].Note.Channel==0,"track1 data");
        Check(n[1].Note.Length==960 && n[1].Note.Channel==1,"track2 data");
        Check(tracks[0].TrackIndex==0 && tracks[0].EndTick==960 && tracks[1].EndTick==480,"track ends");
        Check(multi.Meter.Numerator==6&&multi.Meter.Denominator==8&&!multi.MeterDefaulted,"meter");
        Check(!multi.InitialTempoDefaulted && multi.Tempo.GetPoints().Length==2 &&
              multi.Tempo.TickToFrame(960)==48000 && multi.Tempo.TickToFrame(1440)==96000,"tempo map");
        n[0]=null;tracks[0]=null;Check(multi.GetNotes()[0]!=null&&multi.GetTracks()[0]!=null,"immutable array snapshots");
        var defaults=SmfMultiTrackReader.Read(File(1,Eot,one));
        Check(defaults.InitialTempoDefaulted && defaults.MeterDefaulted && defaults.Tempo.TickToFrame(480)==24000 &&
              defaults.Meter.Numerator==4,"default conductor metadata");
        var later=SmfMultiTrackReader.Read(File(1,new byte[]{1,0xff,0x51,3,15,66,64,0,0xff,0x2f,0},one));
        Check(later.InitialTempoDefaulted && later.Tempo.GetPoints().Length==2,"insert initial default");
        var meta=SmfMultiTrackReader.Read(File(1,Eot,new byte[]{0,0xff,1,1,65,0,0xff,0x2f,0}));
        Check(meta.GetTracks()[1].SkippedMetaEvents==1,"metadata provenance");
        byte[] adjacent={0x83,0x60,0x90,60,90,1,0x80,60,0,0,0xff,0x2f,0};
        Check(SmfMultiTrackReader.Read(File(1,Eot,one,adjacent)).GetNotes().Length==2,"adjacent cross-track");
        Reject(File(1,Eot,one,one),"same channel/pitch overlap across tracks");
        byte[] near={0x83,0x5f,0x90,60,90,2,0x80,60,0,0,0xff,0x2f,0};
        Reject(File(1,Eot,one,near),"partial cross-track overlap");
        Reject(File(1,Eot,conductor),"metadata outside conductor");
        Reject(File(1,Eot,new byte[]{0,0xff,0x58,4,4,2,24,8,0,0xff,0x2f,0}),"meter outside conductor");
        Reject(File(1,new byte[]{0,0xff,0x51,3,7,161,32,0,0xff,0x51,3,7,161,32,0,0xff,0x2f,0},one),"tempo same tick conflict");
        Reject(File(1,new byte[]{1,0xff,0x58,4,4,2,24,8,0,0xff,0x2f,0},one),"meter change");
        Reject(File(1,Eot,new byte[]{0,60,90,1,60,0,0,0xff,0x2f,0}),"running status cannot cross track");
        Reject(File(1,Eot,new byte[]{0,0x90,60,90,0,0xff,1,0,1,60,0,0,0xff,0x2f,0}),"meta clears running status");
        Reject(File(1,Eot,new byte[]{0,0x90,60,90,0,0xff,0x2f,0}),"active note at EOT");
        Reject(File(1,Eot,new byte[]{0,0x80,60,0,0,0xff,0x2f,0}),"unmatched off");
        Reject(File(1,Eot,new byte[]{0,0xff,0x2f,0,0}),"trailing data inside chunk");
        Reject(File(1,Eot,new byte[]{0,0xff,1,8,1,2}),"cross-track meta read");
        Reject(File(1,new byte[]{0,0xff,1,8,1,2},one),"cross-track meta read 2");
        Reject(File(1,Eot,new byte[]{0x81,0x80,0x80,0x80,0,0xff,0x2f,0}),"VLQ overflow");
        Reject(File(1,Eot,new byte[]{0,0xf0,0,0,0xff,0x2f,0}),"SysEx reject");
        Reject(File(1,Eot,new byte[]{0,0xb0,1,2,0,0xff,0x2f,0}),"CC unsupported");
        var invalid=File(1,conductor,one);invalid[25]=0;invalid[24]=0; // replaced below using explicit track length mutations
        invalid=File(1,conductor,one);invalid[21]=255;Reject(invalid,"chunk exceeds file");
        invalid=File(1,conductor,one);invalid[21]=1;Reject(invalid,"chunk truncates event");
        invalid=File(1,conductor,one);invalid[11]=1;Reject(invalid,"unexpected extra chunk");
        invalid=File(1,conductor,one);invalid[11]=3;Reject(invalid,"missing chunk");
        invalid=File(1,conductor,one);invalid[12]=128;Reject(invalid,"SMPTE");
        Reject(File(2,Eot),"format2");
        Reject(File(0,Eot,Eot),"format0 track count");
        Reject(File(1),"zero tracks");
        var maxTracks=new byte[256][];for(int i=0;i<maxTracks.Length;i++)maxTracks[i]=Eot;
        Check(SmfMultiTrackReader.Read(File(1,maxTracks)).GetTracks().Length==256,"track limit inclusive");
        var tooMany=new byte[257][];for(int i=0;i<tooMany.Length;i++)tooMany[i]=Eot;Reject(File(1,tooMany),"track cap");
        Reject(new byte[SmfReader.MaxBytes+1],"aggregate bytes");
        var unknown=new byte[]{0,0xff,1,0};
        // Two tracks together: 299998 metadata events + 2 EOT = 300000.
        Check(SmfMultiTrackReader.Read(File(1,Repeated(unknown,149999),Repeated(unknown,149999))).GetTracks().Length==2,"aggregate events inclusive");
        Reject(File(1,Repeated(unknown,150000),Repeated(unknown,149999)),"aggregate event limit");
        byte[] a={0,0x90,60,100,1,0x80,60,0};byte[] b={0,0x91,60,100,1,0x81,60,0};
        Check(SmfMultiTrackReader.Read(File(1,Repeated(a,50000),Repeated(b,50000))).GetNotes().Length==100000,"aggregate notes inclusive");
        Reject(File(1,Repeated(a,50000),Repeated(b,50001)),"aggregate notes cap");
        byte[] firstTempo={0,0xff,0x51,3,7,161,32},nextTempo={1,0xff,0x51,3,7,161,32};
        using(var t=new MemoryStream()){
            Write(t,firstTempo);for(int i=1;i<65536;i++)Write(t,nextTempo);Write(t,Eot);
            Check(SmfMultiTrackReader.Read(File(1,t.ToArray(),Eot)).Tempo.GetPoints().Length==65536,"tempo cap inclusive");
        }
        Reject(File(1,Repeated(nextTempo,65536),Eot),"default tempo would exceed limit");

        var map=new TempoMap(480,48000,new []{TempoPoint.FromBpm(0,120),TempoPoint.FromBpm(960,60)});
        byte[] f0=SmfWriter.Write(map,new Meter(4,4),new []{new Note(60,100,0,480,2)});
        var old=SmfReader.Read(f0);var new0=SmfMultiTrackReader.Read(f0);
        Check(new0.Format==0 && new0.GetNotes().Length==old.GetNotes().Length &&
          new0.GetNotes()[0].Note.Channel==old.GetNotes()[0].Channel &&
          new0.Tempo.TickToFrame(1440)==old.Tempo.TickToFrame(1440),"format0 regression");
        byte[] fixture=File(1,conductor,one,two);
        for(int i=0;i<fixture.Length;i++){var cut=new byte[i];Array.Copy(fixture,cut,i);Reject(cut,"truncation "+i);}
        Console.WriteLine("PASS "+passed+" multitrack SMF checks");
    }
}
