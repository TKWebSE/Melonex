using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

// Mixer strip: the existing integer percent model, not a simulated level meter.
sealed class StudioMixerControl : Control {
    readonly bool pan;
    int value;
    bool dragging,hover;
    Point origin;
    int originValue;
    internal event EventHandler ValueChanged;
    internal StudioMixerControl(bool isPan,int initial) {
        pan=isPan; value=Math.Clamp(initial,Minimum,Maximum);
        Size=new Size(pan?88:136,64); TabStop=true;
        AccessibleRole=AccessibleRole.Slider;
        AccessibleDescription=pan?"矢印キーで1、Pageキーで10、Homeで中央、F2で数値入力。ドラッグ、ダブルクリックで中央。"
            :"矢印キーで1、Pageキーで10、Homeで0、Endで200、F2で数値入力。ドラッグ、ダブルクリックで100。";
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|
            ControlStyles.ResizeRedraw|ControlStyles.Selectable|ControlStyles.StandardDoubleClick,true);
        var menu=new ContextMenuStrip();
        menu.Items.Add("数値を入力 (F2)",null,(s,e)=>EditValue());
        menu.Items.Add(pan?"中央に戻す":"100%に戻す",null,(s,e)=>Value=DefaultValue);
        ContextMenuStrip=menu;
    }
    int Minimum=>pan?-100:0;
    int Maximum=>pan?100:200;
    int DefaultValue=>pan?0:100;
    [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int Value {
        get=>value;
        set {
            int next=Math.Clamp(value,Minimum,Maximum);
            if(next==this.value) return;
            this.value=next; Invalidate();
            AccessibilityNotifyClients(AccessibleEvents.ValueChange,-1);
            ValueChanged?.Invoke(this,EventArgs.Empty);
        }
    }
    string Readout=>pan?(Value==0?"C":Value<0?$"L {Math.Abs(Value)}":$"R {Value}"):$"{Value}%";
    protected override AccessibleObject CreateAccessibilityInstance()=>new MixerAccessible(this);
    sealed class MixerAccessible : ControlAccessibleObject {
        readonly StudioMixerControl owner;
        internal MixerAccessible(StudioMixerControl owner):base(owner) {this.owner=owner;}
        public override string Value {
            get=>owner.Value.ToString(CultureInfo.InvariantCulture);
            set {
                if(int.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out int parsed))
                    owner.Value=parsed;
            }
        }
    }
    int P(int px)=>StudioTheme.Px(this,px);
    int RailLeft=>P(11);
    int RailRight=>Math.Max(RailLeft+1,Width-P(11));
    int RailY=>P(35);
    int ValueX(int v)=>RailLeft+(int)Math.Round((RailRight-RailLeft)*(v/200.0));
    void Drag(Point p) {
        if(pan) {
            if(p==origin) {Value=originValue;return;}
            double delta=(p.X-origin.X+origin.Y-p.Y)/(DeviceDpi/96.0);
            int next=Math.Clamp(originValue+(int)Math.Round(delta*1.5),Minimum,Maximum);
            Value=Math.Abs(next)<=2?0:next;
        } else Value=(int)Math.Round(200.0*(Math.Clamp(p.X,RailLeft,RailRight)-RailLeft)/(RailRight-RailLeft));
    }
    protected override bool IsInputKey(Keys keyData) {
        Keys key=keyData&Keys.KeyCode;
        return key is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown ||
            base.IsInputKey(keyData);
    }
    protected override void OnKeyDown(KeyEventArgs e) {
        if(!Enabled) {base.OnKeyDown(e);return;}
        switch(e.KeyCode) {
            case Keys.Left: case Keys.Down: Value--; break;
            case Keys.Right: case Keys.Up: Value++; break;
            case Keys.PageUp: Value+=10; break;
            case Keys.PageDown: Value-=10; break;
            case Keys.Home: Value=pan?0:Minimum; break;
            case Keys.End: Value=Maximum; break;
            case Keys.F2: EditValue(); break;
            default: base.OnKeyDown(e);return;
        }
        e.Handled=e.SuppressKeyPress=true;
    }
    protected override void OnMouseDown(MouseEventArgs e) {
        base.OnMouseDown(e);
        if(!Enabled||e.Button!=MouseButtons.Left||e.Clicks>1) return;
        Focus(); dragging=true; origin=e.Location;originValue=Value;Capture=true;
        if(!pan) Drag(e.Location);
        Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e) {base.OnMouseMove(e);if(dragging&&Capture) Drag(e.Location);}
    protected override void OnMouseUp(MouseEventArgs e) {
        if(e.Button==MouseButtons.Left&&dragging) {Drag(e.Location);dragging=false;Capture=false;Invalidate();}
        base.OnMouseUp(e);
    }
    protected override void OnMouseCaptureChanged(EventArgs e) {base.OnMouseCaptureChanged(e);if(!Capture) dragging=false;Invalidate();}
    protected override void OnMouseDoubleClick(MouseEventArgs e) {
        base.OnMouseDoubleClick(e);
        if(Enabled&&e.Button==MouseButtons.Left) {dragging=false;Capture=false;Value=DefaultValue;}
    }
    protected override void OnMouseEnter(EventArgs e) {base.OnMouseEnter(e);hover=true;Invalidate();}
    protected override void OnMouseLeave(EventArgs e) {base.OnMouseLeave(e);hover=false;Invalidate();}
    protected override void OnGotFocus(EventArgs e) {base.OnGotFocus(e);Invalidate();}
    protected override void OnLostFocus(EventArgs e) {base.OnLostFocus(e);Invalidate();}
    protected override void OnEnabledChanged(EventArgs e) {base.OnEnabledChanged(e);if(!Enabled) Capture=false;Invalidate();}
    protected override void Dispose(bool disposing) {
        if(disposing) ContextMenuStrip?.Dispose();
        base.Dispose(disposing);
    }
    void EditValue() {
        using var dialog=new Form{Text=pan?"パン (-100 ～ 100)":"音量 (0 ～ 200%)",
            BackColor=StudioTheme.Surface,ForeColor=StudioTheme.Text,ClientSize=new Size(280,108),
            AutoScaleMode=AutoScaleMode.Dpi,StartPosition=FormStartPosition.CenterParent,
            FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false};
        using var input=new TextBox{Location=new Point(12,12),Width=256,Text=Value.ToString(CultureInfo.InvariantCulture),
            BackColor=StudioTheme.Field,ForeColor=StudioTheme.Text,AccessibleName=AccessibleName};
        using var ok=new StudioButton{Text="適用",Location=new Point(12,58),Size=new Size(120,36)};
        using var cancel=new StudioButton{Text="キャンセル",Location=new Point(148,58),Size=new Size(120,36),DialogResult=DialogResult.Cancel};
        StudioTheme.Action(ok,true);StudioTheme.Action(cancel);
        ok.Click+=(s,e)=>{
            if(!int.TryParse(input.Text,NumberStyles.Integer,CultureInfo.InvariantCulture,out int parsed)||parsed<Minimum||parsed>Maximum) {
                MessageBox.Show(dialog,$"{Minimum} ～ {Maximum} の整数を入力してください。","DTM",MessageBoxButtons.OK,MessageBoxIcon.Information);
                input.SelectAll();input.Focus();return;
            }
            Value=parsed;dialog.DialogResult=DialogResult.OK;
        };
        dialog.Controls.AddRange(new Control[]{input,ok,cancel});
        dialog.AcceptButton=ok;dialog.CancelButton=cancel;dialog.ActiveControl=input;input.SelectAll();dialog.ShowDialog(FindForm());
    }
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;
        bool hc=SystemInformation.HighContrast;
        if(hc) g.Clear(SystemColors.Control);
        else StudioFlowPanel.PaintParentBackdrop(this,g);
        if(Width<P(30)||Height<P(50)) return;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        Color ink=Enabled?StudioTheme.Text:StudioTheme.DisabledText;
        Color secondary=Enabled?StudioTheme.Secondary:StudioTheme.DisabledText;
        Color accent=Enabled?StudioTheme.Accent:StudioTheme.DisabledText;
        Color edge=hc?SystemColors.WindowText:StudioTheme.ControlBorder;
        var caption=new Rectangle(P(4),0,Width-P(8),P(18));
        TextRenderer.DrawText(g,pan?"PAN":"VOL",Font,caption,secondary,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
        if(pan) {
            float cx=Width/2f,cy=P(34),r=P(12);
            var dial=new RectangleF(cx-r,cy-r,r*2,r*2);
            using var rail=new Pen(edge,P(1));
            var outer=RectangleF.Inflate(dial,P(3),P(3));
            g.DrawArc(rail,outer,135,270);
            using var mark=new Pen(accent,P(2)) {StartCap=LineCap.Round,EndCap=LineCap.Round};
            g.DrawLine(rail,cx,cy-r-P(5),cx,cy-r-P(2));
            if(Value!=0) g.DrawArc(mark,outer,270,(float)(1.35*Value));
            using var body=new LinearGradientBrush(dial,hc?SystemColors.ControlLight:dragging?Color.FromArgb(48,62,80):
                hover?Color.FromArgb(85,111,133):Color.FromArgb(59,80,101),hc?SystemColors.ControlDark:Color.FromArgb(19,30,45),90f);
            g.FillEllipse(body,dial);g.DrawEllipse(rail,dial);
            using var inner=new Pen(hc?SystemColors.WindowText:Color.FromArgb(110,168,194,218));
            g.DrawArc(inner,RectangleF.Inflate(dial,-P(2),-P(2)),190,150);
            double angle=(270+1.35*Value)*Math.PI/180;
            g.DrawLine(mark,cx+(float)(Math.Cos(angle)*r*.42),cy+(float)(Math.Sin(angle)*r*.42),
                cx+(float)(Math.Cos(angle)*r*.82),cy+(float)(Math.Sin(angle)*r*.82));
        } else {
            int left=RailLeft,right=RailRight,y=RailY,x=ValueX(Value);
            using var track=new Pen(StudioTheme.Field,P(6)){StartCap=LineCap.Round,EndCap=LineCap.Round};
            using var border=new Pen(edge,P(1));
            using var filled=new Pen(accent,P(3)){StartCap=LineCap.Round,EndCap=LineCap.Round};
            g.DrawLine(track,left,y,right,y);
            g.DrawLine(border,left,y-P(3),right,y-P(3));
            g.DrawLine(filled,left,y,x,y);
            for(int i=0;i<=4;i++) {
                int tick=left+(right-left)*i/4;
                g.DrawLine(border,tick,y+P(6),tick,y+P(i==2?11:8));
            }
            var thumb=new Rectangle(x-P(6),y-P(10),P(12),P(20));
            if(hc) {using var b=new SolidBrush(SystemColors.ControlLight);g.FillRectangle(b,thumb);g.DrawRectangle(border,thumb);}
            else StudioTheme.PaintGlassButton(g,thumb,StudioTheme.ButtonPalette(GlassButtonRole.Neutral,
                dragging?GlassButtonState.Pressed:hover?GlassButtonState.Hover:GlassButtonState.Normal),P(4),false);
            using var center=new Pen(ink,P(1));g.DrawLine(center,x-P(3),y,x+P(3),y);
        }
        var read=new Rectangle(P(4),P(48),Width-P(8),Math.Max(1,Height-P(48)));
        TextRenderer.DrawText(g,Readout,Font,read,ink,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
        if(Focused) {
            using var focus=new Pen(StudioTheme.Focus,P(1));
            using var ring=StudioTheme.Rounded(new RectangleF(1,1,Width-3,Height-3),P(5));
            g.DrawPath(focus,ring);
        }
    }
}
