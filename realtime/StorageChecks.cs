using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Dtm.MidiDomain;

static class StorageChecks {
    static void Check(bool ok) {
        if(!ok) throw new Exception("DTM2 storage invariant");
    }
    static void Reject(Action operation) {
        try { operation(); }
        catch(Exception e) when(e is IOException or InvalidDataException or ArgumentException) { return; }
        throw new Exception("Invalid DTM2 operation accepted");
    }
    static byte[] Render(Mix m) {
        using var s=new MemoryStream();
        using var w=new BinaryWriter(s);
        m.Render(w,0);
        return s.ToArray();
    }
    public static void Run() {
        var root=Directory.CreateTempSubdirectory();
        string file=Path.Combine(root.FullName,"制作.dtm2");
        string bad=Path.Combine(root.FullName,"broken.dtm2");
        try {
            var data=new byte[400];
            for(int i=0;i<100;i++) {
                BitConverter.TryWriteBytes(data.AsSpan(4*i),(short)2048);
                BitConverter.TryWriteBytes(data.AsSpan(4*i+2),(short)-1024);
            }
            var mix=new Mix{new Track{Name="素材.wav",Audio=data,Channels=2,Pan=-25,Gain=150,Solo=true}};
            var model=new ProjectModel(mix,new TempoMap(480,48000,
                new[]{new TempoPoint(0,500000),new TempoPoint(240,750000)}));
            model.ReplaceMidi(model.Tempo,new[]{new Note(60,85,120,240,5)});
            model.Audio.SetFades("C1",40,40);
            model.Audio.SetGain("C1",.75);
            model.Audio.Split("C1",30,"right");
            model.Audio.Trim("right",35,95);
            model.Audio.Move("right","T1",45);
            mix.Plan=model.Compile();
            var before=Render(mix);
            Dtm2.Save(file,mix,model,false);
            var original=File.ReadAllBytes(file);
            var loaded=Dtm2.Load(file);
            Check(Render(loaded.Mix).SequenceEqual(before));
            Check(loaded.Mix[0].Solo && loaded.Mix[0].Pan==-25 && loaded.Mix[0].Gain==150);
            var clip=loaded.Model.Audio["right"];
            Check(clip.EnvelopeStart==0 && clip.EnvelopeEnd==100 && clip.Offset==35 &&
                clip.Start==45 && clip.GainAt(45)==.75*35/40 && clip.GainAt(104)==.75*5/40);
            var n=loaded.Model.Compile().Events.Single();
            Check(loaded.Model.Tempo.Ppq==480 && n.Note.Channel==5 && n.Note.Velocity==85 &&
                n.Note.Pitch==60 && n.Start==6000 && n.End==21000);
            Check(!loaded.Model.Undo());
            Dtm2.Save(file,loaded.Mix,loaded.Model,true);
            Check(root.GetFiles("*.bak").Length==0);

            void Broken(Action<byte[]> damage,bool resign=true) {
                byte[] copy=(byte[])original.Clone();
                damage(copy);
                if(resign) SHA256.HashData(copy.AsSpan(40),copy.AsSpan(8,32));
                File.WriteAllBytes(bad,copy);
                Reject(()=>Dtm2.Load(bad));
            }
            Broken(a=>a[4]=4);
            Broken(a=>a[52]=3);
            Broken(a=>BitConverter.GetBytes(-1).CopyTo(a,56));
            Broken(a=>BitConverter.GetBytes(int.MaxValue).CopyTo(a,60));
            Broken(a=>a[8]^=1,false);
            Broken(a=>BitConverter.GetBytes(int.MaxValue).CopyTo(a,48));
            Broken(a=>BitConverter.GetBytes(long.MaxValue).CopyTo(a,a.Length-8));
            Broken(a=>BitConverter.GetBytes(double.NaN).CopyTo(a,a.AsSpan().IndexOf(BitConverter.GetBytes(.75))));
            Broken(a=>a[a.AsSpan().IndexOf("素材.wav"u8)]=(byte)'/');
            Broken(a=>a[a.AsSpan().IndexOf(data)]^=1);
            // Independently encode schema 1, including a valid digest, so a
            // rejected project cannot pass this test merely due to a bad hash.
            void Legacy(Note[] notes) {
                using var memory=new MemoryStream();
                using var w=new BinaryWriter(memory);
                w.Write(0x324d5444); w.Write(1); w.Write(new byte[32]);
                w.Write(48000); w.Write(960); w.Write(1); w.Write(0); w.Write(500000);
                w.Write(notes.Length);
                foreach(var note in notes) {
                    w.Write(note.Pitch); w.Write(note.Velocity); w.Write(note.StartTick);
                    w.Write(note.Length); w.Write(note.Channel);
                }
                w.Write(0); w.Write(0);
                var bytes=memory.ToArray();
                SHA256.HashData(bytes.AsSpan(40),bytes.AsSpan(8,32));
                File.WriteAllBytes(bad,bytes);
            }
            var single=new Note(69,90,0,100);
            Legacy(new[]{single});
            var legacy=Dtm2.Load(bad);
            Check(legacy.Model.Meter.Numerator==4 && legacy.Model.Meter.Denominator==4 &&
                legacy.Model.SkippedMetaEvents==0 && legacy.Mix.Plan.Events.Length==1);
            using(var editor=new Studio()) {
                editor.OpenFile(file);
                editor.Jump(10); editor.Edit("split");
                var current=editor.mix.Plan;
                foreach(var invalid in new[]{new[]{single,single},Enumerable.Range(0,65)
                    .Select(i=>new Note(69,90,i/16,1,i%16)).ToArray()}) {
                    Legacy(invalid);
                    var prior=File.ReadAllBytes(bad);
                    Reject(()=>editor.OpenFile(bad));
                    Check(ReferenceEquals(current,editor.mix.Plan) && File.ReadAllBytes(bad).SequenceEqual(prior));
                    var empty=new Mix();
                    var rejected=new ProjectModel(empty);
                    Reject(()=>rejected.ReplaceMidi(rejected.Tempo,invalid));
                    Check(rejected.Notes.Count==0);
                    Check(File.ReadAllBytes(file).SequenceEqual(original));
                }
            }
            File.WriteAllBytes(bad,original[..^1]);
            Reject(()=>Dtm2.Load(bad));
            using(var ui=new Studio()) {
                ui.OpenFile(file);
                var old=ui.mix;
                Reject(()=>ui.OpenFile(bad));
                Check(ReferenceEquals(old,ui.mix));
            }
            Reject(()=>Dtm2.Save(bad,mix,model,true));
            Check(File.ReadAllBytes(bad).SequenceEqual(original[..^1]));
            Reject(()=>Dtm2.Save(file,mix,model,false));
            mix[0].Name="../escape";
            Reject(()=>Dtm2.Save(file,mix,model,true));
            mix[0].Name="素材.wav";
            using(File.Open(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                Reject(()=>Dtm2.Save(file,mix,model,true));
            Check(File.ReadAllBytes(file).SequenceEqual(original) && root.GetFiles("*.tmp").Length==0);
            mix[0].Mute=true;
            Dtm2.Save(file,mix,model,true);
            Check(Dtm2.Load(file).Mix[0].Mute &&
                File.ReadAllBytes(root.GetFiles("*.bak").Single().FullName).SequenceEqual(original));
            Console.WriteLine("PASS DTM2 fades, MIDI, bounds, hashes, failures and backup");
        } finally {
            foreach(var f in root.GetFiles()) f.Delete();
            root.Delete();
        }
    }
}
