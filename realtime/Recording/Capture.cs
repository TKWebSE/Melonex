using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace RecordingApp;

// Start and Stop run on control workers. Stop returns after all callbacks.
interface ICapture : IDisposable {
    WaveFormat Format { get; }
    void Start(Action<ReadOnlySpan<byte>,AudioClientBufferFlags> block,Action<Exception> lost);
    void Stop();
}

sealed class MockCapture(int channels=2) : ICapture {
    public WaveFormat Format { get; init; }=new(48000,16,channels);
    Action<ReadOnlySpan<byte>,AudioClientBufferFlags> data;
    Action<Exception> disconnect;
    public Action OnStop;
    public void Start(Action<ReadOnlySpan<byte>,AudioClientBufferFlags> block,Action<Exception> lost) {
        data=block;
        disconnect=lost;
    }
    public void Feed(byte[] pcm,AudioClientBufferFlags flags=AudioClientBufferFlags.None)=>data(pcm,flags);
    public void Lose()=>disconnect(new IOException("Mock disconnected"));
    public void Stop() { OnStop?.Invoke(); data=null; disconnect=null; }
    public void Dispose() {}
}

sealed record Endpoint(string Id,string Name) {
    public override string ToString()=>Name;
}

sealed class WindowsInput : ICapture {
    readonly MMDevice device;
    readonly WasapiRecorder input;
    readonly TaskCompletionSource finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
    volatile bool stopping;
    bool started;
    public static List<Endpoint> List() {
        using var api=new MMDeviceEnumerator();
        var result=new List<Endpoint>();
        foreach(var item in api.EnumerateAudioEndPoints(DataFlow.Capture,DeviceState.Active)) {
            using(item) result.Add(new Endpoint(item.ID,item.FriendlyName));
        }
        return result;
    }
    public WindowsInput(string id,int channels) {
        using var api=new MMDeviceEnumerator();
        device=api.GetDevice(id);
        try {
            if(device.DataFlow!=DataFlow.Capture) throw new IOException("入力専用デバイスを選択してください");
            input=new WasapiRecorderBuilder().WithDevice(device).WithSharedMode().WithEventSync()
                .WithBufferLength(20).WithFormat(new WaveFormat(48000,16,channels)).Build();
        } catch { input?.Dispose(); device.Dispose(); throw; }
    }
    public WaveFormat Format=>input.WaveFormat;
    public void Start(Action<ReadOnlySpan<byte>,AudioClientBufferFlags> block,Action<Exception> lost) {
        input.DataAvailable+=(buffer,flags,_,_)=>block(buffer,flags);
        input.RecordingStopped+=(_,e)=>{
            try {
                if(!stopping || e.Exception!=null)
                    lost(e.Exception ?? new IOException("入力が停止しました"));
            } finally { finished.TrySetResult(); }
        };
        input.StartRecording();
        started=true;
    }
    public void Stop() {
        if(!started) return;
        stopping=true;
        input.StopRecording();
        finished.Task.GetAwaiter().GetResult();
    }
    public void Dispose() {
        try { input.Dispose(); }
        finally { device.Dispose(); }
    }
}
