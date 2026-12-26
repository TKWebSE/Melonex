using System;
using System.Collections.Generic;
using System.IO;

sealed class Track {
    public string Name;
    public byte[] Audio; // validated PCM payload
    public int Channels, Gain = 100, Pan;
    public bool Mute, Solo;
    public int Frames { get { return Audio.Length / (2 * Channels); } }

    public static Track Read(BinaryReader r, string name, int budget) {
        var s = r.BaseStream;
        if (s.Length>budget) throw new InvalidDataException("WAV が合計64 MiBの上限を超えます。");
        if ( r.ReadUInt32()!=0x46464952 ||
            r.ReadUInt32()!=s.Length-8 || r.ReadUInt32()!=0x45564157) throw new InvalidDataException();
        int channels=0, size=0;
        long offset=0;
        while (s.Position+8<=s.Length) {
            uint id=r.ReadUInt32(), n=r.ReadUInt32();
            long end=s.Position+n+(n%2);
            if (end>s.Length) throw new InvalidDataException();
            if (id==0x20746d66) {
                if (channels!=0 || n<16 || r.ReadUInt16()!=1) throw new InvalidDataException();
                channels=r.ReadUInt16();
                if ((channels!=1 && channels!=2) || r.ReadInt32()!=48000 ||
                    r.ReadInt32()!=96000*channels || r.ReadUInt16()!=2*channels ||
                    r.ReadUInt16()!=16) throw new InvalidDataException();
            }
            if (id==0x61746164) {
                if (offset!=0 || channels==0 || n==0 || n%(2*channels)!=0) throw new InvalidDataException();
                offset=s.Position;
                size=(int)n;
            }
            s.Position=end-(n%2);
            if ((n&1)!=0 && r.ReadByte()!=0)
                throw new InvalidDataException();
        }
        if (offset==0 || s.Position!=s.Length) throw new InvalidDataException();
        s.Position=offset;
        var data=r.ReadBytes(size);
        if (data.Length!=size) throw new EndOfStreamException();
        return new Track{Name=name,Channels=channels,Audio=data};
    }
}

sealed class Mix : List<Track> {
#if M15
    public RenderSnapshot Plan;
#endif
    public const int Limit=64*1024*1024;
    public int Frames {
        get {
#if M15
            if(Plan!=null) {
                if(Plan.Frames>Limit/2) throw new InvalidDataException("Playback timeline too long");
                return checked((int)Plan.Frames);
            }
#endif
            int n=0; foreach(var t in this) n=Math.Max(n,t.Frames); return n; }
    }
    public void Import(string path) {
        int budget=Limit;
        foreach(var t in this) budget-=t.Audio.Length;
        if (Count>=16) throw new InvalidDataException("最大16トラックです。");
        using(var r=new BinaryReader(File.OpenRead(path)))
            Add(Track.Read(r,Path.GetFileName(path),budget));
    }

    public void Render(BinaryWriter w,int start) {
        int frames=Frames-start;
        if (start<0 || frames<=0) throw new InvalidDataException("出力する音声がありません。");
        w.Write(0x46464952); w.Write(36+frames*4); w.Write(0x45564157);
        w.Write(0x20746d66); w.Write(16); w.Write((short)1); w.Write((short)2);
        w.Write(48000); w.Write(192000); w.Write((short)4); w.Write((short)16);
        w.Write(0x61746164); w.Write(frames*4);
#if M15
        new Blocks(this,start).WritePcm(w,frames);
#else
        bool solo=Exists(t=>t.Solo);
        var block=new double[8192];
        var bytes=new byte[16384];
        for(int p=start;p<start+frames;p+=4096) {
            int count=Math.Min(4096,start+frames-p);
            Array.Clear(block,0,block.Length);
            foreach(var t in this) {
                if (t.Mute || (solo && !t.Solo)) continue;
                double left=t.Gain*Math.Min(100,100-t.Pan)/10000.0;
                double right=t.Gain*Math.Min(100,100+t.Pan)/10000.0;
                int n=Math.Min(count,t.Frames-p);
                for(int i=0;i<n;i++) {
                    int k=(p+i)*2*t.Channels;
                    block[i*2]+=left*BitConverter.ToInt16(t.Audio,k);
                    block[i*2+1]+=right*BitConverter.ToInt16(t.Audio,k+2*(t.Channels-1));
                }
            }
            for(int i=0;i<count*2;i++) {
                int v=(int)Math.Max(-32768,Math.Min(32767,Math.Round(block[i])));
                bytes[i*2]=(byte)v;
                bytes[i*2+1]=(byte)(v>>8);
            }
            w.Write(bytes,0,count*4);
        }
#endif
    }
}
