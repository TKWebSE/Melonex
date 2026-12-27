using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Windows.Forms;
using NAudio.Wave;
using RecordingApp;

static class CaptureChecks {
    static void Check(bool ok,string name) {
        if(!ok) throw new Exception("Recording: "+name);
    }
    static void Reject(Action action,string message) {
        try { action(); }
        catch(IOException e) when(e.Message.Contains(message)) { return; }
        throw new Exception("Expected failure: "+message);
    }
    // Synchronous launch failure is not a successful WASAPI launch. A stopped
    // event is not expected, while successful launch still requires it.
    static void StartFailuresAndCapacity(string dir,byte[] pcm) {
        var failed=new CaptureStartFence();
        Reject(()=>failed.Start(()=>throw new IOException("mock launch denied")),"mock launch denied");
        bool stopRequested=false;
        var never=new TaskCompletionSource();
        failed.Stop(()=>stopRequested=true,never.Task,20);
        Check(!stopRequested,"no stop notification after failed synchronous launch");
        var active=new CaptureStartFence();
        active.Start(()=>{});
        var ended=new TaskCompletionSource();
        active.Stop(()=>{stopRequested=true;ended.TrySetResult();},ended.Task,20);
        Check(stopRequested,"successful launch needs stop request and notification");
        var unknown=new CaptureStartFence();
        unknown.Start(()=>{});
        bool timeout=false;
        try { unknown.Stop(()=>{},never.Task,20); }
        catch(TimeoutException) { timeout=true; }
        Check(timeout,"launched capture without completion must still fail");

        var guard=new CaptureGuard();
        var denied=new MockCapture{OnStart=()=>throw new IOException("mock launch denied")};
        Reject(()=>new Session(denied,dir,2,0,100,guard:guard),"mock launch denied");
        Check(denied.Disposed && !guard.Blocked,"failed start with proven cleanup permits another attempt");
        var retry=new MockCapture();
        var session=new Session(retry,dir,2,0,100,guard:guard);
        Check(session.BufferCapacity==Session.DefaultCapacity && session.BufferCapacity==262144,"production ring size");
        retry.Feed(pcm[..4]);
        Check(session.Finish().Track.Audio.SequenceEqual(pcm[..4]) && !guard.Blocked,
            "successful fresh attempt after synchronous failure");

        var unclear=new CaptureGuard();
        var uncertain=new MockCapture{
            OnStart=()=>throw new IOException("failed start"),
            OnDispose=()=>throw new IOException("failed cleanup")
        };
        Reject(()=>new Session(uncertain,dir,2,0,100,guard:unclear),"入力停止未確認");
        Check(unclear.Blocked && !uncertain.Disposed,"uncertain cleanup remains quarantined");
        // Refused before it was started, but already opened by the caller: release it.
        bool started=false;
        var refused=new MockCapture{OnStart=()=>started=true};
        int files=Directory.GetFiles(dir).Length;
        Reject(()=>new Session(refused,dir,2,0,100,guard:unclear),"入力停止未確認");
        Check(refused.Disposed && !started && Directory.GetFiles(dir).Length==files,"refused input released");
        Check(unclear.Blocked && !uncertain.Disposed,"refusal must not touch the isolated input");
        var stuck=new MockCapture{OnDispose=()=>throw new IOException("failed cleanup")};
        Reject(()=>new Session(stuck,dir,2,0,100,guard:unclear),"入力停止未確認");
        Check(unclear.Blocked && unclear.Isolated==2,"both uncertain inputs stay rooted");
        Console.WriteLine("PASS synchronous launch fence, retry only after proven cleanup, 262144-frame input buffer");
    }

    static void NoteOrientedMidiPolicy() {
        // Both format 0 and 1 must reject unsupported channel/system events.
        // A note-only approximation could misrepresent the original instrument,
        // pedal or expression and therefore is not generated silently.
        foreach(int format in new[]{0,1}) {
            foreach(byte[] channelEvent in new byte[][]{
                new byte[]{0,0xb0,64,127}, // CC sustain
                new byte[]{0,0xc0,1},      // program change
                new byte[]{0,0xe0,0,64},   // pitch bend
                new byte[]{0,0xa0,60,30},  // poly pressure
                new byte[]{0,0xd0,30},     // channel pressure
                new byte[]{0,0xf0,0}       // SysEx
            }) {
                byte[] track=[..channelEvent,0,0xff,0x2f,0];
                byte[] smf=[77,84,104,100,0,0,0,6,0,(byte)format,0,1,1,224,
                    77,84,114,107,0,0,0,(byte)track.Length,..track];
                bool refused=false;
                try { Studio.ReadNoteOrientedMidi(smf); }
                catch(InvalidOperationException ex) {
                    refused=ex.Message.Contains("ノート主体") &&
                        ex.Message.Contains("既存の編集データは変更していません") &&
                        ex.InnerException is InvalidDataException;
                }
                Check(refused,"clear note-oriented MIDI rejection for format "+format+" event "+channelEvent[1]);
            }
        }
        Console.WriteLine("PASS SMF 0/1 strict note-oriented policy: 12 unsupported events rejected with explanation");
    }

    static void StopFailures(string dir,byte[] pcm) {
        foreach(string mode in new[]{"missing","stop","dispose","hung"}) {
            var guard=new CaptureGuard();
            var mock=new MockCapture();
            var signal=new TaskCompletionSource();
            using var running=new ManualResetEventSlim();
            using var release=new ManualResetEventSlim();
            Task producer=null;
            void Race() {
                producer=Task.Factory.StartNew(()=>{
                    while(!release.IsSet) {
                        mock.Feed(pcm[..4]);
                        running.Set();
                        Thread.Sleep(1);
                    }
                },TaskCreationOptions.LongRunning);
                Check(running.Wait(1000),"producer active");
                throw new IOException(mode);
            }
            mock.OnStop=()=>{
                if(mode=="missing") WindowsInput.RequireNotification(signal.Task,40);
                if(mode=="hung") signal.Task.Wait(5000);
                if(mode=="stop") Race();
            };
            mock.OnDispose=()=>{
                if(mode=="dispose") Race();
                if(mode=="stop") throw new IOException("must not dispose");
            };
            var s=new Session(mock,dir,2,0,50000,guard:guard,timeout:mode=="hung"?100:2000);
            mock.Feed(pcm);
            try {
                var elapsed=System.Diagnostics.Stopwatch.StartNew();
                Reject(()=>s.Finish(),"入力停止未確認");
                Check(elapsed.ElapsedMilliseconds<3000 && guard.Blocked && !mock.Disposed,"bounded isolation "+mode);
                long frames=s.Frames;
                mock.Feed(pcm);
                Check(s.Frames==frames && !File.Exists(s.PathName),"late input rejected");
                Reject(()=>new Session(new MockCapture(),dir,2,0,1,guard:guard),"入力停止未確認");
            } finally {
                release.Set();
                producer?.Wait();
                signal.TrySetResult();
            }
            if(mode=="hung") Check(SpinWait.SpinUntil(()=>mock.Disposed,2000),"late stop cleanup");
        }
        var gate=new CaptureGuard();
        var input=new MockCapture { OnStop=()=>throw new IOException("stop") };
        var mix=new Mix();
        var model=new ProjectModel(mix);
        using var dialog=new InputDialog(mix,model,0,input,dir,gate);
        dialog.Show();
        dialog.Devices.SelectedIndex=0;
        dialog.Arm.Checked=true;
        dialog.StartButton.PerformClick();
        void Pump(Func<bool> ready) {
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            while(!ready() && elapsed.ElapsedMilliseconds<5000) {
                Application.DoEvents();
                Thread.Sleep(5);
            }
            Check(ready(),"GUI stop timeout");
        }
        Pump(()=>dialog.StopButton.Enabled);
        input.Feed(pcm);
        dialog.StopButton.PerformClick();
        Pump(()=>dialog.status.Text.Contains("入力停止未確認"));
        Check(!dialog.Arm.Enabled && !dialog.StartButton.Enabled && dialog.Audio==null,"blocked UI");
        dialog.Close();
        Check(!dialog.Visible,"safe exit");
        using var reopened=new InputDialog(mix,model,0,new MockCapture(),dir,gate);
        reopened.Show();
        Check(!reopened.Arm.Enabled && !reopened.StartButton.Enabled,"reopen isolation");
        reopened.Close();
        Console.WriteLine("PASS bounded stop, missing notification, live producer, late callbacks and UI quarantine");
    }
    // In-memory type 1, PPQ 480, conductor + two fixed-pitch channels.
    static void ImportMerged(Studio ui,string dir) {
        byte[] smf=[77,84,104,100,0,0,0,6,0,1,0,3,1,224,
            77,84,114,107,0,0,0,27,
            0,255,88,4,6,3,24,8, 0,255,81,3,7,161,32,
            129,112,255,81,3,11,113,176, 0,255,47,0,
            77,84,114,107,0,0,0,18,
            0,255,3,1,65, 0,144,69,40, 131,96,128,69,0, 0,255,47,0,
            77,84,114,107,0,0,0,18,
            0,255,3,1,66, 0,145,69,40, 131,96,129,69,0, 0,255,47,0];
        var parsed=Studio.ReadNoteOrientedMidi(smf);
        Check(parsed.GetNotes().Select(n=>n.TrackIndex).SequenceEqual(new[]{1,2}),"source tracks");
        string path=Path.Combine(dir,"fixture.mid");
        File.WriteAllBytes(path,smf);
        ui.PickMidiPath=()=>path;
        var import=ui.Controls.OfType<FlowLayoutPanel>().SelectMany(p=>p.Controls.OfType<Button>())
            .Single(b=>b.Text=="MIDI 読込");
        var previous=ui.mix.Plan;
        bool informed=false;
        ui.ConfirmMerge=message=>{
            informed=message.Contains("3 トラック") && message.Contains("6/8") && message.Contains("2 件");
            return false;
        };
        import.PerformClick();
        Check(informed && ReferenceEquals(previous,ui.mix.Plan),"declined merge preserves arrangement");
        ui.ConfirmMerge=_=>true;
        import.PerformClick();
        Check(ui.mix.Plan.Events.Length==2 && ui.mix.Frames==30480,"merged release");
    }

    static byte[] Render(Mix mix) {
        using var stream=new MemoryStream();
        using var writer=new BinaryWriter(stream);
        mix.Render(writer,0);
        return stream.ToArray();
    }

    public static void Run() {
        var folder=Directory.CreateTempSubdirectory("dtm-input-");
        try {
            string dir=folder.FullName;
            var pcm=new byte[4*5000];
            for(int i=0;i<5000;i++) {
                BitConverter.TryWriteBytes(pcm.AsSpan(i*4),(short)i);
                BitConverter.TryWriteBytes(pcm.AsSpan(i*4+2),(short)(-i-1));
            }
            Reject(()=>new Session(new MockCapture{Format=new WaveFormat(44100,16,2)},dir,2,0,10),"PCM16");
            foreach(string reason in new[]{"InputLost","Full","Io","Limit","Invalid","Empty"}) {
                var input=new MockCapture();
                var s=new Session(input,dir,2,1,reason=="Limit"?1:6000,reason=="Full"?2:65536);
                if(reason!="Empty") input.Feed(pcm[..4]);
                switch(reason) {
                    case "InputLost": input.Lose(); break;
                    case "Full": input.Feed(pcm); break;
                    case "Io": File.WriteAllText(s.PathName,"existing"); break;
                    case "Limit": input.Feed(pcm); break;
                    case "Invalid": input.Feed(new byte[3]); break;
                }
                Reject(()=>s.Finish(),reason);
                if(reason=="Io") Check(File.ReadAllText(s.PathName)=="existing","no overwrite");
                else Check(!File.Exists(s.PathName),"no invalid publication");
            }
            Check(folder.GetFiles("*.tmp").Length==5,"recovery candidates");
            StartFailuresAndCapacity(dir,pcm);
            NoteOrientedMidiPolicy();
            StopFailures(dir,pcm);
            var gap=new MockCapture();
            var interrupted=new Session(gap,dir,2,0,32);
            gap.Feed(pcm[..4]);
            gap.Feed(pcm[..4],NAudio.CoreAudioApi.AudioClientBufferFlags.DataDiscontinuity);
            Reject(()=>interrupted.Finish(),"InputLost");
            var zeros=new MockCapture();
            var silent=new Session(zeros,dir,2,0,32);
            zeros.Feed(pcm[..4],NAudio.CoreAudioApi.AudioClientBufferFlags.Silent);
            Check(silent.Finish().Track.Audio.All(x=>x==0),"silent packet");
            var mono=new MockCapture(1);
            var session=new Session(mono,dir,1,55,10000);
            mono.Feed(pcm);
            var result=session.Finish();
            Check(result.Track.Frames==10000 && result.Track.Audio.SequenceEqual(pcm),"mono");
            Check(File.ReadAllBytes(result.Path).Skip(44).SequenceEqual(pcm),"WAV");
            var mix=new Mix{result.Track};
            var model=new ProjectModel(mix);
            model.Audio.Split("C1",5,"split");
            model.Audio.Move("split","T1",100);
            Check(Session.Budget(mix,model,ProjectModel.PlaybackLimit-1,2)==1,"frame limit");
            var path=Path.Combine(dir,"source.dtm2");
            Dtm2.Save(path,mix,model,false);
            var before=File.ReadAllBytes(path);
            using var ui=new Studio();
            ui.OpenFile(path);
            ui.Show();
            Application.DoEvents();
            var mock=new MockCapture();
            byte[] tail={0,128,255,127};
            mock.OnStop=()=>mock.Feed(tail);
            ImportMerged(ui,dir);
            ui.RecordingDialog=(m,p,start)=>{
                var d=new InputDialog(m,p,start,mock,dir);
                d.Shown+=async (_,_)=>{
                    try {
                        Check(!d.StartButton.Enabled && !d.StopButton.Enabled,"disarmed");
                        d.Devices.SelectedIndex=0;
                        d.Position.Value=77;
                        d.Arm.Checked=true;
                        d.StartButton.PerformClick();
                        for(int i=0;i<500 && !d.StopButton.Enabled;i++)
                            await System.Threading.Tasks.Task.Delay(10);
                        Check(d.StopButton.Enabled && !d.Arm.Enabled,"start "+d.status.Text);
                        mock.Feed(pcm);
                        d.StopButton.PerformClick();
                        for(int i=0;i<500 && !d.IsDisposed && d.Visible;i++)
                            await System.Threading.Tasks.Task.Delay(10);
                        if(!d.IsDisposed && d.Visible) throw new Exception(d.status.Text);
                    } catch(Exception e) { Console.Error.WriteLine(e); Environment.Exit(1); }
                };
                return d;
            };
            var record=ui.Controls.OfType<FlowLayoutPanel>().SelectMany(p=>p.Controls.OfType<Button>())
                .Single(b=>b.Text=="録音…");
            Check(record.Visible && record.Bottom<=record.Parent.Height,"record layout");
            var audioBefore=ui.mix.Plan.Regions[0].Source;
            record.PerformClick();
            Check(ui.mix.Count==2 && ui.mix[1].Frames==5001,"stop drain");
            Check(ui.mix[1].Audio.SequenceEqual(pcm.Concat(tail)),"stereo order");
            string target=Path.Combine(dir,"new.dtm2");
            ui.PickProjectPath=()=>target;
            Check(ui.Save(false,false),"save as");
            Check(ui.mix.Plan.Regions.Where(r=>r.Track==0).Select(r=>r.Source).Distinct().Single()==audioBefore,
                "recording shares existing audio");
            var after=Dtm2.Load(target);
            Check(after.Model.Audio["split"].Start==100 && after.Model.Asset(0).Data.SequenceEqual(pcm),"old edits");
            Check(after.Model.Meter.Numerator==6 && after.Model.Meter.Denominator==8 &&
                after.Model.SkippedMetaEvents==2 && after.Model.Tempo.Ppq==480 &&
                after.Model.Tempo.GetPoints().Length==2 && after.Mix.Frames==30480 &&
                after.Mix.Plan.Events.Select(n=>n.Channel).SequenceEqual(new[]{0,1}),"recording preserved schema 2 MIDI");
            Check(Render(ui.mix).SequenceEqual(Render(after.Mix)),"recording and SMF 1 PCM round trip");
            var region=after.Model.Compile().Regions.Single(r=>r.Track==1);
            Check(region.Clip.Start==77 && region.Clip.Length==5001 && region.Source.Sample(5000,1)==32767,"reopen");
            using(var locked=File.Open(target,FileMode.Open,FileAccess.Read,FileShare.None))
                Reject(()=>Dtm2.Save(target,after.Mix,after.Model,true),"");
            Check(Dtm2.Load(target).Mix.Count==2 && File.ReadAllBytes(path).SequenceEqual(before),"locked save");
            ui.OpenFile(target);
            Check(ui.mix.Count==2,"GUI reopen");
            var isolated=new CaptureGuard();
            isolated.Isolate(new MockCapture());
            ui.InputGuard=isolated;
            ui.OpenFile(target);
            Check(!record.Enabled && ui.Text.Contains("入力停止未確認"),"warning survives reopening");
            ui.Close();
            Console.WriteLine("PASS recording mock GUI, stereo, mono, drain, failures, WAV and DTM2 reopen");
        } finally { folder.Delete(true); }
    }
}
