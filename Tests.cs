using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;

class Tests {
    static void Check(bool ok) { if(!ok) throw new Exception("assertion failed"); }
    static void Reject(Action a) {
        try { a(); } catch(IOException) { return; } catch(InvalidDataException) { return; }
        throw new Exception("accepted invalid input");
    }
    static byte[] Render(Mix m,int start) {
        using(var s=new MemoryStream())
        using(var w=new BinaryWriter(s)) { m.Render(w,start); return s.ToArray(); }
    }
    static void Sample(Mix m,int l,int r) {
        byte[] b=Render(m,0);
        Check(BitConverter.ToInt16(b,44)==l && BitConverter.ToInt16(b,46)==r);
    }
    [STAThread] static int Main(string[] args) {
        try {
            string dir=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString())).FullName;
            try { Run(dir,args.Length>0); }
            finally { Directory.Delete(dir,true); }
            Console.WriteLine("PASS engine, project, safety, UI");
            return 0;
        } catch(Exception e) { Console.WriteLine(e); return 1; }
    }
    static void Run(string dir,bool device) {
        string file=Path.Combine(dir,"test.dtm"), wav=Path.Combine(dir,"test.wav");
        var mix=new Mix();
        for(int j=1;j<=2;j++) {
            var data=new byte[96000*j];
            for(int i=0;i<48000*j;i++)
                BitConverter.GetBytes((short)Math.Round(1000*j*Math.Cos(2*Math.PI*400*j*i/48000))).CopyTo(data,2*i);
            mix.Add(new Track{Name="信号 "+j+".wav",Audio=data,Channels=1});
        }
        Sample(mix,3000,3000);
        mix[0].Mute=true; Sample(mix,2000,2000);
        mix[0].Mute=false; mix[0].Solo=true; Sample(mix,1000,1000);
        mix[0].Gain=50; mix[0].Pan=-100; Sample(mix,500,0);
        mix[0].Solo=false; mix[1].Pan=100; Sample(mix,500,2000);
        Check(BitConverter.ToInt16(Render(mix,48000),44)==0);
        Check(BitConverter.ToInt16(Render(mix,30),46)==-2000);
        Project.Save(file,mix,false,false);
        mix[1].Mute=true; mix[0].Solo=true;
        Project.Save(file,mix,false,true);
        Check(Directory.GetFiles(dir,"*.bak").Length==1);
        var restored=Project.Load(file);
        Check(restored[1].Mute && restored[0].Solo && restored[1].Name==mix[1].Name);
        Sample(restored,500,0);
        mix[1].Mute=false; mix[0].Solo=false;
        Project.Save(wav,mix,true,false);
        Reject(()=>Project.Save(wav,mix,true,true));
        var imported=new Mix(); imported.Import(wav); imported.Import(wav);
        Check(imported.Frames==96000 && new FileInfo(wav).Length==384044);
        Sample(imported,1000,4000);
        var bytes=File.ReadAllBytes(wav);
        bytes[22]=3; File.WriteAllBytes(wav,bytes); Reject(()=>imported.Import(wav));
        File.WriteAllBytes(file,new byte[]{1,2}); Reject(()=>Project.Load(file));
        var loud=new Mix{new Track{Name="loud.wav",Channels=1,Gain=200,Audio=new byte[]{255,127,0,128}}};
        Sample(loud,32767,32767);
        Check(BitConverter.ToInt16(Render(loud,1),44)==-32768);
        var mono=Render(loud,0);
        mono[22]=1; mono[32]=2;
        BitConverter.GetBytes(96000).CopyTo(mono,28);
        File.WriteAllBytes(wav,mono);
        var single=new Mix(); single.Import(wav);
        Check(single.Frames==4 && single[0].Channels==1);
        mono[40]=255; File.WriteAllBytes(wav,mono); Reject(()=>single.Import(wav));
        Application.EnableVisualStyles();
        using(var ui=new Studio()) {
            ui.ResetMix(mix,null);
            ui.Show(); Application.DoEvents();
            if(device) {
                ui.Toggle(); System.Threading.Thread.Sleep(150); ui.Jump(24000);
                System.Threading.Thread.Sleep(200); ui.Toggle();
                using(var bmp=new Bitmap(ui.Width,ui.Height)) {
                    ui.DrawToBitmap(bmp,new Rectangle(Point.Empty,ui.Size));
                    bmp.Save("out/preview.png",System.Drawing.Imaging.ImageFormat.Png);
                }
                Console.WriteLine("PASS playback calls and seek");
            }
            ui.Close();
        }
    }
}


