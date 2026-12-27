using System;
using System.Drawing;
using System.Windows.Forms;

// DTM's semantic theme, independent of the audio engine and of external UI packages.
// Native controls keep keyboard navigation and their focus cues. System high contrast
// uses Windows colors instead of the custom charcoal scheme (reopen to apply changes).
static class StudioTheme {
    internal const int S4=4,S8=8,S12=12,S16=16,ControlHeight=36;
    static bool HighContrast => SystemInformation.HighContrast;
    static Color Token(int rgb,Color system) => HighContrast ? system : Color.FromArgb(
        (rgb>>16)&255,(rgb>>8)&255,rgb&255);

    internal static Color Canvas => Token(0x14171C,SystemColors.Window);
    internal static Color Surface => Token(0x1D2229,SystemColors.Control);
    internal static Color Raised => Token(0x292F38,SystemColors.Control);
    internal static Color DisabledSurface => Token(0x252A31,SystemColors.Control);
    internal static Color DisabledText => Token(0xB0B8C5,SystemColors.GrayText);
    internal static Color DisabledBorder => Token(0x46505D,SystemColors.ControlDark);
    internal static Color Field => Token(0x101319,SystemColors.Window);
    internal static Color Border => Token(0x3E4856,SystemColors.ControlDark);
    internal static Color ControlBorder => Token(0x7A8799,SystemColors.WindowText);
    internal static Color Text => Token(0xF4F6F9,SystemColors.WindowText);
    internal static Color Secondary => Token(0xB9C4D2,SystemColors.WindowText);
    internal static Color Accent => Token(0x76DFC5,SystemColors.Highlight);
    internal static Color Primary => Token(0x235D54,SystemColors.Highlight);
    internal static Color OnPrimary => Token(0xFFFFFF,SystemColors.HighlightText);
    internal static Color Hover => Token(0x3B4856,SystemColors.Control);
    internal static Color Pressed => Token(0x414D5B,SystemColors.ControlDark);
    internal static Color ActiveHover => Token(0x2D6C63,SystemColors.Highlight);
    internal static Color ActivePressed => Token(0x194840,SystemColors.Highlight);
    internal static Color Danger => Token(0xFFABB2,SystemColors.WindowText);
    internal static Color DangerSurface => Token(0x56323A,SystemColors.Control);
    internal static Color MonoWave => Token(0x8EBDFF,SystemColors.WindowText);
    internal static Color StereoWave => Token(0x76DFC5,SystemColors.WindowText);
    internal static Color Midi => Token(0xD2B6FA,SystemColors.WindowText);
    internal static Color Playhead => Token(0xFFD18A,SystemColors.WindowText);
    internal static int Px(Control c,int logical) => (int)Math.Ceiling(logical*(c.DeviceDpi/96.0));

    internal static void Action(Button button,bool primary=false,bool destructive=false) {
        button.UseVisualStyleBackColor=HighContrast;
        button.FlatStyle=HighContrast ? FlatStyle.System : FlatStyle.Flat;
        button.BackColor=primary ? Primary : destructive ? DangerSurface : Raised;
        button.ForeColor=HighContrast ? SystemColors.ControlText : primary ? OnPrimary : destructive ? Danger : Text;
        button.FlatAppearance.BorderSize=1;
        button.FlatAppearance.BorderColor=ControlBorder;
        button.FlatAppearance.MouseOverBackColor=primary ? ActiveHover : Hover;
        button.FlatAppearance.MouseDownBackColor=primary ? ActivePressed : Pressed;
        button.AccessibleName=button.Text;
        button.Margin=new Padding(S4);
    }

    internal static void Input(Control input,string name) {
        input.BackColor=Field;
        input.ForeColor=Text;
        input.AccessibleName=name;
        input.Margin=new Padding(S4);
        if(input is ComboBox combo && !HighContrast) {
            // WinForms' default DropDownList paints its face light even for dark field colors.
            // Color only its native draw-item surface; retain the dropdown, selection and keys.
            combo.DrawMode=DrawMode.OwnerDrawFixed;
            combo.DrawItem+=(o,e)=>{
                bool selected=(e.State&DrawItemState.Selected)!=0;
                var bg=selected ? Primary : Field;
                var fg=selected ? OnPrimary : Text;
                using var brush=new SolidBrush(bg);
                e.Graphics.FillRectangle(brush,e.Bounds);
                string text=e.Index>=0 ? combo.GetItemText(combo.Items[e.Index]) : combo.Text;
                TextRenderer.DrawText(e.Graphics,text,combo.Font,e.Bounds,fg,
                    TextFormatFlags.VerticalCenter|TextFormatFlags.Left|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
                if((e.State&DrawItemState.Focus)!=0) e.DrawFocusRectangle();
            };
        }
    }

    internal static Label Section(string text,Color color,int width) => new() {
        Text=text,AccessibleName=text,ForeColor=color,Width=width,Height=ControlHeight,
        TextAlign=ContentAlignment.MiddleLeft,Margin=new Padding(S4),AutoEllipsis=true
    };

    // Flow layout wraps onto more rows if display scaling or the window width requires it.
    // Derive the strip height from the controls' actual (already scaled) sizes. No controls
    // disappear on a narrow strip, and keyboard/tab order follows the existing button order.
    internal static void Strip(FlowLayoutPanel panel,string name,Color labelColor,int labelWidth=100) {
        panel.Name=name;
        panel.BackColor=Surface;
        panel.ForeColor=Text;
        panel.Dock=DockStyle.Top;
        panel.Padding=new Padding(S8,S4,S8,S4);
        panel.WrapContents=true;
        panel.FlowDirection=FlowDirection.LeftToRight;
        panel.Controls.Add(Section(name,labelColor,labelWidth));
        bool fitting=false;
        panel.Layout+=(o,e)=>{
            if(fitting) return;
            fitting=true;
            try { FitStrip(panel); } finally { fitting=false; }
        };
    }

    static void FitStrip(FlowLayoutPanel panel) {
        int available=panel.ClientSize.Width-panel.Padding.Horizontal;
        if(available<=0) return;
        // Keep the transport label and both transport buttons together. If the project
        // strip does not fit, break after export rather than orphaning the play button.
        if(panel.Name=="プロジェクト") {
            Control boundary=null;
            int totalWidth=0;
            foreach(Control child in panel.Controls) {
                totalWidth+=child.Width+child.Margin.Horizontal;
                if(child.Text=="WAV 出力") boundary=child;
            }
            if(boundary!=null) {
                bool wrap=totalWidth>available;
                if(panel.GetFlowBreak(boundary)!=wrap) panel.SetFlowBreak(boundary,wrap);
            }
        }
        int used=0,line=0,total=panel.Padding.Vertical;
        foreach(Control child in panel.Controls) {
            int width=child.Width+child.Margin.Horizontal,height=child.Height+child.Margin.Vertical;
            if(used>0 && used+width>available) { total+=line; used=0; line=0; }
            used+=width;
            line=Math.Max(line,height);
            if(panel.GetFlowBreak(child)) { total+=line; used=0; line=0; }
        }
        total+=line;
        if(panel.Height!=total) panel.Height=total;
    }

    internal static void PaintWave(Graphics g, Rectangle bounds, int[] peaks,int frame,int length,bool stereo) {
        int width=bounds.Width,height=bounds.Height;
        if(width<2 || height<2 || length<=0) return;
        int middle=height/2,amplitude=Math.Max(1,middle-Math.Max(4,height/8));
        using var grid=new Pen(Border);
        using var edge=new Pen(ControlBorder);
        using var trace=new Pen(stereo ? StereoWave : MonoWave,Math.Max(1f,(float)width/peaks.Length*.70f));
        using var cursor=new Pen(Playhead);
        for(int i=1;i<4;i++) {
            int x=(width-1)*i/4;
            g.DrawLine(grid,x,1,x,height-2);
        }
        g.DrawLine(grid,1,middle,width-2,middle);
        for(int i=0;i<peaks.Length;i++) if(peaks[i]>0) {
            int x=(int)((long)i*(width-1)/(peaks.Length-1));
            int a=(int)(amplitude*Math.Sqrt(peaks[i]/32768.0));
            g.DrawLine(trace,x,middle-a,x,middle+a);
        }
        g.DrawRectangle(edge,0,0,width-1,height-1);
        int head=(int)(Math.Clamp((long)frame,0,length)*(width-1)/length);
        g.DrawLine(cursor,head,1,head,height-2);
    }

    internal static int FrameAt(int x,int width,int length) {
        if(width<=1 || length<=0) return 0;
        return (int)(Math.Clamp((long)x,0,width-1)*length/(width-1));
    }
}

// WinForms' default flat disabled text is nearly invisible on charcoal. Draw a
// disabled label with a muted but readable token; the native button is still
// disabled, not clickable, not focusable, and exposes the same accessibility state.
sealed class StudioButton : Button {
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);
        if(Enabled || SystemInformation.HighContrast || ClientSize.Width<2 || ClientSize.Height<2) return;
        using var background=new SolidBrush(StudioTheme.DisabledSurface);
        using var border=new Pen(StudioTheme.DisabledBorder);
        e.Graphics.FillRectangle(background,ClientRectangle);
        e.Graphics.DrawRectangle(border,0,0,ClientSize.Width-1,ClientSize.Height-1);
        TextRenderer.DrawText(e.Graphics,Text,Font,ClientRectangle,StudioTheme.DisabledText,
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
    }
}
