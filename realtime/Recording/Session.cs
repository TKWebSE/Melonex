using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using Dtm.Editing;
using NAudio.CoreAudioApi;
using System.Runtime.InteropServices;
using Dtm.Recording;

namespace RecordingApp;

sealed record Recorded(string Path,long Start,Track Track) {
    public (Mix,ProjectModel) Append(Mix mix,ProjectModel old) {
        if(Track.Frames>Session.Budget(mix,old,Start,Track.Channels))
            throw new InvalidDataException("録音がプロジェクトの上限を超えます");
        var next=new Mix();
        next.AddRange(mix);
        next.Add(Track);
        var clip=new Clip(Guid.NewGuid().ToString("N"),"T"+next.Count,"S"+next.Count,
            Track.Frames,Start,0,Track.Frames);
        var model=new ProjectModel(next,old.Tempo,old.Audio.Clips.Append(clip).ToArray(),old);
        model.ReplaceMidi(old.Tempo,old.Notes.ToArray(),old.Meter,old.SkippedMetaEvents);
        next.Plan=model.Compile();
        return (next,model);
    }
}

// Root uncertain devices until process exit. Never retry disposal from a second thread.
sealed class CaptureGuard {
    public static readonly CaptureGuard Hardware=new();
    public const string Warning="入力停止未確認。マイクが動作中の可能性があります。録音を無効化しました。"+
        "Windows でマイクを無効化し、画面を閉じて作業を保存後にアプリを終了してください。"+
        "マイク表示が残る場合はタスク マネージャーで DTM15 の終了を確認してください。";
    readonly ConcurrentQueue<ICapture> isolated=new(); // never dequeued
    internal int Isolated=>isolated.Count;
    public bool Blocked=>!isolated.IsEmpty;
    public void Isolate(ICapture capture)=>isolated.Enqueue(capture);
}

sealed class Session {
    // 5.46 s of PCM16 at 48 kHz, 512 KiB mono / 1 MiB stereo; the existing
    // 64 MiB persisted audio budget and bounded producer/overflow behavior stay unchanged.
    internal const int DefaultCapacity=262144;
    readonly CaptureGuard guard;
    readonly int timeout;
    int finishing,closed,active;
    readonly ICapture input;
    readonly Take take;
    readonly short[] scratch;
    readonly long limit;
    volatile Exception fault;
    public long Frames=>take.Frames;
    internal int BufferCapacity=>take.Capacity;
    public string PathName=>take.Destination;
    public bool Failed=>fault!=null || take.State==Phase.Failed;
    public static long Budget(Mix mix,ProjectModel model,long start,int channels) {
        if(start<0 || channels is not (1 or 2) || mix.Count>=16 || model.Audio.Clips.Count()>=128)
            throw new InvalidOperationException("録音位置・16 トラック・128 クリップ制限を確認してください");
        long bytes=Mix.Limit-mix.Sum(t=>(long)t.Audio.Length);
        long length=ProjectModel.PlaybackLimit-Math.Max(start,model.Audio.Clips.Sum(c=>c.Length));
        long frames=Math.Min(bytes/(2*channels),length);
        if(frames<=0) throw new InvalidOperationException("録音可能な時間または素材容量がありません");
        return frames;
    }
    public static string Folder=>Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData),"DTM","Recordings");
    public Session(ICapture capture,string folder,int channels,long start,long budget,int capacity=DefaultCapacity,CaptureGuard guard=null,int timeout=5000) {
        this.guard=guard ?? CaptureGuard.Hardware;
        this.timeout=timeout;
        input=capture;
        try {
            // The caller has already opened this input. Refuse it inside the try so
            // that the same bounded shutdown releases it; the isolated one is untouched.
            if(this.guard.Blocked) throw new IOException("新しい入力は開始していません。");
            var f=input.Format;
            if(channels is not (1 or 2) || f.Encoding!=NAudio.Wave.WaveFormatEncoding.Pcm ||
               f.SampleRate!=48000 || f.BitsPerSample!=16 || f.Channels!=channels ||
               f.BlockAlign!=channels*2 || f.AverageBytesPerSecond!=96000*channels)
                throw new InvalidDataException("48 kHz PCM16 mono/stereo の入力が必要です");
            limit=budget;
            if(limit<1 || limit>Mix.Limit/(channels*2)) throw new ArgumentOutOfRangeException(nameof(budget));
            var dir=new DirectoryInfo(folder);
            var drive=new DriveInfo(dir.Root.FullName);
            if(drive.DriveType!=DriveType.Fixed || drive.AvailableFreeSpace<limit*channels*2+16*1024*1024)
                throw new IOException("固定ローカルディスクの空き容量が不足しています");
            for(var d=dir;d!=null;d=d.Parent)
                if(d.Exists && d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("リンク先には録音できません");
            dir.Create();
            scratch=new short[Take.MaxBlock*channels];
            take=Take.Start(Path.Combine(dir.FullName,Guid.NewGuid().ToString("N")+".wav"),channels,start,capacity);
            input.Start(Receive,e=>fault=e);
        } catch(Exception ex) {
            fault=ex;
            Shutdown();
            if(take!=null) Cancel();
            throw new IOException((this.guard.Blocked ? CaptureGuard.Warning : "")+ex.Message+" "+take?.RecoveryPath,ex);
        }
    }
    readonly IOException overlap=new("入力コールバックの重複");
    readonly IOException discontinuity=new("入力データの欠落");
    readonly IOException exceeded=new("Limit: 素材容量または時間上限");
    void Receive(ReadOnlySpan<byte> data,AudioClientBufferFlags flags) {
        int writers=Interlocked.Increment(ref active);
        try {
            if(Volatile.Read(ref closed)!=0) return;
            if(writers!=1) { fault=overlap; return; }
            Copy(data,flags);
        } finally { Interlocked.Decrement(ref active); }
    }
    void Copy(ReadOnlySpan<byte> data,AudioClientBufferFlags flags) {
        int count=data.Length;
        if(Frames!=0 && (flags & AudioClientBufferFlags.DataDiscontinuity)!=0) {
            fault=discontinuity;
            return;
        }
        if(Failed || count==0) return;
        int stride=2*take.Channels;
        if(count%stride!=0) {
            take.Push(null,0);
            return;
        }
        if(count/stride>limit-Frames) {
            fault=exceeded;
            return;
        }
        for(int pos=0;pos<count && Volatile.Read(ref closed)==0;) {
            int size=Math.Min(count-pos,scratch.Length*2);
            if((flags & AudioClientBufferFlags.Silent)!=0) Array.Clear(scratch,0,size/2);
            else data.Slice(pos,size).CopyTo(MemoryMarshal.AsBytes(scratch.AsSpan()));
            if(take.Push(scratch,size/stride)!=Result.Accepted) return;
            pos+=size;
        }
    }
    // Only this owner may dispose, and only after a successful stop and callback fence.
    // A blocked native call must not keep the editor waiting indefinitely.
    void Shutdown() {
        var completion=Task.Factory.StartNew(()=>{
            try {
                input.Stop();
                Interlocked.Exchange(ref closed,1);
                if(Volatile.Read(ref active)!=0) throw new IOException("入力コールバック未完了");
                input.Dispose();
                return (Exception)null;
            } catch(Exception e) { return e; }
        },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
        Exception error=completion.Wait(timeout) ? completion.Result : new TimeoutException("入力終了タイムアウト");
        if(error==null) return;
        Interlocked.Exchange(ref closed,1);
        guard.Isolate(input);
        fault=error;
    }

    void Cancel() {
        // Stop(true) sets cancellation independently of the producer's busy flag.
        var drain=Task.Run(()=>take.Stop(true));
        if(!drain.Wait(3000))
            throw new IOException((guard.Blocked ? CaptureGuard.Warning : "")+
                "録音破棄処理中。復旧候補の確認先: "+Path.GetDirectoryName(PathName));
    }

    public Recorded Finish() {
        if(Interlocked.Exchange(ref finishing,1)!=0) throw new InvalidOperationException("終了処理済み");
        Shutdown();
        if(fault!=null) {
            Cancel();
            string recovery=take.State==Phase.Saved ? PathName : take.RecoveryPath;
            throw new IOException((guard.Blocked ? CaptureGuard.Warning : "")+
                $"InputLost {fault.Message} {take.Error} {take.IoError?.Message}\n復旧候補: {recovery}");
        }
        var result=take.Stop();
        if(result!=Result.Saved || fault!=null)
            throw new IOException($"{result} {fault?.Message} {take.IoError?.Message}\n復旧候補: "+
                (result==Result.Saved ? PathName : take.RecoveryPath));
        try {
            using var r=new BinaryReader(File.OpenRead(PathName));
            var track=Track.Read(r,"録音 "+Path.GetFileNameWithoutExtension(PathName)[..8],Mix.Limit+44);
            if(track.Frames!=Frames || track.Channels!=take.Channels) throw new InvalidDataException();
            return new Recorded(PathName,take.StartFrame,track);
        } catch(Exception e) { throw new IOException("WAV 読み込み失敗 "+PathName,e); }
    }
}
