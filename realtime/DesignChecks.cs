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


    static void GlassRendering() {
        if(SystemInformation.HighContrast) return;
        foreach(GlassButtonRole role in Enum.GetValues<GlassButtonRole>()) {
            foreach(GlassButtonState state in Enum.GetValues<GlassButtonState>()) {
                var palette=StudioTheme.ButtonPalette(role,state);
                // Account for the maximum translucent reflection at the brightest end.
                Readable(palette.Ink,StudioTheme.MixColor(palette.Top,Color.White,18.0/255),
                    $"{role}/{state} glass sheen");
                Readable(palette.Ink,palette.Bottom,$"{role}/{state} glass base");
            }
        }
        static Color[] Sample(GlassButtonState state) {
            using var image=new Bitmap(112,36);
            using var paint=Graphics.FromImage(image);
            paint.Clear(StudioTheme.Canvas);
            StudioTheme.PaintGlassButton(paint,new Rectangle(0,0,112,36),
                StudioTheme.ButtonPalette(GlassButtonRole.Primary,state),7,false);
            return new[]{image.GetPixel(12,6),image.GetPixel(12,28),image.GetPixel(12,2)};
        }
        Color[] normal=Sample(GlassButtonState.Normal),hover=Sample(GlassButtonState.Hover),
            pressed=Sample(GlassButtonState.Pressed),active=Sample(GlassButtonState.Active);
        Check(normal[0]!=normal[1],"glass button has a real gradient, not a flat tint");
        Check(!normal.SequenceEqual(hover) && !normal.SequenceEqual(pressed) &&
              !pressed.SequenceEqual(hover) && !normal.SequenceEqual(active),
            "hover, pressed and active glass states are visibly distinct");
        static Color PanelOver(Color background) {
            using var image=new Bitmap(160,80);
            using var paint=Graphics.FromImage(image);
            paint.Clear(background);
            StudioTheme.PaintPane(paint,new Rectangle(0,0,160,80),GlassPaneRole.Card,10);
            return image.GetPixel(80,35);
        }
        Check(PanelOver(Color.FromArgb(20,30,70))!=PanelOver(Color.FromArgb(70,25,35)),
            "card tint really alpha-composites with different background colors");
        Console.WriteLine("PASS glass gradients, reflection-aware text contrast, interaction states and alpha composite");
    }

    internal static void Run() {
        GlassRendering();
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
        var play=ui.Controls.OfType<FlowLayoutPanel>().SelectMany(p=>p.Controls.OfType<StudioButton>())
            .Single(b=>b.Text=="再生 / 停止");
        Check(!play.Active,"transport glass initially stopped");
        ui.Toggle(); Check(play.Active,"transport glass reflects actual virtual playback");
        ui.Toggle(); Check(!play.Active,"transport glass resets when stopped");
        Layout(ui,lanes);
        var row=lanes.Controls.OfType<FlowLayoutPanel>().First();
        var wave=row.Controls.OfType<Panel>().Single(p=>p.Name=="waveform");
        var controls=row.Controls.OfType<StudioMixerControl>().ToArray();
        Check(controls.Length==2 && !row.Controls.OfType<NumericUpDown>().Any(),"mixer replaces visible spinner controls");
        var gain=controls[0];var pan=controls[1];
        Check(gain.Value==88 && pan.Value==-18,"initial fixture values");
        static void Mouse(StudioMixerControl control,string method,int x,int y,int clicks=1) =>
            typeof(StudioMixerControl).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Instance)
                .Invoke(control,new object[]{new MouseEventArgs(MouseButtons.Left,clicks,x,y,0)});
        static void Key(StudioMixerControl control,Keys key) {
            var e=new KeyEventArgs(key);
            typeof(StudioMixerControl).GetMethod("OnKeyDown",BindingFlags.NonPublic|BindingFlags.Instance)
                .Invoke(control,new object[]{e});
            Check(e.Handled,"mixer key handled: "+key);
        }
        ui.Toggle();
        Mouse(gain,"OnMouseDown",gain.Width/2,35);
        Mouse(gain,"OnMouseMove",gain.Width-1,35);
        Mouse(gain,"OnMouseUp",gain.Width-1,35);
        Check(fixture[0].Gain==200,"fader drag publishes max gain during virtual playback");
        Key(gain,Keys.Left);Check(fixture[0].Gain==199,"fader keyboard fine step");
        Key(gain,Keys.Home);Check(fixture[0].Gain==0,"fader keyboard minimum");
        Mouse(gain,"OnMouseDoubleClick",gain.Width/2,35,2);Check(fixture[0].Gain==100,"fader double reset");
        Mouse(pan,"OnMouseDown",42,33);
        Mouse(pan,"OnMouseMove",142,33);
        Mouse(pan,"OnMouseUp",142,33);
        Check(fixture[0].Pan==100,"pan drag clamps right");
        Key(pan,Keys.PageDown);Check(fixture[0].Pan==90,"pan coarse keyboard step");
        Key(pan,Keys.Home);Check(fixture[0].Pan==0,"pan center reset");
        Key(pan,Keys.Left);Check(fixture[0].Pan==-1,"pan signed fine step");
        pan.AccessibilityObject.Value="-18";Check(fixture[0].Pan==-18,"accessible editable numeric value");
        gain.AccessibilityObject.Value="88";Check(fixture[0].Gain==88,"accessible gain value");
        ui.Toggle();
        using(var bitmap=new Bitmap(gain.Width,gain.Height)) {
            gain.DrawToBitmap(bitmap,new Rectangle(Point.Empty,bitmap.Size));
            Check(bitmap.GetPixel(gain.Width/2,35)!=bitmap.GetPixel(1,1),"fader geometry distinct");
        }
        ui.ResetMix(fixture,null);
        row=lanes.Controls.OfType<FlowLayoutPanel>().First();
        wave=row.Controls.OfType<Panel>().Single(p=>p.Name=="waveform");
        Application.DoEvents();
        Console.WriteLine("PASS DAW mixer fader and pan drag, keyboard, reset and accessible values with virtual playback");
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
