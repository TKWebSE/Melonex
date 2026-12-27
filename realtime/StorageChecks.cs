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
            model.Notes.Add(new Note(60,85,120,240,5));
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
            Broken(a=>a[4]=2);
            Broken(a=>a[8]^=1,false);
            Broken(a=>BitConverter.GetBytes(int.MaxValue).CopyTo(a,48));
            Broken(a=>BitConverter.GetBytes(long.MaxValue).CopyTo(a,a.Length-8));
            Broken(a=>BitConverter.GetBytes(double.NaN).CopyTo(a,a.Length-40));
            Broken(a=>a[a.AsSpan().IndexOf("素材.wav"u8)]=(byte)'/');
            Broken(a=>a[a.AsSpan().IndexOf(data)]^=1);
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
