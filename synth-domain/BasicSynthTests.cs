using System;
using Dtm.SynthDomain;

class BasicSynthTests {
    static int passed;
    static void Check(bool condition,string name) {
        if(!condition)throw new Exception(name);
        passed++;
    }
    static void Reject(Action action,string name) {
        try { action(); } catch(ArgumentException) { passed++; return; }
        throw new Exception("Accepted: "+name);
    }
    static float[] Run(BasicSynth synth,int count,int block=1024) {
        var result=new float[count];
        for(int i=0;i<count;) {
            int n=Math.Min(block,count-i); synth.Render(result,i,n); i+=n;
        }
        return result;
    }
    static double Peak(float[] array,int start=0) {
        double peak=0; for(int i=start;i<array.Length;i++)peak=Math.Max(peak,Math.Abs(array[i])); return peak;
    }
    static double Rms(float[] array,int start=0) {
        double sum=0; for(int i=start;i<array.Length;i++)sum+=array[i]*array[i];return Math.Sqrt(sum/(array.Length-start));
    }
    static int RisingCrossings(float[] array,int start,int end) {
        int n=0;for(int i=start+1;i<end;i++)if(array[i-1]<=0 && array[i]>0)n++;return n;
    }
    static void Main() {
        var s=new BasicSynth();
        Check(s.Position==0 && Peak(Run(s,80))==0 && s.Position==80,"initial silence and clock");
        Check(s.NoteOn(69,127),"start");
        var a=Run(s,48000);
        Check(a[0]==0 && Peak(a,1000)>0.249 && Peak(a)<=0.25,"attack and gain");
        Check(Math.Abs(RisingCrossings(a,1000,48000)*48000.0/47000-440)<2,"frequency");
        Check(s.Position==48080,"clock after multiple blocks");
        Check(!s.NoteOn(69,127),"duplicate note");
        Check(s.NoteOff(69) && !s.NoteOff(69),"release once");
        var release=Run(s,960);
        Check(Peak(release)>0 && Peak(release,480)==0 && s.ActiveVoiceCount==0,"release length and silence");
        Check(Peak(Run(s,128))==0,"post release");

        foreach(int rate in new []{8000,44100,96000,192000}) {
            var x=new BasicSynth(rate,1);
            x.NoteOn(69,127);
            var samples=Run(x,rate/2);
            Check(Math.Abs(RisingCrossings(samples,rate/20,rate/2)*rate/(double)(rate/2-rate/20)-440)<4,"rate "+rate);
        }
        var tri=new BasicSynth(48000,1,Waveform.Triangle);
        tri.NoteOn(69,127); var ts=Run(tri,48000);
        Check(Peak(ts)>0.24 && Peak(ts)<=0.25 && Math.Abs(RisingCrossings(ts,1000,48000)*48000.0/47000-440)<2,"triangle");
        var low=new BasicSynth();low.NoteOn(69,32);var l=Run(low,4800);
        var high=new BasicSynth();high.NoteOn(69,127);var h=Run(high,4800);
        Check(Math.Abs(Rms(l,1000)/Rms(h,1000)-32.0/127)<1e-5,"velocity linear");
        var continuous=new BasicSynth();continuous.NoteOn(69,90);var c=Run(continuous,2048,2048);
        var partitioned=new BasicSynth();partitioned.NoteOn(69,90);var d=Run(partitioned,2048,37);
        for(int i=0;i<c.Length;i++)if(c[i]!=d[i])throw new Exception("partition invariant "+i);
        passed++;

        var poly=new BasicSynth(48000,2);
        Check(poly.NoteOn(69,100,0) && poly.NoteOn(69,100,1),"channel-separated pitches");
        Check(poly.ActiveVoiceCount==2 && !poly.NoteOn(60,100,1),"voice cap rejects");
        Run(poly,500);poly.AllNotesOff(0);
        Check(poly.ActiveVoiceCount==2 && !poly.NoteOn(60,100,1),"release tail counted");
        Run(poly,480);Check(poly.ActiveVoiceCount==1 && poly.NoteOn(60,100,1),"voice returned");
        Run(poly,500);poly.AllNotesOff();Run(poly,480);
        Check(poly.ActiveVoiceCount==0 && Peak(Run(poly,100))==0,"all notes off");
        Check(poly.NoteOn(69,100) && poly.NoteOff(69) && poly.ActiveVoiceCount==0,"zero-time release");
        poly.NoteOn(69,127);Run(poly,100);poly.Reset(123456);
        Check(poly.ActiveVoiceCount==0 && poly.Position==123456 && Peak(Run(poly,80))==0,"seek silence");
        var instant=Run(poly,0);Check(instant.Length==0 && poly.Position==123536,"empty block");
        var padded=new float[]{9,9,9,9,9,9};
        poly.Render(padded,2,2);Check(padded[0]==9 && padded[1]==9 && padded[2]==0 && padded[3]==0 && padded[4]==9 && padded[5]==9,"buffer bounds");

        var clip=new BasicSynth(48000,16,Waveform.Sine,1,1,1);
        for(int i=0;i<16;i++)Check(clip.NoteOn(69,127,i),"poly note "+i);
        var mixed=Run(clip,4800);
        foreach(var z in mixed)if(float.IsNaN(z)||float.IsInfinity(z)||z<-1||z>1)throw new Exception("nonfinite or clip");
        Check(Peak(mixed)==1,"clipping guard");
        Reject(()=>new BasicSynth(7999),"sample rate");
        Reject(()=>new BasicSynth(polyphony:65),"voice cap");
        Reject(()=>new BasicSynth(waveform:(Waveform)99),"waveform");
        Reject(()=>new BasicSynth(attackMilliseconds:0),"attack");
        Reject(()=>new BasicSynth(releaseMilliseconds:1001),"release");
        Reject(()=>new BasicSynth(gain:double.NaN),"nan");
        Reject(()=>new BasicSynth(gain:double.PositiveInfinity),"inf");
        Reject(()=>s.NoteOn(-1,127),"pitch");
        Reject(()=>s.NoteOn(69,0),"velocity zero");
        Reject(()=>s.NoteOn(69,128),"velocity high");
        Reject(()=>s.NoteOn(69,127,16),"channel");
        Reject(()=>s.NoteOff(128),"off pitch");
        Reject(()=>s.AllNotesOff(-1),"off channel");
        Reject(()=>new BasicSynth(8000).NoteOn(127,100),"nyquist");
        Reject(()=>s.Reset(-1),"seek negative");
        var invalid=new float[]{3,4};long pos=s.Position;
        Reject(()=>s.Render(null,0,0),"null");
        Reject(()=>s.Render(invalid,-1,1),"negative offset");
        Reject(()=>s.Render(invalid,1,2),"buffer overrun");
        Reject(()=>s.Render(invalid,0,-1),"negative count");
        Reject(()=>s.Render(new float[16385],0,16385),"block cap");
        Check(invalid[0]==3 && invalid[1]==4 && pos==s.Position,"rejected buffer unchanged");
        s.Reset(long.MaxValue);
        Reject(()=>s.Render(invalid,0,1),"position overflow");
        Check(s.Position==long.MaxValue,"overflow unchanged");
        Console.WriteLine("PASS "+passed+" synth domain checks");
    }
}
