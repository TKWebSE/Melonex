using System;
using System.IO;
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
        var model=new ProjectModel(next,old.Tempo,old.Audio.Clips.Append(clip).ToArray());
        model.Notes.AddRange(old.Notes);
        next.Plan=model.Compile();
        return (next,model);
    }
}

sealed class Session {
    readonly ICapture input;
    readonly Take take;
    readonly short[] scratch;
    readonly long limit;
    volatile Exception fault;
    public long Frames=>take.Frames;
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
    public Session(ICapture capture,string folder,int channels,long start,long budget,int capacity=65536) {
        input=capture;
        try {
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
            try { input.Dispose(); }
            finally { take?.Stop(true); }
            throw new IOException(ex.Message+" "+take?.RecoveryPath,ex);
        }
    }
    readonly IOException discontinuity=new("入力データの欠落");
    readonly IOException exceeded=new("Limit: 素材容量または時間上限");
    void Receive(ReadOnlySpan<byte> data,AudioClientBufferFlags flags) {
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
        for(int pos=0;pos<count;) {
            int size=Math.Min(count-pos,scratch.Length*2);
            if((flags & AudioClientBufferFlags.Silent)!=0) Array.Clear(scratch,0,size/2);
            else data.Slice(pos,size).CopyTo(MemoryMarshal.AsBytes(scratch.AsSpan()));
            if(take.Push(scratch,size/stride)!=Result.Accepted) return;
            pos+=size;
        }
    }
    // Called once, off the UI thread, after capture starts.
    public Recorded Finish() {
        try { input.Stop(); } catch(Exception e) { fault=e; }
        try { input.Dispose(); } catch(Exception e) { fault=e; }
        // No producer callback may overlap the domain's InputLost or final drain.
        if(fault!=null) take.InputLost();
        var result=take.Stop();
        if(result!=Result.Saved || fault!=null)
            throw new IOException($"{result} {fault?.Message} {take.IoError?.Message}\n復旧候補: {take.RecoveryPath}");
        try {
            using var r=new BinaryReader(File.OpenRead(PathName));
            var track=Track.Read(r,"録音 "+Path.GetFileNameWithoutExtension(PathName)[..8],Mix.Limit+44);
            if(track.Frames!=Frames || track.Channels!=take.Channels) throw new InvalidDataException();
            return new Recorded(PathName,take.StartFrame,track);
        } catch(Exception e) { throw new IOException("WAV 読み込み失敗 "+PathName,e); }
    }
}
