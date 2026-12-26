using System;
using System.IO;
using System.Threading;
using NAudio.Wave;

// A single reader owns cursor and submitted. The UI only publishes immutable
// snapshots and seek requests. Imported PCM arrays are never edited in place.
sealed class Blocks : ISampleProvider {
    readonly record struct Lane(byte[] Data,int Channels,float L,float R);
    Lane[] lanes;
    readonly int length;
    int cursor;
    int requested=-1;
    long submitted;
    long origin;
    int firstFrame;

    public WaveFormat WaveFormat { get; }=WaveFormat.CreateIeeeFloatWaveFormat(48000,2);
    public Blocks(Mix mix,int start) {
        length=mix.Frames;
        if(start<0 || start>=length) throw new InvalidDataException("出力する音声がありません。");
        cursor=start;
        origin=start;
        firstFrame=start;
        Publish(mix);
    }
    public void Publish(Mix mix) {
        bool solo=mix.Exists(t=>t.Solo);
        var snapshot=new Lane[mix.Count];
        for(int i=0;i<mix.Count;i++) {
            var t=mix[i];
            float scale=t.Mute || (solo && !t.Solo) ? 0 : t.Gain/(10000f*32768);
            snapshot[i]=new Lane(t.Audio,t.Channels,
                scale*Math.Min(100,100-t.Pan),scale*Math.Min(100,100+t.Pan));
        }
        Volatile.Write(ref lanes,snapshot);
    }
    public void Seek(int frame) => Interlocked.Exchange(ref requested,Math.Clamp(frame,0,length));
    public int Position(long deviceFrames) {
        int pending=Volatile.Read(ref requested);
        return pending>=0 ? pending : (int)Math.Clamp(deviceFrames+Volatile.Read(ref origin),Volatile.Read(ref firstFrame),length);
    }

    // Keep the device running through the final queued frames. The UI stops
    // it when the output clock reaches the end, or on a device failure.
    public int Read(Span<float> buffer) {
        int target=Interlocked.Exchange(ref requested,-1);
        if(target>=0) {
            cursor=target;
            Volatile.Write(ref firstFrame,target);
            Volatile.Write(ref origin,target-submitted);
        }
        buffer.Clear();
        int frames=Math.Min(buffer.Length/2,length-cursor);
        foreach(var lane in Volatile.Read(ref lanes)) {
            if(lane.L==0 && lane.R==0) continue;
            int stride=lane.Channels*2;
            int count=Math.Min(frames,lane.Data.Length/stride-cursor);
            for(int i=0;i<count;i++) {
                int k=(cursor+i)*stride;
                buffer[2*i]+=lane.L*BitConverter.ToInt16(lane.Data,k);
                buffer[2*i+1]+=lane.R*BitConverter.ToInt16(lane.Data,k+stride-2);
            }
        }
        for(int i=0;i<2*frames;i++) buffer[i]=Math.Clamp(buffer[i],-1f,32767f/32768);
        cursor+=frames;
        submitted+=buffer.Length/2;
        return buffer.Length;
    }

    // Offline caller only. Quantization and I/O never run on the device thread.
    public void WritePcm(BinaryWriter writer,int frames) {
        Span<float> samples=stackalloc float[512];
        while(frames>0) {
            int count=Math.Min(256,frames);
            var block=samples[..(count*2)];
            Read(block);
            foreach(float sample in block) writer.Write((short)MathF.Round(sample*32768));
            frames-=count;
        }
    }
}
