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
    public Action OnStart,OnStop,OnDispose;
    public volatile bool Disposed;
    public void Start(Action<ReadOnlySpan<byte>,AudioClientBufferFlags> block,Action<Exception> lost) {
        data=block;
        disconnect=lost;
        OnStart?.Invoke();
    }
    public void Feed(byte[] pcm,AudioClientBufferFlags flags=AudioClientBufferFlags.None)=>data(pcm,flags);
    public void Lose()=>disconnect(new IOException("Mock disconnected"));
    public void Stop() { OnStop?.Invoke(); }
    public void Dispose() { OnDispose?.Invoke(); Disposed=true; }
}

sealed record Endpoint(string Id,string Name) {
    public override string ToString()=>Name;
}

// NAudio.Wasapi 3.4.0 StartRecording initializes synchronously, then starts the
// capture thread. Its catch path resets CaptureState.Stopped and rethrows before
// the capture worker starts; a RecordingStopped event is not promised on that path.
// Keep the notification requirement after a successful launch, not just an attempt.
// Session still owns all disposal and quarantines any failed/uncertain cleanup.
sealed class CaptureStartFence {
    bool started;
    internal void Start(Action launch) {
        if(started) throw new InvalidOperationException("入力は開始済みです");
        launch();
        started=true;
    }
    internal void Stop(Action request,Task signal,int milliseconds) {
        if(!started) return;
        request();
        WindowsInput.RequireNotification(signal,milliseconds);
    }
}

sealed class WindowsInput : ICapture {
    readonly MMDevice device;
    readonly WasapiRecorder input;
    readonly TaskCompletionSource finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
    volatile bool stopping;
    readonly CaptureStartFence startFence=new();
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
        startFence.Start(input.StartRecording);
    }
    public void Stop() {
        startFence.Stop(()=>{
            stopping=true;
            input.StopRecording();
        },finished.Task,4000);
    }
    internal static void RequireNotification(Task signal,int milliseconds) {
        if(!signal.Wait(milliseconds)) throw new TimeoutException("RecordingStopped 未到達");
    }
    public void Dispose() {
        try { input.Dispose(); }
        finally { device.Dispose(); }
    }
}
