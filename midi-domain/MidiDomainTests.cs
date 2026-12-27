using System;
using System.IO;
using Dtm.MidiDomain;

class MidiDomainTests {
    static int passed;
    static void Check(bool ok, string name) {
        if (!ok) throw new Exception(name);
        passed++;
    }
    static void Reject(Action action, string name) {
        try { action(); } catch (ArgumentException) { passed++; return; }
        throw new Exception("Accepted: " + name);
    }
    static int Read32(byte[] b, int i) { return (b[i]<<24)|(b[i+1]<<16)|(b[i+2]<<8)|b[i+3]; }
    static void Main() {
        var map = new TempoMap(480, 48000, new [] { TempoPoint.FromBpm(0,120), TempoPoint.FromBpm(960,60),
            TempoPoint.FromBpm(1440,180) });
        Check(map.TickToFrame(480)==24000, "120 bpm");
        Check(map.TickToFrame(960)==48000, "tempo boundary 1");
        Check(map.TickToFrame(1440)==96000, "60 bpm");
        Check(map.TickToFrame(1920)==112000, "180 bpm and rounding");
        Check(map.FrameToTick(48000)==960 && map.FrameToTick(96000)==1440, "inverse boundaries");
        Check(map.FrameToTick(47950)==959 && map.FrameToTick(48100)==961, "inverse neighbours");
        for (int t=0;t<2000;t++) if (map.FrameToTick(map.TickToFrame(t))!=t) throw new Exception("round trip at "+t);
        passed++;
        var fractional = new TempoMap(960,44100,new [] { TempoPoint.FromBpm(0,180) });
        Check(fractional.TickToFrame(960)==14700, "44100Hz");
        Check(fractional.FrameToTick(fractional.TickToFrame(959))==959,"fractional round trip");
        var points=map.GetPoints(); points[0]=TempoPoint.FromBpm(0,60);
        Check(map.TickToFrame(480)==24000, "immutable map");
        Check(new Meter(4,4).TicksPerBar(480)==1920 && new Meter(6,8).TicksPerBar(480)==1440, "meter");
        Check(Grid.QuantizeTick(59,120)==0 && Grid.QuantizeTick(60,120)==120 && Grid.QuantizeTick(61,120)==120, "grid midpoint");
        Check(Grid.QuantizeTick(1,3)==0 && Grid.QuantizeTick(2,3)==3, "odd grid");
        var n1=new Note(60,100,59,480,3);
        var snapped=Grid.QuantizeStart(n1,120);
        Check(snapped.StartTick==0 && snapped.Length==480 && snapped.Channel==3 && n1.StartTick==59, "immutable note");
        Reject(()=>new Note(-1,100,0,1),"pitch");
        Reject(()=>new Note(60,0,0,1),"velocity");
        Reject(()=>new Note(60,100,0,1,16),"channel");
        Reject(()=>new Note(60,100,int.MaxValue,1),"overflow");
        Reject(()=>new Note(60,100,0,0),"zero duration");
        Reject(()=>new Meter(4,3),"bad meter");
        Reject(()=>new Meter(4,128).TicksPerBar(1),"nonintegral ticks");
        Reject(()=>TempoPoint.FromBpm(0,0),"zero tempo");
        Reject(()=>new TempoPoint(0,0),"zero us");
        Reject(()=>new TempoMap(480,48000,new []{TempoPoint.FromBpm(1,120)}),"missing start");
        Reject(()=>new TempoMap(480,48000,new []{TempoPoint.FromBpm(0,120), TempoPoint.FromBpm(0,60)}),"duplicate tempo");
        Reject(()=>map.TickToFrame(-1),"negative tick");
        Reject(()=>map.FrameToTick(-1),"negative frame");
        Reject(()=>Grid.QuantizeTick(0,0),"zero grid");
        Reject(()=>Grid.QuantizeTick(int.MaxValue,2),"grid overflow");
        var simple=new TempoMap(480,48000,new []{TempoPoint.FromBpm(0,120)});
        byte[] midi=SmfWriter.Write(simple,new Meter(4,4),new []{new Note(60,100,0,480,3),new Note(60,100,480,480,3)});
        Check(Read32(midi,0)==0x4d546864 && Read32(midi,4)==6 && midi[8]==0 && midi[9]==0 &&
             midi[10]==0 && midi[11]==1 && midi[12]==1 && midi[13]==224, "SMF header");
        Check(Read32(midi,14)==0x4d54726b && Read32(midi,18)==midi.Length-22, "track length");
        byte[] expected={0,255,81,3,7,161,32,0,255,88,4,4,2,24,8,0,147,60,100,
            131,96,131,60,0,0,147,60,100,131,96,131,60,0,0,255,47,0};
        Check(expected.Length==midi.Length-22,"SMF event length");
        for (int i=0;i<expected.Length;i++) if(midi[i+22]!=expected[i]) throw new Exception("SMF byte "+i);
        passed++;
        Reject(()=>SmfWriter.Write(simple,new Meter(4,4),new []{new Note(60,100,0,480),new Note(60,100,479,480)}),"overlapping same-pitch/channel");
        Reject(()=>SmfWriter.Write(simple,new Meter(4,4),new []{new Note(60,100,0x10000000,1)}),"SMF delta range");
        Check(SmfWriter.Write(map,new Meter(6,8),new Note[0]).Length>40,"tempo map export");
        Console.WriteLine("PASS "+passed+" MIDI domain checks");
    }
}
