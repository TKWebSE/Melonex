using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.ComponentModel;
using System.Windows.Forms;

// DTM's semantic theme, independent of the audio engine and of external UI packages.
// Native controls keep keyboard navigation and their focus cues. System high contrast
// uses Windows colors instead of the custom glass scheme (reopen to apply changes).
static class StudioTheme {
    internal const int S4=4,S8=8,S12=12,S16=16,ControlHeight=36;
    static bool HighContrast => SystemInformation.HighContrast;
    static Color Token(int rgb,Color system) => HighContrast ? system : Color.FromArgb(
        (rgb>>16)&255,(rgb>>8)&255,rgb&255);

    internal static Color Canvas => Token(0x101724,SystemColors.Window);
    internal static Color Surface => Token(0x1B2638,SystemColors.Control);
    internal static Color Raised => Token(0x29384F,SystemColors.Control);
    internal static Color DisabledSurface => Token(0x1D2738,SystemColors.Control);
    internal static Color DisabledText => Token(0xB9C5D4,SystemColors.GrayText);
    internal static Color DisabledBorder => Token(0x50617A,SystemColors.ControlDark);
    internal static Color Field => Token(0x101824,SystemColors.Window);
    internal static Color Border => Token(0x35465F,SystemColors.ControlDark);
    internal static Color ControlBorder => Token(0x91A9C4,SystemColors.WindowText);
    internal static Color Text => Token(0xF4F7FC,SystemColors.WindowText);
    internal static Color Secondary => Token(0xBAC9DB,SystemColors.WindowText);
    internal static Color Accent => Token(0x76DFC5,SystemColors.Highlight);
    internal static Color Primary => Token(0x225F70,SystemColors.Highlight);
    internal static Color OnPrimary => Token(0xFFFFFF,SystemColors.HighlightText);
    internal static Color Hover => Token(0x3D5974,SystemColors.Control);
    internal static Color Pressed => Token(0x283D56,SystemColors.ControlDark);
    internal static Color ActiveHover => Token(0x286777,SystemColors.Highlight);
    internal static Color ActivePressed => Token(0x184152,SystemColors.Highlight);
    internal static Color Danger => Token(0xFFD0DA,SystemColors.WindowText);
    internal static Color DangerSurface => Token(0x693F51,SystemColors.Control);
    internal static Color MonoWave => Token(0x8EBDFF,SystemColors.WindowText);
    internal static Color StereoWave => Token(0x76DFC5,SystemColors.WindowText);
    internal static Color Midi => Token(0xD2B6FA,SystemColors.WindowText);
    internal static Color Focus => Token(0xB8E4FF,SystemColors.Highlight);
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
        if(button is StudioButton glass) glass.Role=primary ? GlassButtonRole.Primary :
            destructive ? GlassButtonRole.Danger : GlassButtonRole.Neutral;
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
                if(e.Bounds.Width>0 && e.Bounds.Height>0) {
                    using var brush=new LinearGradientBrush(e.Bounds,
                        selected ? ActiveHover : Color.FromArgb(39,53,75),bg,90f);
                    e.Graphics.FillRectangle(brush,e.Bounds);
                }
                string text=e.Index>=0 ? combo.GetItemText(combo.Items[e.Index]) : combo.Text;
                TextRenderer.DrawText(e.Graphics,text,combo.Font,e.Bounds,fg,
                    TextFormatFlags.VerticalCenter|TextFormatFlags.Left|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
                if((e.State&DrawItemState.Focus)!=0) e.DrawFocusRectangle();
            };
        }
    }

    internal static Label Section(string text,Color color,int width) => new() {
        Text=text,AccessibleName=text,ForeColor=color,BackColor=HighContrast ? Surface : Color.Transparent,
        Width=width,Height=ControlHeight,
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

    // App-local compositing only: the canvas is drawn first, then translucent glass
    // tints and specular edges are layered over it. No Win32 window transparency,
    // screen capture, GPU blur, or continuous animation is used.
    internal static void PaintAmbient(Graphics g,Rectangle bounds) {
        if(bounds.Width<=0 || bounds.Height<=0) return;
        using(var backdrop=new LinearGradientBrush(bounds,Color.FromArgb(15,25,43),Color.FromArgb(26,19,39),35f))
            g.FillRectangle(backdrop,bounds);
        Glow(g,new RectangleF(bounds.Left-bounds.Width*.34f,bounds.Top-bounds.Height*.70f,
            bounds.Width*1.06f,bounds.Height*1.85f),Color.FromArgb(54,154,219),62);
        Glow(g,new RectangleF(bounds.Left+bounds.Width*.40f,bounds.Top-bounds.Height*.25f,
            bounds.Width*.92f,bounds.Height*1.55f),Color.FromArgb(147,96,219),59);
    }

    static void Glow(Graphics g,RectangleF ellipse,Color hue,int alpha) {
        if(ellipse.Width<1 || ellipse.Height<1) return;
        using var path=new GraphicsPath();
        path.AddEllipse(ellipse);
        using var tint=new PathGradientBrush(path) {
            CenterColor=Color.FromArgb(alpha,hue),SurroundColors=new[]{Color.FromArgb(0,hue)}
        };
        g.FillPath(tint,path);
    }

    internal static GraphicsPath Rounded(RectangleF r,float radius) {
        var path=new GraphicsPath();
        float d=Math.Min(radius*2,Math.Min(r.Width,r.Height));
        if(d<1) { path.AddRectangle(r); return path; }
        path.AddArc(r.Left,r.Top,d,d,180,90);
        path.AddArc(r.Right-d,r.Top,d,d,270,90);
        path.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);
        path.AddArc(r.Left,r.Bottom-d,d,d,90,90);
        path.CloseFigure();
        return path;
    }

    internal static Color MixColor(Color a,Color b,double amount) => Color.FromArgb(
        (int)Math.Round(a.R+(b.R-a.R)*amount),(int)Math.Round(a.G+(b.G-a.G)*amount),
        (int)Math.Round(a.B+(b.B-a.B)*amount));

    internal static void PaintPane(Graphics g,Rectangle bounds,GlassPaneRole role,int radius) {
        if(bounds.Width<4 || bounds.Height<4) return;
        var state=g.Save();
        try {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            bool card=role==GlassPaneRole.Card;
            var r=new RectangleF(bounds.Left+1,bounds.Top+1,bounds.Width-3,bounds.Height-3);
            using var shape=Rounded(r,card ? radius : 0);
            // The tint really alpha-composites against the already painted parent.
            using var fill=new LinearGradientBrush(r,
                card ? Color.FromArgb(160,45,60,87) : Color.FromArgb(195,36,51,73),
                card ? Color.FromArgb(210,23,31,48) : Color.FromArgb(218,24,31,49),90f);
            g.FillPath(fill,shape);
            using var borderBrush=new LinearGradientBrush(r,Color.FromArgb(150,132,175,215),
                Color.FromArgb(80,64,78,114),90f);
            using var border=new Pen(borderBrush,1);
            g.DrawPath(border,shape);
            if(card) {
                using var top=new Pen(Color.FromArgb(90,184,222,248));
                g.DrawLine(top,r.Left+radius,r.Top+1,r.Right-radius,r.Top+1);
            }
        } finally { g.Restore(state); }
    }

    internal static GlassPalette ButtonPalette(GlassButtonRole role,GlassButtonState state) {
        static Color C(int rgb)=>Color.FromArgb(rgb>>16&255,rgb>>8&255,rgb&255);
        if(state==GlassButtonState.Disabled) return new(C(0x29354C),C(0x1A2133),C(0x50617A),DisabledText);
        if(role==GlassButtonRole.Danger) return state switch {
            GlassButtonState.Hover=>new(C(0x714354),C(0x40283C),C(0xE6A3B8),Danger),
            GlassButtonState.Pressed=>new(C(0x40283C),C(0x593345),C(0xF0A6BC),Danger),
            _=>new(C(0x693F51),C(0x30243A),C(0xC889A1),Danger)
        };
        if(role==GlassButtonRole.Primary) return state switch {
            GlassButtonState.Hover=>new(C(0x286777),C(0x1A3D59),C(0xA7F3F3),OnPrimary),
            GlassButtonState.Pressed=>new(C(0x184152),C(0x275F70),C(0xA7F3F3),OnPrimary),
            GlassButtonState.Active=>new(C(0x265E73),C(0x204A63),C(0x8DECDD),OnPrimary),
            _=>new(C(0x225F70),C(0x16354E),C(0x7AC6D2),OnPrimary)
        };
        return state switch {
            GlassButtonState.Hover=>new(C(0x3D5974),C(0x25374F),C(0xB1D6F5),Text),
            GlassButtonState.Pressed=>new(C(0x283D56),C(0x3B526C),C(0x96C8EC),Text),
            _=>new(C(0x3B526C),C(0x1D293D),C(0x91B3D2),Text)
        };
    }

    internal static void PaintGlassButton(Graphics g,Rectangle bounds,GlassPalette palette,int radius,bool focused) {
        if(bounds.Width<5 || bounds.Height<5) return;
        var state=g.Save();
        try {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            var r=new RectangleF(bounds.Left+1,bounds.Top+1,bounds.Width-3,bounds.Height-3);
            using var shape=Rounded(r,radius);
            using(var fill=new LinearGradientBrush(r,palette.Top,palette.Bottom,90f)) {
                // A gentle, shallow specular transition breaks the flat fill.
                fill.InterpolationColors=new ColorBlend {
                    Positions=new[]{0f,.43f,.47f,1f},
                    Colors=new[]{palette.Top,MixColor(palette.Top,palette.Bottom,.30),
                        MixColor(palette.Top,palette.Bottom,.55),palette.Bottom}
                };
                g.FillPath(fill,shape);
            }
            var clipped=g.Save();
            g.SetClip(shape,CombineMode.Intersect);
            var reflection=new RectangleF(r.X,r.Y,r.Width,Math.Max(1,r.Height*.46f));
            using(var gloss=new LinearGradientBrush(reflection,Color.FromArgb(18,Color.White),
                Color.FromArgb(0,Color.White),90f)) g.FillRectangle(gloss,reflection);
            g.Restore(clipped);
            using var edgeBrush=new LinearGradientBrush(r,palette.Edge,
                MixColor(palette.Edge,palette.Bottom,.66),90f);
            using var border=new Pen(edgeBrush,1);
            g.DrawPath(border,shape);
            using var shine=new Pen(Color.FromArgb(118,Color.White));
            g.DrawLine(shine,r.Left+radius,r.Top+1.5f,r.Right-radius,r.Top+1.5f);
            if(focused) {
                var inset=RectangleF.Inflate(r,-2,-2);
                if(inset.Width>1 && inset.Height>1) {
                    using var focusPath=Rounded(inset,Math.Max(1,radius-2));
                    using var pen=new Pen(Focus,2);
                    g.DrawPath(pen,focusPath);
                }
            }
        } finally { g.Restore(state); }
    }

    internal static int FrameAt(int x,int width,int length) {
        if(width<=1 || length<=0) return 0;
        return (int)(Math.Clamp((long)x,0,width-1)*length/(width-1));
    }
}


enum GlassPaneRole { Canvas, Strip, Card }
enum GlassButtonRole { Neutral, Primary, Danger }
enum GlassButtonState { Normal, Hover, Pressed, Active, Disabled }
readonly record struct GlassPalette(Color Top,Color Bottom,Color Edge,Color Ink);

// Paint only when a native control is invalidated. The app's own parent surface is
// recomposited in child coordinates so rounded corners do not expose flat rectangles.
sealed class StudioFlowPanel : FlowLayoutPanel {
    [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal GlassPaneRole Role {get;set;}=GlassPaneRole.Strip;
    internal StudioFlowPanel() {
        SetStyle(ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
    }
    internal void PaintBackdrop(Graphics g) {
        var bounds=ClientRectangle;
        if(bounds.Width<=0 || bounds.Height<=0) return;
        if(SystemInformation.HighContrast) {
            using var brush=new SolidBrush(BackColor);
            g.FillRectangle(brush,bounds);
            return;
        }
        if(Role==GlassPaneRole.Canvas) StudioTheme.PaintAmbient(g,bounds);
        else {
            PaintParentBackdrop(this,g);
            StudioTheme.PaintPane(g,bounds,Role,StudioTheme.Px(this,10));
        }
    }
    internal static void PaintParentBackdrop(Control child,Graphics g) {
        if(child.Parent is StudioFlowPanel glass) {
            var state=g.Save();
            try {
                g.TranslateTransform(-child.Left,-child.Top);
                glass.PaintBackdrop(g);
            } finally { g.Restore(state); }
        } else StudioTheme.PaintAmbient(g,child.ClientRectangle);
    }
    protected override void OnPaintBackground(PaintEventArgs e) {
        if(SystemInformation.HighContrast) base.OnPaintBackground(e);
        else PaintBackdrop(e.Graphics);
    }
}

sealed class StudioButton : Button {
    [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal GlassButtonRole Role {get;set;}
    bool hover,pressed,active;
    [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Active {
        get=>active;
        set { if(active!=value) { active=value; Invalidate(); } }
    }
    internal StudioButton() {
        SetStyle(ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
    }
    internal GlassButtonState VisualState=>!Enabled ? GlassButtonState.Disabled :
        pressed ? GlassButtonState.Pressed : hover ? GlassButtonState.Hover :
        Active ? GlassButtonState.Active : GlassButtonState.Normal;

    protected override void OnMouseEnter(EventArgs e) {base.OnMouseEnter(e); hover=true; Invalidate();}
    protected override void OnMouseLeave(EventArgs e) {base.OnMouseLeave(e); hover=false; pressed=false; Invalidate();}
    protected override void OnMouseDown(MouseEventArgs e) {
        base.OnMouseDown(e);
        if(e.Button==MouseButtons.Left && Enabled) { pressed=true; Invalidate(); }
    }
    protected override void OnMouseUp(MouseEventArgs e) {
        pressed=false; Invalidate(); base.OnMouseUp(e);
    }
    protected override void OnKeyDown(KeyEventArgs e) {
        if(Enabled && (e.KeyCode==Keys.Space || e.KeyCode==Keys.Enter)) {pressed=true; Invalidate();}
        base.OnKeyDown(e);
    }
    protected override void OnKeyUp(KeyEventArgs e) {
        pressed=false; Invalidate(); base.OnKeyUp(e);
    }
    protected override void OnGotFocus(EventArgs e) {base.OnGotFocus(e); Invalidate();}
    protected override void OnLostFocus(EventArgs e) {base.OnLostFocus(e); pressed=false; Invalidate();}
    protected override void OnEnabledChanged(EventArgs e) {
        base.OnEnabledChanged(e); if(!Enabled) pressed=false; Invalidate();
    }
    protected override void OnPaintBackground(PaintEventArgs e) {
        if(SystemInformation.HighContrast) base.OnPaintBackground(e);
        // The full button and its parent backdrop are painted together in OnPaint.
    }
    protected override void OnPaint(PaintEventArgs e) {
        if(SystemInformation.HighContrast) { base.OnPaint(e); return; }
        StudioFlowPanel.PaintParentBackdrop(this,e.Graphics);
        var palette=StudioTheme.ButtonPalette(Role,VisualState);
        StudioTheme.PaintGlassButton(e.Graphics,ClientRectangle,palette,StudioTheme.Px(this,7),Focused);
        string caption=Text=="再生 / 停止" ? (Active?"■  停止":"▶  再生") : Text=="先頭"?"|◀  先頭":Text=="録音…"?"●  録音…":Text;
        TextRenderer.DrawText(e.Graphics,caption,Font,ClientRectangle,palette.Ink,
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
    }
}

sealed class StudioGlassCheckBox : CheckBox {
    bool hover;
    internal StudioGlassCheckBox() { SetStyle(ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true); }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e);hover=true;Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e);hover=false;Invalidate(); }
    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e);Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e);Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e);Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e);Invalidate(); }
    protected override void OnPaint(PaintEventArgs e) {
        if(SystemInformation.HighContrast) {base.OnPaint(e);return;}
        StudioFlowPanel.PaintParentBackdrop(this,e.Graphics);
        int size=Math.Min(StudioTheme.Px(this,18),ClientSize.Height-2);
        if(size<5) return;
        var box=new Rectangle(0,(ClientSize.Height-size)/2,size,size);
        var palette=StudioTheme.ButtonPalette(Checked ? GlassButtonRole.Primary : GlassButtonRole.Neutral,
            !Enabled ? GlassButtonState.Disabled : hover ? GlassButtonState.Hover :
            Checked ? GlassButtonState.Active : GlassButtonState.Normal);
        StudioTheme.PaintGlassButton(e.Graphics,box,palette,StudioTheme.Px(this,3),Focused);
        if(Checked) {
            using var pen=new Pen(Enabled ? StudioTheme.Text : StudioTheme.DisabledText,
                Math.Max(1.5f,StudioTheme.Px(this,2))) {StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
            var state=e.Graphics.Save();
            try {
                e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
                e.Graphics.DrawLines(pen,new[]{new PointF(box.Left+size*.24f,box.Top+size*.50f),
                    new PointF(box.Left+size*.43f,box.Top+size*.69f),
                    new PointF(box.Left+size*.75f,box.Top+size*.31f)});
            } finally {e.Graphics.Restore(state);}
        }
        int left=size+StudioTheme.Px(this,4);
        var label=new Rectangle(left,0,Math.Max(0,ClientSize.Width-left),ClientSize.Height);
        TextRenderer.DrawText(e.Graphics,Text,Font,label,Enabled ? StudioTheme.Text : StudioTheme.DisabledText,
            TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
    }
}

sealed class StudioGlassLabel : Label {
    [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Header {get;set;}
    internal StudioGlassLabel() { SetStyle(ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true); }
    protected override void OnPaintBackground(PaintEventArgs e) {
        if(SystemInformation.HighContrast) base.OnPaintBackground(e);
        else {
            if(Header) StudioTheme.PaintAmbient(e.Graphics,ClientRectangle);
            else {
                using var baseLayer=new SolidBrush(StudioTheme.Surface);
                e.Graphics.FillRectangle(baseLayer,ClientRectangle);
                StudioTheme.PaintPane(e.Graphics,ClientRectangle,GlassPaneRole.Strip,0);
            }
        }
    }
}
