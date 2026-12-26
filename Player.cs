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
        if(output!=null) { output.Stop(); output.Dispose(); output=null; }
        if(data!=null) { data.Dispose(); data=null; }
    }
}
