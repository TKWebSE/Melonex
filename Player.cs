using System;
using System.IO;
using System.Media;
using System.Diagnostics;

sealed class Player : IDisposable {
    SoundPlayer output;
    MemoryStream data;
    readonly Stopwatch clock=new Stopwatch();
    int offset;
    public bool Running { get { return clock.IsRunning; } }
    public int Position { get { return offset+(int)(clock.Elapsed.TotalSeconds*48000); } }
    public void Start(Mix mix,int frame) {
        Dispose();
        try {
            offset=frame;
            data=new MemoryStream(44+4*(mix.Frames-frame));
            using(var w=new BinaryWriter(data,System.Text.Encoding.UTF8,true)) mix.Render(w,frame);
            data.Position=0;
            output=new SoundPlayer(data);
            output.Load();
            output.Play();
            clock.Restart();
        } catch { Dispose(); throw; }
    }
    public void Dispose() {
        clock.Reset();
        var sound=output;
        var stream=data;
        output=null;
        data=null;
        try {
            if(sound!=null) {
                try { sound.Stop(); }
                finally { sound.Dispose(); }
            }
        } finally { if(stream!=null) stream.Dispose(); }
    }
}
