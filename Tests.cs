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
    static void Tail(byte[] wav,string id,int size,params byte[] payload) {
        using(var s=new MemoryStream())
        using(var w=new BinaryWriter(s)) {
            w.Write(wav); w.Write(System.Text.Encoding.ASCII.GetBytes(id));
            w.Write(size); w.Write(payload);
            s.Position=4; w.Write((int)s.Length-8);
            s.Position=0;
            Track.Read(new BinaryReader(s),"tail.wav",Mix.Limit);
        }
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
        Project.Save(file,mix,false,true);
        Check(Directory.GetFiles(dir,"*.bak").Length==1);
        using(File.Open(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            Reject(()=>Project.Save(file,new Mix(),false,true));
        Check(Directory.GetFiles(dir,"*.tmp").Length==0);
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
        Tail(bytes,"JUNK",1,17,0);
        Tail(bytes,"LIST",4,73,78,70,79);
        Reject(()=>Tail(bytes,"JUNK",999));
        Reject(()=>Tail(bytes,"fmt ",0));
        Reject(()=>Tail(bytes,"fmt ",16,new byte[16]));
        Reject(()=>Tail(bytes,"data",4,0,0,0,0));
        Reject(()=>Tail(bytes,"JUNK",1,17));
        Reject(()=>Tail(bytes,"JUNK",1,17,1));
        Reject(()=>Tail(bytes,"JUNK",0,0));
        Reject(()=>Project.Save(file,new Mix(),false,false));
        Sample(Project.Load(file),500,0);
        Check(Directory.GetFiles(dir,"*.tmp").Length==0);
        Check(!Studio.ResolveChanges(DialogResult.Cancel,()=>true));
        Check(Studio.ResolveChanges(DialogResult.No,()=>{throw new Exception();}));
        Check(!Studio.ResolveChanges(DialogResult.Yes,()=>false));
        Check(Studio.ResolveChanges(DialogResult.Yes,()=>true));
        Reject(()=>Studio.ResolveChanges(DialogResult.Yes,()=>{throw new IOException();}));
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
            ui.ResetMix(mix,wav+".dtm");
            Project.Save(wav+".dtm",mix,false,false);
            Check(ui.Save(false,false) && ui.Save(false,false));
            Check(Directory.GetFiles(dir,"*.bak").Length==1);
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
        Toolkit();
    }
    // Owner-drawn controls: values, keyboard, layout and the snapshot path.
    static void Ok(bool ok,string what) { if(!ok) throw new Exception("assertion failed: "+what); }
    static void Toolkit() {
        Motion.Reduced=true;
        var fader=new Fader{Minimum=-100,Maximum=100,Default=0};
        int changes=0;
        fader.ValueChanged+=(o,e)=>changes++;
        fader.Value=250; Ok(fader.Value==100 && changes==1,"toolkit 1");
        fader.Value=100; Ok(changes==1,"toolkit 2");
        fader.Value=-7; Ok(fader.Value==-7 && changes==2,"toolkit 3");
        var seek=new Scrubber{Maximum=480};
        seek.Value=900; Ok(seek.Value==480,"toolkit 4");
        seek.Maximum=100; Ok(seek.Value==100,"toolkit 5");
        Ok(Theme.Clock(48000*61+24000)=="01:01.500" && Theme.Clock(-5)=="00:00.000","toolkit 6");
        var demo=Demo.Create();
        Ok(demo.Count==4 && demo.Frames==16*48000 && Render(demo,0).Length==44+demo.Frames*4,"toolkit 7");
        using(var ui=new Studio()) {
            ui.ResetMix(demo,null);
            ui.Show(); Application.DoEvents();
            Ok(ui.Text.StartsWith("Melonex ") && ui.Icon!=null,"app name");
            var row=ui.Row(1);
            Ok(row.Track==demo[1] && row.Gain.Value==demo[1].Gain && row.Pan.Value==demo[1].Pan,"toolkit 8");
            row.Gain.Value=150; row.Pan.Value=-40; row.SoloToggle.Checked=true;
            Ok(demo[1].Gain==150 && demo[1].Pan==-40 && demo[1].Solo,"toolkit 9");
            foreach(Control c in row.Controls) Ok(row.ClientRectangle.Contains(c.Bounds),"toolkit 10");
            Ok(ui.Seek.Maximum==demo.Frames && ui.SideOpen,"toolkit 11");
            ui.ToggleSide(); Application.DoEvents();
            Ok(!ui.SideOpen,"toolkit 12");
            ui.ToggleSide(); Application.DoEvents();
            Ok(ui.SideOpen && ui.Command("再生 / 停止")!=null && ui.Command("＋ WAV").Visible,"toolkit 13");
            ui.Jump(24000);
            Ok(ui.Seek.Value==24000,"toolkit 14");
            ui.ResetMix(new Mix(),null);
            ui.Close();
        }
        string music=Studio.MusicFolder();
        Ok(music==null || Directory.Exists(music),"music folder");
        if(Directory.Exists(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)))
            Ok(music==Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),"music preferred");
        using(var ui=new Studio()) {
            Ok(ui.ExportStart()==music,"export start");
            string dir=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string wav=Path.Combine(dir,"mix.wav");
            ui.ResetMix(Demo.Create(),null);
            string offered=null;
            ui.PickExportPath=start=>{ offered=start; return wav; };
            Ok(ui.Save(true,true) && offered==music && File.Exists(wav),"export from music");
            Ok(ui.ExportStart()==dir,"export remembers folder");
            Reject(()=>ui.Save(true,true));
            Ok(Directory.GetFiles(dir).Length==1,"export keeps existing file");
            ui.PickExportPath=start=>null;
            Ok(!ui.Save(true,true),"export cancel");
            File.Delete(wav); Directory.Delete(dir);
            Ok(ui.ExportStart()==music,"export folder gone");
            ui.ResetMix(new Mix(),null);
        }
        string png=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".png");
        Studio.Snapshot(png);
        using(var image=Image.FromFile(png)) {
            Console.WriteLine("snapshot "+image.Width+"x"+image.Height);
            Ok(image.Width>=1000 && image.Height>=600,"toolkit 15");
        }
        File.Delete(png);
        Console.WriteLine("PASS UI toolkit, side panel and snapshot");
    }
}
