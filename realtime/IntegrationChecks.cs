using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Dtm.Editing;
using Dtm.MidiDomain;

static class IntegrationChecks {
    static void Check(bool ok,string message) {
        if(!ok) throw new Exception(message);
    }
    static Mix Signal() {
        var data=new byte[960];
        for(int i=0;i<480;i++) BitConverter.TryWriteBytes(data.AsSpan(i*2),(short)(1000+i));
        return new Mix{new Track{Name="fixture.wav",Channels=1,Audio=data}};
    }
    static void Invalid(Action action) {
        try { action(); } catch(InvalidDataException) { return; }
        throw new Exception("accepted invalid reference");
    }
    public static void Run() {
        var boundary=Signal();
        var edge=new ProjectModel(boundary);
        edge.Audio.Move("C1","T1",Mix.Limit/2-480);
        boundary.Plan=edge.Compile();
        Check(boundary.Frames==Mix.Limit/2,"inclusive limit");
        new Blocks(boundary,boundary.Frames-1).Read(new float[2]);
        edge.Audio.Move("C1","T1",Mix.Limit/2-479);
        boundary.Plan=edge.Compile();
        Invalid(()=>new Blocks(boundary,0));
        Invalid(()=>{ _=boundary.Frames; });
        var source=Signal();
        var project=new ProjectModel(source,new TempoMap(480,48000,
            new[]{new TempoPoint(0,500000),new TempoPoint(480,1000000)}));
        project.Notes.Add(new Note(60,80,240,480));
        var timeline=project.Audio;
        timeline.Trim("C1",20,30);
        timeline.Move("C1","T1",5);
        timeline.SetGain("C1",.5);
        timeline.SetFades("C1",2,2);
        timeline.Add(new Clip("B","T1","S1",480,12,100,7));
        var plan=project.Compile();
        Check(plan.Events[0].Start==12000 && plan.Events[0].End==48000,"tempo boundary");
        Check(plan.Frames==48480,"release length");
        project.Notes.Clear();
        plan=project.Compile();
        source.Plan=plan;
        timeline.Move("B","T1",3000000000L);
        Check(project.Compile().Frames==3000000007L && plan.Frames==19,"64-bit and frozen timeline");
        Array.Clear(source[0].Audio);
        var samples=new float[42];
        new Blocks(source,0).Read(samples);
        using var stream=new MemoryStream();
        using var w=new BinaryWriter(stream);
        source.Render(w,0);
        Check(stream.Length==44+19*4,"output duration");
        for(int i=0;i<21;i++) {
            double expected=0;
            if(i>=5 && i<15) expected=(1015+i)*.5*Math.Min(1,Math.Min(i-5,14-i)/2.0);
            if(i>=12 && i<19) expected+=1100+i-12;
            for(int ch=0;ch<2;ch++) {
                int k=i*2+ch;
                Check(Math.Abs(samples[k]*32768-expected)<.001,"clip reference");
                if(i<19) Check(BitConverter.ToInt16(stream.GetBuffer(),44+2*k)==Math.Round(expected),"clip PCM");
            }
        }
        timeline.Add(new Clip("bad","T1","missing",10,0,0,10));
        Invalid(()=>project.Compile());
        timeline.Undo();
        timeline.Move("B","bad",0);
        Invalid(()=>project.Compile());
        var tiny=new ProjectModel(Signal(),new TempoMap(32767,48000,new[]{new TempoPoint(0,1)}));
        tiny.Notes.Add(new Note(60,80,0,1));
        Check(tiny.Compile().Events[0].End==1,"one-frame minimum");
        using(var player=new Player(()=>new NullDevice())) {
            using var editor=new Studio(player);
            editor.ResetMix(Signal(),null);
            editor.Jump(50); editor.Toggle(); editor.Jump(300);
            foreach(string command in new[]{"split","move","trim"}) editor.Edit(command);
            Check(player.Pending && editor.mix.Plan==null && player.Running,"pending seek edited old frame");
            editor.Toggle();
        }
        Waveforms();
        UI();
        Console.WriteLine("PASS integrated clip PCM, MIDI schedule, validation, UI and DTM1 guard");
    }


    // An independent slow peak implementation matching the former UI definition:
    // max of each individual region/channel, not peak of the mixed tracks.
    static void Waveforms() {
        static Source Fixture(int channels,int count,int seed) {
            var random=new Random(seed);
            var data=new byte[count*channels*2];
            for(int i=0;i<count*channels;i++) {
                short sample=i%4093==0 ? short.MinValue : (short)random.Next(short.MinValue,short.MaxValue+1);
                BitConverter.TryWriteBytes(data.AsSpan(i*2),sample);
            }
            return new Source(channels,System.Collections.Immutable.ImmutableArray.CreateRange(data));
        }
        static int[] Slow(Region[] regions,int length,int width) {
            var result=new int[width];
            foreach(var r in regions)
                for(long f=r.Clip.Start;f<r.Clip.End;f++) {
                    int x=(int)(f*width/length);
                    for(int ch=0;ch<r.Source.Channels;ch++) {
                        double value=Math.Abs((double)r.Source.Sample(r.Clip.Offset+f-r.Clip.Start,ch))*r.Clip.GainAt(f);
                        result[x]=Math.Max(result[x],(int)Math.Min(value,32768));
                    }
                }
            return result;
        }
        static int[] Fast(WaveformPeakCache cache,Region[] regions,int length,int width) {
            var result=new int[width];
            foreach(var r in regions) cache.Accumulate(r,length,result);
            return result;
        }
        // Odd source length exercises a partial final block; non-aligned placement and source
        // offsets exercise both edges, and -32768 checks the asymmetrical PCM16 endpoint.
        var cache=new WaveformPeakCache();
        foreach(int channels in new[]{1,2}) {
            const int frames=180017;
            var source=Fixture(channels,frames,channelSeed(channels));
            // A full-length source followed by a trimmed/moved/gained clip sharing the index.
            var full=new Region(new Clip("full","T1","S1",frames,0,0,frames),0,source);
            var clipped=new Region(new Clip("trim","T1","S1",frames,1703,337,frames-901).WithGain(.7),0,source);
            var saturated=new Region(new Clip("loud","T1","S1",frames,13,0,1500).WithGain(16),0,source);
            var silent=new Region(new Clip("mute","T1","S1",frames,121,500,700).WithGain(0),0,source);
            var fade=new Clip("fade","T1","S1",frames,200,1000,1800).WithFades(511,721);
            var faded=new Region(fade.Slice("faded",300,1700),0,source);
            foreach(int width in new[]{1,5,203,317}) {
                var regions=new[]{full,clipped,saturated,silent,faded};
                Check(Fast(cache,regions,frames+1803,width).SequenceEqual(Slow(regions,frames+1803,width)),
                      $"combined waveform ch={channels}, width={width}");
                foreach(var region in regions) {
                    var individual=new[]{region};
                    Check(Fast(cache,individual,frames+1803,width).SequenceEqual(Slow(individual,frames+1803,width)),
                          $"single waveform {region.Clip.Id}, ch={channels}, width={width}");
                }
            }
            var ordinary=new[]{full};
            var cold=Fast(cache,ordinary,frames,203);
            long scanned=cache.ScannedBlocks;
            Check(scanned>0,"peak cache used for long waveform");
            Check(Fast(cache,ordinary,frames,203).SequenceEqual(cold) && cache.ScannedBlocks==scanned,
                  "warm waveform must not rescan complete indexed blocks");
            var sparse=new Region(new Clip("sparse","T1","S1",frames,ProjectModel.PlaybackLimit-7,23,7),0,source);
            Check(Fast(cache,new[]{sparse},ProjectModel.PlaybackLimit,203).SequenceEqual(
                  Slow(new[]{sparse},ProjectModel.PlaybackLimit,203)),"sparse end of maximum timeline");
        }
        Check(cache.CachedSources==2 && cache.BuiltIndices==2 && cache.IndexBytes==2L*2*((180017+255)/256),
              "one bounded index per immutable source");
        var tiny=Fixture(1,3,99);
        var tinyRegion=new Region(new Clip("tiny","T1","S1",3,3,0,3),0,tiny);
        Check(Fast(cache,new[]{tinyRegion},6,203).SequenceEqual(Slow(new[]{tinyRegion},6,203)),
              "sparse pixels when no frame occupies most pixels");
        Check(cache.CachedSources==2,"short range must not allocate a block index");
        Console.WriteLine($"PASS waveform peak cache: exact mono/stereo, trims/moves/fades, sparse timeline, {cache.IndexBytes} index bytes, {cache.ScannedBlocks} full blocks");
        static int channelSeed(int c) => 123+c;
    }

    static void UI() {
        string dir=Directory.CreateTempSubdirectory().FullName;
        string file=Path.Combine(dir,"test.dtm"), wav=Path.Combine(dir,"mix.wav");
        try {
            Project.Save(file,Signal(),false,false);
            var original=File.ReadAllBytes(file);
            using var ui=new Studio();
            ui.OpenFile(file);
            string saved=Path.Combine(dir,"edit.dtm2");
            ui.PickProjectPath=()=>saved;
            ui.Show();
            Application.DoEvents();
            var panel=ui.Controls.OfType<FlowLayoutPanel>().Single(p=>p.Controls.OfType<Button>().Any(b=>b.Text=="位置で分割"));
            void Click(string label) {
                var b=panel.Controls.OfType<Button>().Single(x=>x.Text==label);
                Check(b.Visible && b.Bottom<=panel.Height && b.Right<=panel.Width,"button layout");
                b.PerformClick();
            }
            panel.Controls.OfType<ComboBox>().Single().Focus();
            Check(!ui.ClipKeys,"combo focus");
            var row=ui.Controls.OfType<FlowLayoutPanel>().Single(p=>p.AutoScroll).Controls[0];
            row.Controls.OfType<StudioMixerControl>().First().Focus();
            Check(!ui.ClipKeys,"numeric focus");
            var bar=ui.Controls.OfType<FlowLayoutPanel>().Single(p=>p.Controls.Cast<Control>().Any(b=>b.Text=="保存"));
            bool Enabled(string label)=>bar.Controls.Cast<Control>().Single(b=>b.Text==label).Enabled;
            ui.Jump(200); Click("位置で分割");
            Check(Enabled("保存") && !Enabled("＋ WAV") && Enabled("別名保存"),"arranged actions");
            Check(ui.mix.Plan.Regions.Length==2,"split");
            ui.Jump(250); Click("左をトリム");
            ui.Jump(300); Click("位置に移動");
            Check(ui.mix.Frames==530,"move");
            Click("元に戻す"); Check(ui.mix.Frames==480,"undo");
            Click("やり直す"); Check(ui.mix.Frames==530,"redo");
            bool blocked=false;
            try { Project.Save(file,ui.mix,false,true); }
            catch(InvalidOperationException) { blocked=true; }
            Check(blocked && original.SequenceEqual(File.ReadAllBytes(file)),"DTM1 changed");
            Project.Save(wav,ui.mix,true,false);
            var data=File.ReadAllBytes(wav);
            Check(BitConverter.ToInt16(data,44+4*299)==0 &&
                BitConverter.ToInt16(data,44+4*300)==1250,"edited export");
            bar.Controls.OfType<Button>().Single(b=>b.Text=="保存").PerformClick();
            Check(File.Exists(saved) && original.SequenceEqual(File.ReadAllBytes(file)),"migration save");
            for(int i=0;i<4;i++) Click("元に戻す");
            Check(Enabled("保存") && Enabled("＋ WAV"),"reset actions");
            Check(ui.mix.Plan==null && ui.mix.Frames==480,"undo baseline");
            ui.OpenFile(saved);
            Check(ui.mix.Frames==530 && ui.mix.Plan.Regions.Length==2,"UI reopen");
            using var stream=new MemoryStream();
            using var writer=new BinaryWriter(stream);
            ui.mix.Render(writer,0);
            Check(stream.ToArray().SequenceEqual(data),"reopened PCM");
            File.Delete(saved);
            ui.ResetMix(new Mix(),null); ui.Close();
        } finally { File.Delete(file); File.Delete(wav); Directory.Delete(dir); }
    }
}
