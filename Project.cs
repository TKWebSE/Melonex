using System;
using System.IO;
using System.Text;

static class Project {
    const int Magic=0x314D5444; // DTM1, embedded PCM, no external references
    static void Check(bool ok) { if(!ok) throw new InvalidDataException(); }

    public static Mix Load(string file) {
        using(var r=new BinaryReader(File.OpenRead(file))) {
            Check(r.BaseStream.Length<=Mix.Limit+32768 && r.ReadInt32()==Magic);
            var mix=new Mix();
            int count=r.ReadInt32(), budget=Mix.Limit;
            Check(count>=0 && count<=16);
            for(int i=0;i<count;i++) {
                int size=r.ReadInt32();
                Check(size>0 && size<=1024);
                var t=new Track{Name=new UTF8Encoding(false,true).GetString(r.ReadBytes(size)),
                    Channels=r.ReadByte(),Gain=r.ReadByte(),Pan=r.ReadSByte()};
                int flags=r.ReadByte(), n=r.ReadInt32();
                Check(t.Name.IndexOfAny(Path.GetInvalidFileNameChars())<0 &&
                    (t.Channels==1 || t.Channels==2) && t.Gain<=200 &&
                    Math.Abs((int)t.Pan)<=100 && flags<=3 &&
                    n>0 && n<=budget && n%(2*t.Channels)==0);
                t.Mute=(flags&1)!=0;
                t.Solo=(flags&2)!=0;
                t.Audio=r.ReadBytes(n);
                Check(t.Audio.Length==n);
                budget-=n;
                mix.Add(t);
            }
            Check(r.BaseStream.Position==r.BaseStream.Length);
            return mix;
        }
    }

    internal static bool SameContents(string path,string temp) {
        using(var a=File.OpenRead(path))
        using(var b=File.OpenRead(temp)) {
            if(a.Length!=b.Length) return false;
            var left=new byte[65536];
            var right=new byte[left.Length];
            int n;
            while((n=a.Read(left,0,left.Length))>0) {
                if(b.Read(right,0,n)!=n) return false;
                for(int i=0;i<n;i++) if(left[i]!=right[i]) return false;
            }
            return b.Position==b.Length;
        }
    }

    public static void Save(string path,Mix mix,bool export,bool replace) {
#if M15
        if(!export && mix.Plan!=null) throw new InvalidOperationException("DTM1 cannot store clip arrangements");
#endif
        Check(String.Equals(Path.GetExtension(path),export?".wav":".dtm",StringComparison.OrdinalIgnoreCase));
        string temp=path+"."+Guid.NewGuid()+".tmp";
        using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
            try {
                using(var w=new BinaryWriter(stream,Encoding.UTF8,true)) {
                    if(export) mix.Render(w,0);
                    else {
                        w.Write(Magic); w.Write(mix.Count);
                        foreach(var t in mix) {
                            var name=Encoding.UTF8.GetBytes(t.Name);
                            w.Write(name.Length); w.Write(name); w.Write((byte)t.Channels);
                            w.Write((byte)t.Gain); w.Write((sbyte)t.Pan);
                            w.Write((byte)((t.Mute?1:0)+(t.Solo?2:0)));
                            w.Write(t.Audio.Length); w.Write(t.Audio);
                        }
                    }
                }
                stream.Flush(true);
            } catch { stream.Dispose(); File.Delete(temp); throw; }
        }
        try {
            if(!export && replace) {
                if(SameContents(path,temp)) File.Delete(temp);
                else File.Replace(temp,path,path+"."+Guid.NewGuid()+".bak");
            } else File.Move(temp,path);
        } catch { File.Delete(temp); throw; }
    }
}
