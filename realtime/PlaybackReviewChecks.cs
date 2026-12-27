using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Dtm.MidiDomain;

// Regressions for the low-severity review findings on playback and model reuse.
// No device and no window: numeric fixtures only.
static class PlaybackReviewChecks {
    static void Check(bool ok,string what) {
        if(!ok) throw new Exception("Review: "+what);
    }
    public static void Run() {
        DroppedVoice();
        CompileReuse();
        SharedAudio();
    }

    static Mix Prepare(params Note[] notes) {
        var mix=new Mix();
        var model=new ProjectModel(mix);
        model.Notes.AddRange(notes);
        mix.Plan=model.Compile();
        return mix;
    }

    // Occupy the real synth so that NoteOn itself refuses the scheduled note.
    static void DroppedVoice() {
        var mix=Prepare(new Note(69,127,12,96,3),new Note(72,127,200,96,3));
        var buffer=new float[512];
        void Until(Blocks b,ref int frame,int end) {
            for(;frame<end;frame+=256) b.Read(buffer);
        }

        var full=new Blocks(mix,0);
        for(int i=0;i<64;i++) Check(full.Midi.Synth.NoteOn(i,1,0),"occupy voices");
        int at=0;
        long allocated=GC.GetAllocatedBytesForCurrentThread();
        Until(full,ref at,3072); // passes both the start and the release of the lost note
        allocated=GC.GetAllocatedBytesForCurrentThread()-allocated;
        Check(full.DroppedVoices==1 && full.ActiveVoices==64,"one lost voice, counted once");
        Check(allocated==0,"dropping a voice allocated on the render thread");
        full.Midi.Synth.AllNotesOff();
        Until(full,ref at,5376);
        Check(full.ActiveVoices==1 && buffer.Any(x=>x!=0) && full.DroppedVoices==1,"next note still plays");

        // The same key is already sounding: the lost note's release must not end that voice.
        var held=new Blocks(mix,0);
        held.Midi.Synth.NoteOn(69,127,3);
        at=0;
        Until(held,ref at,3072);
        Check(held.DroppedVoices==1 && held.ActiveVoices==1,"release of a lost note ended another voice");
        held.Seek(600); held.Read(buffer);
        Check(held.ActiveVoices==1 && held.DroppedVoices==1,"seek restores the note");
        at=856;
        Until(held,ref at,3400);
        Check(held.ActiveVoices==0 && held.DroppedVoices==1,"release after seek");

        var unmatched=new Blocks(mix,0);
        at=0;
        Until(unmatched,ref at,512);
        unmatched.Midi.Synth.Reset(unmatched.Midi.Synth.Position);
        Until(unmatched,ref at,5376);
        Check(unmatched.DroppedVoices==1 && unmatched.ActiveVoices==1,"unmatched release");

        // The player reports the loss, and an export fails instead of being silently incomplete.
        var device=new NullDevice();
        using(var player=new Player(()=>device)) {
            player.Start(mix,0);
            Check(player.Status=="Null","clean status");
            device.Source.Midi.Synth.NoteOn(69,127,3);
            device.Source.Read(new float[1024]);
            Check(player.Running && player.DroppedVoices==1 && player.Status.Contains("MIDI 1 音"),"visible count");
        }
        var export=new Blocks(mix,0);
        export.Midi.Synth.NoteOn(69,127,3);
        bool refused=false;
        try { export.WritePcm(new BinaryWriter(new MemoryStream()),mix.Frames); }
        catch(InvalidOperationException e) { refused=e.Message.Contains("書き出しを中止"); }
        Check(refused,"incomplete export accepted");
        Console.WriteLine("PASS lost MIDI voice: playback continues, counted once, no allocation, export refused");
    }

    static Track Noise(int channels,int frames,int seed) {
        var data=new byte[frames*channels*2];
        new Random(seed).NextBytes(data);
        return new Track{Name=seed+".wav",Channels=channels,Audio=data};
    }

    static void CompileReuse() {
        var mix=new Mix{Noise(1,4800,5)};
        var model=new ProjectModel(mix);
        var notes=Enumerable.Range(0,20000).Select(i=>new Note(i%128,90,i*30,20,i%16)).ToArray();
        model.Notes.AddRange(notes);
        long start=Stopwatch.GetTimestamp();
        var plan=model.Compile();
        double cold=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Check(ReferenceEquals(plan,model.PlanForMix()) && model.Frames==plan.Frames && model.Compilations==1,"reuse");
        start=Stopwatch.GetTimestamp();
        for(int i=0;i<100;i++) _=model.Frames;
        double warm=Stopwatch.GetElapsedTime(start).TotalMilliseconds/100;
        void Changed(Action edit,string what) {
            var before=model.Compile();
            edit();
            var after=model.Compile();
            Check(!ReferenceEquals(before,after),"stale plan after "+what);
            Check(after.Events.Length==model.Notes.Count && after.Regions.Length==model.Audio.Clips.Count() &&
                after.Regions.Select(r=>r.Clip).ToHashSet().SetEquals(model.Audio.Clips),"plan content after "+what);
        }
        Changed(()=>model.Notes.RemoveAt(3),"note removal");
        Changed(()=>model.Notes[7]=new Note(1,1,5,5),"note replacement");
        Changed(()=>model.Audio.Split("C1",100,"X"),"split");
        Changed(()=>model.Audio.Move("X","T1",9000),"move");
        Changed(()=>model.Undo(),"undo");
        Changed(()=>model.Audio.Redo(),"redo");
        long at120=model.Frames;
        Changed(()=>model.ReplaceMidi(new TempoMap(960,48000,new[]{TempoPoint.FromBpm(0,60)}),model.Notes.ToArray()),"tempo");
        Check(model.Frames>at120*3/2,"tempo applied");
        var good=model.Compile();
        model.Notes.Add(null);
        bool refused=false;
        try { model.Compile(); } catch(InvalidDataException) { refused=true; }
        model.Notes.RemoveAt(model.Notes.Count-1);
        Check(refused && ReferenceEquals(good,model.Compile()),"invalid edit must not be cached");
        Console.WriteLine($"PASS compiled plan reuse: 20000 notes, build {cold:F2} ms, reuse {warm:F3} ms");
    }

    static void SharedAudio() {
        var mix=new Mix();
        for(int i=0;i<4;i++) mix.Add(Noise(2,2*1024*1024,10+i)); // 32 MiB
        var old=new ProjectModel(mix);
        var cache=new WaveformPeakCache();
        int[] Peaks(ProjectModel model) {
            var peaks=new int[203];
            foreach(var r in model.Compile().Regions) cache.Accumulate(r,(int)r.Clip.End,peaks);
            return peaks;
        }
        var first=Peaks(old);
        long scanned=cache.ScannedBlocks;
        var next=new Mix();
        next.AddRange(mix);
        next.Add(Noise(1,4096,20));

        (ProjectModel,long,double) Measure(ProjectModel previous) {
            long bytes=GC.GetAllocatedBytesForCurrentThread(),start=Stopwatch.GetTimestamp();
            var model=new ProjectModel(next,previous:previous);
            double time=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            return (model,GC.GetAllocatedBytesForCurrentThread()-bytes,time);
        }
        var (_,copied,slow)=Measure(null);
        var (model,shared,fast)=Measure(old);
        for(int i=0;i<4;i++) Check(model.Asset(i)==old.Asset(i),"unchanged audio was copied");
        Check(shared<1024*1024 && copied>32*1024*1024,"allocation");
        cache.Retain(model.Sources);
        var second=new int[203];
        foreach(var r in model.Compile().Regions.Where(r=>r.Track<4)) cache.Accumulate(r,(int)r.Clip.End,second);
        Check(first.SequenceEqual(second) && cache.ScannedBlocks==scanned && cache.CachedSources==4,"waveform index was rebuilt");

        // Frozen audio stays frozen, and an array edited in place is not mistaken for the old one.
        byte before=old.Asset(0).Data[0];
        mix[0].Audio[0]^=1;
        var edited=new ProjectModel(next,previous:old);
        Check(old.Asset(0).Data[0]==before && model.Asset(0).Data[0]==before &&
            edited.Asset(0).Data[0]==(byte)(before^1) && edited.Asset(1)==old.Asset(1),"immutability");
        cache.Retain(new[]{edited.Asset(1)});
        Check(cache.CachedSources==1,"unused index released");
        Console.WriteLine($"PASS shared audio after append: 32 MiB, {copied/1048576.0:F1} -> {shared/1048576.0:F2} MiB allocated, {slow:F1} -> {fast:F1} ms");
    }
}
