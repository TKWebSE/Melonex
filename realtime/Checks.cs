using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

sealed class NullDevice : IOutput {
    public bool Lost,Disposed;
    public Blocks Source;
    public void Start(Blocks source) => Source=source;
    public long Frames => Lost ? throw new IOException("disconnected") : 0;
    public string Status => "Null";
    public void Dispose() => Disposed=true;
}

static class Checks {
    static void Require(bool ok,string reason) {
        if(!ok) throw new Exception(reason);
    }
    static Track Tone(int gain=1) {
        byte[] data=new byte[48000*2];
        for(int i=0;i<48000;i++)
            BitConverter.TryWriteBytes(data.AsSpan(i*2),(short)(gain*300*Math.Cos(i*Math.PI/24)));
        return new Track{Name="test.wav",Channels=1,Audio=data};
    }
    static void Verify(Mix mix) {
        var source=new Blocks(mix,0);
        var samples=new float[96000];
        for(int i=0;i<samples.Length;i+=514)
            source.Read(samples.AsSpan(i,Math.Min(514,samples.Length-i)));
        using var stream=new MemoryStream();
        using var w=new BinaryWriter(stream);
        mix.Render(w,0);
        Require(stream.Length==192044,"length");
        for(int i=0;i<samples.Length;i++)
            Require(MathF.Round(samples[i]*32768)==BitConverter.ToInt16(stream.GetBuffer(),44+2*i),"PCM mismatch");
        Require(samples[0]==300f/32768 && samples[1]==300f/32768,"stereo");
        var pair=new float[2];
        source.Seek(24);
        source.Read(pair);
        Require(pair[0]==-300f/32768 && source.Position(48001)==25,"seek");
        mix[0].Gain=50;
        mix[0].Pan=100;
        source.Publish(mix); source.Seek(0); source.Read(pair);
        Require(pair[0]==0 && pair[1]==150f/32768,"pan/gain");
        mix[0].Mute=true;
        source.Publish(mix); source.Seek(0); source.Read(pair);
        Require(pair[1]==0,"mute");
        var phase=new Mix{Tone(),Tone(-1)};
        source=new Blocks(phase,0); source.Read(samples);
        Require(samples.All(x=>x==0),"opposite phase");
        phase[1].Solo=true;
        source.Publish(phase); source.Seek(0); source.Read(pair);
        Require(pair[0]==-300f/32768,"solo");
        source=new Blocks(new Mix{Tone(100),Tone(100)},0);
        source.Read(samples);
        Require(samples[0]==32767f/32768 && samples[48]==-1,"clipping");
    }
    static void Load() {
        var mix=new Mix();
        for(int i=0;i<8;i++) mix.Add(Tone());
        var source=new Blocks(mix,0);
        float[] block=new float[512];
        for(int i=0;i<100;i++) source.Read(block);
        long start=Stopwatch.GetTimestamp();
        long before=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<11220;i++) {
            if(i%187==0) source.Seek(0);
            source.Read(block);
        }
        long bytes=GC.GetAllocatedBytesForCurrentThread()-before;
        Console.WriteLine($"8 tracks x 11220 blocks x 256 frames: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms, {bytes} B allocated");
        Require(bytes==0,"render allocation");
    }
    static void Failure(Mix mix) {
        var mock=new NullDevice();
        using var player=new Player(()=>mock);
        player.Start(mix,0);
        mock.Lost=true;
        try { _=player.Position; throw new Exception("disconnect"); }
        catch(IOException) { Require(!player.Running && mock.Disposed,"dispose"); }
        using var missing=new Player(()=>throw new IOException("missing"));
        try { missing.Start(mix,0); throw new Exception("no device"); }
        catch(IOException) { Require(!missing.Running,"missing"); }
    }
    static void UI(Mix mix,bool device) {
        using var ui=new Studio();
        string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".dtm");
        ui.ResetMix(mix,path);
        ui.Show(); Application.DoEvents();
        var row=ui.Controls.OfType<FlowLayoutPanel>().Single(p=>p.AutoScroll).Controls[0];
        var gain=row.Controls.OfType<NumericUpDown>().First();
        var mute=row.Controls.OfType<CheckBox>().First();
        gain.Value=60; mute.Checked=true;
        Require(mix[0].Gain==60 && mix[0].Mute,"controls");
        ui.Jump(1000);
        var slider=ui.Controls.OfType<TrackBar>().Single();
        Require(slider.Value==1000,"slider");
        slider.Focus();
        var msg=new Message();
        var shortcut=typeof(Studio).GetMethod("ProcessCmdKey",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
        mute.Focus();
        Require(!(bool)shortcut.Invoke(ui,new object[]{msg,Keys.Space}),"checkbox Space");
        slider.Focus();
        if(device) {
            Require((bool)shortcut.Invoke(ui,new object[]{msg,Keys.Space}),"Space");
            Thread.Sleep(120);
            Application.DoEvents();
            Require(slider.Value>1000,"UI playback");
            mute.Checked=false;
            ui.Jump(20000);
            for(int i=0;i<30 && slider.Value<=20000;i++) {
                Thread.Sleep(15);
                Application.DoEvents();
            }
            Console.WriteLine($"UI seek {slider.Value}");
            Require(slider.Value>20000,"UI seek");
            ui.Toggle();
        }
        Require((bool)shortcut.Invoke(ui,new object[]{msg,Keys.Control|Keys.S}),"Ctrl+S");
        try { Require(Project.Load(path)[0].Gain==60,"save"); }
        finally { File.Delete(path); }
        Console.WriteLine($"UI DPI {ui.DeviceDpi}, row {row.Size}");
        ui.ResetMix(new Mix(),null);
        ui.Close();
    }
    public static void Run(bool device) {
        try {
            Verify(new Mix{Tone()});
            Load();
            Failure(new Mix{Tone()});
            UI(new Mix{Tone()},device);
            if(device) {
                using var p=new Player();
                var m=new Mix{Tone(),Tone()};
                p.Start(m,0);
                Thread.Sleep(200);
                int a=p.Position;
                Console.WriteLine($"WASAPI active={p.Running} frame={a}");
                Require(a>0 && a<48000,"clock");
                m[0].Mute=true; p.Change(m); p.Seek(24000);
                Thread.Sleep(200);
                int b=p.Position;
                Console.WriteLine($"after seek={b}");
                Require(b>24000 && b<48000,"seek clock");
            }
            Console.WriteLine("PASS M1.5");
        } catch(Exception ex) {
            Console.Error.WriteLine(ex);
            Environment.ExitCode=1;
        }
    }
}
