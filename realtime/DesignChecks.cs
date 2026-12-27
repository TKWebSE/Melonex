using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

static class DesignChecks {
    static void Check(bool condition,string message) {
        if(!condition) throw new Exception("Design: "+message);
    }
    static double Luminance(Color color) {
        static double Linear(int channel) {
            double v=channel/255.0;
            return v<=.04045 ? v/12.92 : Math.Pow((v+.055)/1.055,2.4);
        }
        return .2126*Linear(color.R)+.7152*Linear(color.G)+.0722*Linear(color.B);
    }
    static double Contrast(Color first,Color second) {
        double a=Luminance(first),b=Luminance(second);
        return (Math.Max(a,b)+.05)/(Math.Min(a,b)+.05);
    }
    static void Readable(Color fg,Color bg,string name,double minimum=4.5) =>
        Check(Contrast(fg,bg)>=minimum,name+" contrast "+Contrast(fg,bg).ToString("F2"));

    static Track Demo(string name,int channels,int samples,int flavor,int gain=100,int pan=0) {
        // Deterministic synthetic test signal, not a recording or song. Never played.
        var data=new byte[samples*2*channels];
        for(int i=0;i<samples;i++) {
            double position=i/(double)samples;
            double envelope=(.15+.85*Math.Abs(Math.Sin(position*Math.PI*(4+flavor))))*
                            (.3+.7*Math.Abs(Math.Sin(position*Math.PI*(17+flavor))));
            for(int ch=0;ch<channels;ch++) {
                short value=(short)(24500*envelope*Math.Sin(i*(.071+.017*flavor+.009*ch)));
                BitConverter.TryWriteBytes(data.AsSpan((i*channels+ch)*2),value);
            }
        }
        return new Track{Name=name,Channels=channels,Audio=data,Gain=gain,Pan=pan};
    }

    static void Layout(Studio ui,FlowLayoutPanel lanes) {
        foreach(var strip in ui.Controls.OfType<FlowLayoutPanel>().Where(p=>p!=lanes)) {
            foreach(Control child in strip.Controls) {
                Check(child.Visible && child.Left>=0 && child.Top>=0 &&
                    child.Right<=strip.ClientSize.Width && child.Bottom<=strip.ClientSize.Height,
                    "toolbar clipping: "+strip.Name+"/"+child.Text);
            }
        }
        var project=ui.Controls.OfType<FlowLayoutPanel>().Single(p=>p.Name=="プロジェクト");
        var transport=project.Controls.OfType<Label>().Single(p=>p.Text=="再生操作");
        var first=project.Controls.OfType<Button>().Single(p=>p.Text=="先頭");
        var play=project.Controls.OfType<Button>().Single(p=>p.Text=="再生 / 停止");
        Check(transport.Top==first.Top && first.Top==play.Top,"transport group must not split");
        Console.WriteLine($"DTM layout form {ui.ClientSize}, viewport {lanes.ClientSize}, screen {Screen.FromControl(ui).WorkingArea.Size}");
        foreach(var row in lanes.Controls.OfType<FlowLayoutPanel>()) {
            Check(row.Right<=lanes.ClientSize.Width && row.Right<=ui.ClientSize.Width,
                "track row exceeds viewport: "+row.Right+" / "+lanes.ClientSize.Width);
            foreach(Control child in row.Controls) {
                Check(child.Bottom<=row.ClientSize.Height && child.Right<=row.ClientSize.Width,
                    "track control clipping: "+child.AccessibleName);
            }
            var wave=row.Controls.OfType<Panel>().Single(p=>p.Name=="waveform");
            Check(wave.Width>=StudioTheme.Px(wave,160),"wave minimum width");
        }
    }

    internal static void Run() {
        if(!SystemInformation.HighContrast) {
            Readable(StudioTheme.Text,StudioTheme.Canvas,"body/canvas");
            Readable(StudioTheme.Text,StudioTheme.Surface,"body/surface");
            Readable(StudioTheme.Secondary,StudioTheme.Surface,"secondary/surface");
            Readable(StudioTheme.Text,StudioTheme.Field,"input");
            Readable(StudioTheme.DisabledText,StudioTheme.DisabledSurface,"disabled label");
            Readable(StudioTheme.Text,StudioTheme.Hover,"hover");
            Readable(StudioTheme.Text,StudioTheme.Pressed,"pressed");
            Readable(StudioTheme.OnPrimary,StudioTheme.Primary,"primary");
            Readable(StudioTheme.OnPrimary,StudioTheme.ActiveHover,"primary hover");
            Readable(StudioTheme.OnPrimary,StudioTheme.ActivePressed,"primary pressed");
            Readable(StudioTheme.Danger,StudioTheme.DangerSurface,"record/warning");
            Readable(StudioTheme.Danger,StudioTheme.Surface,"warning text");
            Readable(StudioTheme.Midi,StudioTheme.Surface,"MIDI");
            Readable(StudioTheme.Accent,StudioTheme.Surface,"transport accent");
            Readable(StudioTheme.ControlBorder,StudioTheme.Raised,"control boundary",3);
            Readable(StudioTheme.MonoWave,StudioTheme.Field,"mono waveform",3);
            Readable(StudioTheme.StereoWave,StudioTheme.Field,"stereo waveform",3);
            Readable(StudioTheme.Playhead,StudioTheme.Field,"playhead",3);
        }
        Check(StudioTheme.FrameAt(-1,500,1234)==0,"seek before range");
        Check(StudioTheme.FrameAt(499,500,1234)==1234 && StudioTheme.FrameAt(600,500,1234)==1234,"seek end clamp");
        Check(StudioTheme.FrameAt(250,501,2000)==1000,"seek middle");
        using var ui=new Studio(new Player(()=>new NullDevice()));
        var fixture=new Mix {
            Demo("DEMO_GUITAR.wav",1,48000*4,1,88,-18),
            Demo("DEMO_KEYS.wav",2,48000*4,3,76,12),
            Demo("DEMO_BASS.wav",1,48000*3,8,82,0)
        };
        ui.ResetMix(fixture,null);
        ui.Show();
        Application.DoEvents();
        var lanes=ui.Controls.OfType<FlowLayoutPanel>().Single(p=>p.AutoScroll);
        Layout(ui,lanes);
        var row=lanes.Controls.OfType<FlowLayoutPanel>().First();
        var wave=row.Controls.OfType<Panel>().Single(p=>p.Name=="waveform");
        int initialWidth=wave.Width;
        ui.ClientSize=new Size(940,ui.ClientSize.Height);
        Application.DoEvents();
        Layout(ui,lanes);
        Check(wave.Width<initialWidth,"waveform expands and contracts with window");
        var seek=ui.Controls.OfType<TrackBar>().Single();
        var onMouseDown=typeof(Control).GetMethod("OnMouseDown",BindingFlags.NonPublic|BindingFlags.Instance);
        onMouseDown.Invoke(wave,new object[]{new MouseEventArgs(MouseButtons.Left,1,wave.ClientSize.Width-1,12,0)});
        Check(seek.Value==fixture.Frames,"waveform click maps to timeline end");
        var work=Screen.FromControl(ui).WorkingArea;
        ui.ClientSize=new Size(Math.Min(1200,Math.Max(940,work.Width-32)),
            Math.Min(720,Math.Max(620,work.Height-56)));
        ui.PerformLayout();
        lanes.PerformLayout();
        ui.Jump(fixture.Frames/3);
        Application.DoEvents();
        Layout(ui,lanes);
        string preview=Environment.GetEnvironmentVariable("DTM_UI_PREVIEW");
        if(!string.IsNullOrWhiteSpace(preview)) {
            try {
                Directory.CreateDirectory(preview);
                using var image=new Bitmap(ui.Width,ui.Height);
                ui.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));
                image.Save(Path.Combine(preview,"dtm-studio.png"),ImageFormat.Png);
                Console.WriteLine("DTM UI preview captured from Windows WinForms with synthetic data");
            } catch(Exception ex) {
                Console.WriteLine("DTM UI preview unavailable: "+ex.Message);
            }
        }
        ui.ResetMix(new Mix(),null);
        Check(lanes.Controls.OfType<Label>().Any(l=>l.Text.Contains("オーディオトラックがありません")),"empty guidance");
        ui.Close();
        Console.WriteLine("PASS Fluent-inspired design contrast, toolbar bounds, responsive waveform and actual UI seek");
    }
}
