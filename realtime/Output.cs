using System;
using System.IO;
using System.Threading;
using NAudio.Wave;

interface IOutput : IDisposable {
    void Start(Blocks source);
    long Frames { get; }
    string Status { get; }
}

sealed class Wasapi : IOutput {
    readonly WasapiPlayer output=new WasapiPlayerBuilder().WithSharedMode()
        .WithEventSync().WithLatency(40).Build();
    Exception failure;
    long lastPosition,lastProgress;
    public void Start(Blocks source) {
        output.PlaybackStopped+=(_,e)=>Volatile.Write(ref failure,
            e.Exception ?? new IOException("出力が停止しました。"));
        output.Init(source.ToWaveProvider());
        output.Play();
        lastProgress=Environment.TickCount64;
    }
    public string Status => $"WASAPI {output.PlaybackState} / {output.DeviceFriendlyName}";
    public long Frames {
        get {
            if(Volatile.Read(ref failure) is Exception ex) throw new IOException("音声出力が停止しました。",ex);
            if(output.PlaybackState!=PlaybackState.Playing) throw new IOException("音声デバイスが停止しました。");
            long frame=(long)(output.GetPosition()*48000.0/output.OutputWaveFormat.AverageBytesPerSecond);
            if(frame>lastPosition) lastProgress=Environment.TickCount64;
            else if(Environment.TickCount64-lastProgress>3000)
                throw new IOException("出力クロックが停止しました。");
            lastPosition=frame;
            return frame;
        }
    }
    public void Dispose() => output.Dispose();
}

sealed class Player : IDisposable {
    readonly Func<IOutput> create;
    IOutput device;
    Blocks blocks;
    public Player(Func<IOutput> factory=null) { create=factory ?? (()=>new Wasapi()); }
    public bool Pending => blocks?.Pending ?? false;
    public bool Running => device!=null;
    public int DroppedVoices => blocks?.DroppedVoices ?? 0;
    public string Status => (device?.Status ?? "WASAPI 待機")+
        (DroppedVoices is >0 and var lost ? $" / MIDI {lost} 音を発音できませんでした" : "");
    public int Position {
        get {
            try { return blocks.Position(device.Frames); }
            catch { Dispose(); throw; }
        }
    }
    public void Change(Mix mix) => blocks.Publish(mix);
    public void Seek(int frame) => blocks.Seek(frame);
    public void Start(Mix mix,int start) {
        Dispose();
        try {
            blocks=new Blocks(mix,start);
            device=create();
            device.Start(blocks);
        } catch { Dispose(); throw; }
    }
    public void Dispose() {
        var old=device;
        var source=blocks;
        device=null;
        blocks=null;
        old?.Dispose(); // join output before touching single-owner synth state
        source?.StopVoices();
    }
}
