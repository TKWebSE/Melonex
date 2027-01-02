using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Dtm.MidiDomain;

static class V3Checks {
    static void Check(bool condition,string name) {
        if(!condition) throw new Exception("DTM2 v3: "+name);
    }
    static void Reject(Action operation) {
        try { operation(); }
        catch(Exception e) when(e is InvalidDataException or IOException or ArgumentException) { return; }
        throw new Exception("Invalid v3 operation accepted");
    }
    static byte[] Render(Mix m) {
        using var output=new MemoryStream();
        using var w=new BinaryWriter(output);
        m.Render(w,0);
        return output.ToArray();
    }
    static byte[] Signed(byte[] bytes) {
        SHA256.HashData(bytes.AsSpan(40),bytes.AsSpan(8,32));
        return bytes;
    }
    // Independent encoder, including plain mono PCM, one clip and two tempos.
    static byte[] Legacy(int version,Note[] notes) {
        using var stream=new MemoryStream();
        using var w=new BinaryWriter(stream);
        void Text(string s) { var data=Encoding.UTF8.GetBytes(s); w.Write(data.Length); w.Write(data); }
        w.Write(0x324d5444); w.Write(version); w.Write(new byte[32]);
        w.Write(48000); w.Write(480);
        if(version==2) { w.Write(6); w.Write(8); w.Write(3); }
        w.Write(2); w.Write(0); w.Write(500000); w.Write(240); w.Write(750000);
        w.Write(notes.Length);
        foreach(var n in notes) {
            w.Write(n.Pitch); w.Write(n.Velocity); w.Write(n.StartTick); w.Write(n.Length); w.Write(n.Channel);
        }
        byte[] pcm={1,2,3,4,5,6,7,8};
        w.Write(1); Text("T1"); Text("test.wav"); w.Write(100); w.Write(0); w.Write(0);
        Text("S1"); w.Write(1); w.Write(4L); w.Write(8); w.Write(SHA256.HashData(pcm)); w.Write(pcm);
        w.Write(1); Text("C1"); Text("T1"); Text("S1");
        w.Write(4L); w.Write(0L); w.Write(0L); w.Write(4L);
        w.Write(1.0); w.Write(0L); w.Write(0L); w.Write(0L); w.Write(4L);
        return Signed(stream.ToArray());
    }
    static void Migrate(string dir) {
        var mixed=new[]{new Note(60,90,120,240,9),new Note(60,80,120,240,2),new Note(60,64,2160,1,9)};
        foreach(int version in new[]{1,2})
        foreach(var notes in new[]{Array.Empty<Note>(),mixed[..1],mixed}) {
            string path=Path.Combine(dir,$"legacy-{version}-{notes.Length}.dtm2"), dest=path+".dtm2";
            var bytes=Legacy(version,notes);
            File.WriteAllBytes(path,bytes);
            var (mix,model)=Dtm2.Load(path);
            var data=model.Midi;
            int channels=notes.Select(n=>n.Channel).Distinct().Count();
            Check(model.NeedsNewFile && data.Tracks.Length==channels && data.Clips.Length==channels &&
                data.Clips.All(c=>c.Start==0 && c.Length==(version==1 ? 1920 : 1440)*(notes.Length==3 ? 2 : 1)),
                "migration coverage");
            if(channels==1) Check(data.Tracks[0].Name=="MIDI 1" && data.Tracks[0].Channel==9,"channel 10");
            Check(model.Meter.Numerator==(version==1?4:6) && model.Meter.Denominator==(version==1?4:8) &&
                model.SkippedMetaEvents==(version==1?0:3),"meter/meta");
            var plan=model.Compile();
            // Expected timing calculated directly from 50 then 75 frames per tick.
            long Frame(int t)=>Math.Min(t,240)*50L+Math.Max(t-240,0)*75L;
            var events=notes.Select((n,i)=>new ScheduledNote(i,n,Frame(n.StartTick),Frame(n.EndTick))).ToImmutableArray();
            var expected=new Mix {Plan=plan with {Events=events,Frames=events.Length==0?4:events[^1].End+480}};
            expected.AddRange(mix);
            Check(model.Notes.Count==notes.Length && model.Notes.Zip(notes).All(p=>
                p.First.Channel==p.Second.Channel && p.First.Pitch==p.Second.Pitch &&
                p.First.StartTick==p.Second.StartTick && p.First.Length==p.Second.Length &&
                p.First.Velocity==p.Second.Velocity),"flat note identity");
            var before=Render(expected);
            Check(before.SequenceEqual(Render(mix)),"legacy PCM");
            Reject(()=>Dtm2.Save(path,mix,model,true));
            Reject(()=>Dtm2.Save(path,mix,model,false));
            using(var ui=new Studio()) {
                ui.OpenFile(path);
                ui.PickProjectPath=()=>path;
                Reject(()=>ui.Save(false,false));
                ui.PickProjectPath=()=>dest;
                Check(ui.Save(false,false),"Save As");
            }
            var loaded=Dtm2.Load(dest);
            Check(!loaded.Model.NeedsNewFile && loaded.Model.Midi.Rows.SequenceEqual(data.Rows) &&
                  loaded.Model.Midi.Tracks.SequenceEqual(data.Tracks) &&
                  loaded.Model.Midi.Clips.SequenceEqual(data.Clips) &&
                  loaded.Model.Tempo.GetPoints().Length==2 && before.SequenceEqual(Render(loaded.Mix)),"v3 reopen");
            Reject(()=>Dtm2.Save(dest,mix,model,true));
            Reject(()=>Dtm2.Save(path,loaded.Mix,loaded.Model,true));
            Check(bytes.SequenceEqual(File.ReadAllBytes(path)),"immutable legacy");
            Reject(()=>model.ChangeBpm(100));
        }
        Console.WriteLine("PASS v1/v2 mixed channels, channel 10, empty, PCM, Save As and originals");
    }
    static void IdentityAndBounds(string dir) {
        var mix=new Mix();
        var project=new ProjectModel(mix);
        var tables=MidiTables.Empty.AddTrack("A").AddTrack("B")
            .AddClip(1,20,500).AddClip(2,20,500).AddNote(1,10,30,0,1).AddNote(2,10,30,127,127);
        tables=tables with {Tracks=tables.Tracks.SetItem(1,new MidiTrackRow(2,"B",1,132,true,true))};
        project.ApplyMidi(tables);
        Check(project.Compile().Events[1].TrackId==2 && project.Compile().Events[1].NoteId==2 &&
            project.Notes[1].Channel==1 && project.Notes[1].StartTick==30,"relative ticks");
        void Invalid(MidiTables bad) {
            var old=project.Midi;
            Reject(()=>project.ApplyMidi(bad));
            Check(ReferenceEquals(old,project.Midi),"atomic candidate");
        }
        var n=tables.Rows[0];
        foreach(var row in new[]{n with {Pitch=-1},n with {Pitch=128},n with {Velocity=0},
                n with {Velocity=128},n with {ClipId=0},n with {Offset=-1},n with {Length=0},
                n with {Offset=471},n with {Id=2},n with {Id=0}})
            Invalid(tables with {Rows=tables.Rows.SetItem(0,row)});
        Invalid(tables with {Next=new MidiIds(2,3,3)});
        Invalid(tables with {Clips=tables.Clips.SetItem(0,new(1,3,0,20))});
        Invalid(tables with {Tracks=tables.Tracks.SetItem(0,new(1,"A",1))});
        Invalid(tables.AddNote(1,11,1,0,100));

        string file=Path.Combine(dir,"ids.dtm2"),bad=Path.Combine(dir,"malformed.dtm2");
        Dtm2.Save(file,mix,project,false);
        var restored=Dtm2.Load(file).Model.Midi;
        Check(restored.Tracks.SequenceEqual(tables.Tracks) && restored.Rows.SequenceEqual(tables.Rows) &&
              restored.Clips.SequenceEqual(tables.Clips) && restored.Next==tables.Next,"stable IDs and settings");
        var original=File.ReadAllBytes(file);
        Check(BitConverter.ToInt32(original,4)==3 && BitConverter.ToInt32(original,72)==0,"v3 empty legacy notes");
        // 40-byte header, fixed metadata, one tempo, three zero counts; one-byte names.
        void Damage(int index,int value) {
            var copy=(byte[])original.Clone();
            BitConverter.GetBytes(value).CopyTo(copy,index);
            File.WriteAllBytes(bad,Signed(copy));
            Reject(()=>Dtm2.Load(bad));
        }
        Damage(72,1); // nonzero legacy notes
        foreach(int offset in new[]{84,88,92}) Damage(offset,2);
        Damage(96,17);
        Damage(121,1); // duplicate track ID
        Damage(130,0); // duplicate channel
        Damage(142,65537);
        Damage(150,9); // dangling clip track
        Damage(166,1); // duplicate clip ID
        Damage(186,65537);
        Damage(194,99); // dangling note clip
        Damage(198,-1);
        Damage(202,0);
        Damage(206,128);
        Damage(210,0);
        Damage(214,1); // duplicate note ID
        var clash=(byte[])original.Clone();
        BitConverter.GetBytes(1).CopyTo(clash,218); // second note references first clip
        BitConverter.GetBytes(0).CopyTo(clash,230); // same pitch, channel and interval
        File.WriteAllBytes(bad,Signed(clash));
        using(var ui=new Studio()) {
            ui.OpenFile(file);
            var prior=ui.mix;
            Reject(()=>ui.OpenFile(bad));
            Check(ReferenceEquals(prior,ui.mix),"failed v3 open preserved active project");
        }
        File.WriteAllBytes(bad,Signed(original[..^1]));
        Reject(()=>Dtm2.Load(bad));
        File.WriteAllBytes(bad,Signed([..original,0]));
        Reject(()=>Dtm2.Load(bad));

        // Restore and branch from snapshots without rewinding IDs.
        project.ApplyMidi(MidiTables.Empty);
        project.ApplyMidi(tables);
        Check(project.Midi.Rows.SequenceEqual(tables.Rows),"undo identity");
        project.ApplyMidi(MidiTables.Empty);
        Dtm2.Save(file,mix,project,true);
        var empty=Dtm2.Load(file).Model.Midi;
        var added=empty.AddTrack("C").AddClip(3,0,10).AddNote(3,0,1,60,100);
        Check(added.Tracks.Single().Id==3 && added.Clips.Single().Id==3 &&
            added.Rows.Single().Id==3 && added.Tracks[0].Channel==0,"deleted high water");
        project.ApplyMidi(added);
        var rebuilt=new ProjectModel(new Mix());
        rebuilt.CopyMidiFrom(project);
        Check(rebuilt.Midi.Rows.Single().Id==3,"audio rebuild");
        Console.WriteLine("PASS v3 authoritative tables, malformed payloads, settings and ID high water");
    }

    static void TimingAndAdmission() {
        var mix=new Mix{new Track{Name="mono.wav",Channels=1,Audio=new byte[400]}};
        var m=new ProjectModel(mix);
        m.Audio.Trim("C1",20,180);
        m.Audio.Move("C1","T1",1000);
        m.ReplaceMidi(m.Tempo,new[]{new Note(60,99,960,480,9)});
        var original=m.Compile();
        m.ChangeBpm(60);
        var slower=m.Compile();
        Check(original.Events[0].Start==24000 && slower.Events[0].Start==48000 &&
            slower.Frames==72480 && slower.Regions[0].Clip.Start==1000 &&
            slower.Regions[0].Clip.Offset==20 && slower.Regions[0].Clip.Length==160,"fixed audio");
        var map=new TempoMap(480,48000,new[]{new TempoPoint(0,500000),new TempoPoint(240,750000)});
        foreach(int tick in new[]{0,1,239,240,241,10000}) Check(map.FrameToTick(map.TickToFrame(tick))==tick,"tempo inverse");
        Check(map.FrameToTick(25)==1,"frame midpoint");
        var half=new TempoMap(960,48000,new[]{new TempoPoint(0,500010)});
        Check(half.TickToFrame(1000)==25001,"tick midpoint");
        var subframe=new TempoMap(960,48000,new[]{new TempoPoint(0,10000)});
        Check(subframe.TickToFrame(1)==subframe.TickToFrame(2),"rounded tie");
        Reject(()=>m.ReplaceMidi(subframe,new[]{new Note(60,80,0,2),new Note(60,80,1,3)}));
        Check(ReferenceEquals(slower.Tempo,m.Tempo),"reject hidden overlap");
        var notes=Enumerable.Range(0,64).Select(i=>new Note(60+i/16,90,0,240,i%16)).ToArray();
        m.ReplaceMidi(m.Tempo,notes);
        Check(m.Midi.Tracks.Length==16 && m.Compile().Events.Length==64,"16 channels and 64 voices");
        var before=m.Midi;
        Reject(()=>before.AddTrack("overflow"));
        Reject(()=>m.ApplyMidi(before.AddNote(1,0,1,65,100)));
        Reject(()=>m.ApplyMidi(before.AddNote(1,240,1,60,100))); // release still occupies voice
        Check(ReferenceEquals(before,m.Midi),"unchanged on overflow");
        m.ReplaceMidi(m.Tempo,new[]{new Note(60,1,0,1,9),new Note(60,1,1,1,9)});
        Check(m.Midi.AddTrack("new").Tracks[^1].Channel==0,"unused channel");
        var ok=m.Midi;
        Reject(()=>m.ChangeBpm(60000000));
        Check(ReferenceEquals(ok,m.Midi) && m.Tempo.TickToFrame(960)==48000,"tempo rollback");
        Console.WriteLine("PASS audio frames, ticks and rounding, tempo rollback, overlap and 64/65 voices");
    }

    public static void Run() {
        var folder=Directory.CreateTempSubdirectory("dtm-v3-");
        try {
            Migrate(folder.FullName);
            IdentityAndBounds(folder.FullName);
            TimingAndAdmission();
        } finally {
            foreach(var f in folder.GetFiles()) f.Delete();
            folder.Delete();
        }
    }
}
