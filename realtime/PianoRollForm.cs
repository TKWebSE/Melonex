using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Dtm.MidiDomain;

// Single existing MIDI track. Editing is isolated until Apply; no device or voice
// starts here. The application's normal playback and DTM2 pipeline own sound.
internal sealed class PianoRollForm : Form {
    const int Steps=16,Rows=24;
    readonly List<Note> draft;
    readonly Note[] original;
    readonly Action<Note[]> commit;
    readonly int barTicks;
    readonly NumericUpDown page=new(){Minimum=1,Width=88};
    readonly NumericUpDown lowest=new(){Minimum=0,Maximum=104,Value=48,Width=58};
    readonly NumericUpDown channel=new(){Minimum=1,Maximum=16,Value=1,Width=52};
    readonly NumericUpDown velocity=new(){Minimum=1,Maximum=127,Value=96,Width=60};
    readonly NumericUpDown length=new(){Minimum=1,Maximum=16,Value=1,Width=52};
    readonly Label status=new(){AutoSize=true,ForeColor=Theme.TextDim};
    readonly DataGridView grid=new(){Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,
        AllowUserToDeleteRows=false,AllowUserToResizeRows=false,AllowUserToOrderColumns=false,
        MultiSelect=false,SelectionMode=DataGridViewSelectionMode.CellSelect,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,
        RowHeadersWidth=76,BackgroundColor=Theme.Base,GridColor=Theme.Stroke,EnableHeadersVisualStyles=false};
    internal PianoRollForm(TempoMap tempo,Meter meter,Note[] notes,Action<Note[]> apply) {
        barTicks=meter.TicksPerBar(tempo.Ppq);
        original=(Note[])notes.Clone();draft=new(original);commit=apply;
        Text=Theme.AppName+" · MIDI 1 ピアノロール";BackColor=Theme.Base;ForeColor=Theme.Text;Font=Theme.Ui;
        StartPosition=FormStartPosition.CenterParent;ClientSize=new Size(1100,680);MinimumSize=new Size(780,480);
        page.Maximum=Math.Max(1,(int.MaxValue/barTicks));length.Maximum=Steps;
        var controls=new FlowLayoutPanel{Dock=DockStyle.Top,Height=58,WrapContents=true,BackColor=Theme.BaseTop,Padding=new Padding(8)};
        void Field(string caption,Control item) {controls.Controls.Add(new Label{Text=caption,AutoSize=true,ForeColor=Theme.Text,Margin=new Padding(4,6,0,0)});controls.Controls.Add(item);}
        Field("小節",page);Field("最低音",lowest);Field("Ch",channel);Field("長さ(セル)",length);Field("強さ",velocity);
        var footer=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=52,WrapContents=false,BackColor=Theme.BaseTop,Padding=new Padding(8)};
        var applyButton=new GlassButton{Text="適用",Primary=true};applyButton.Fit();
        var cancel=new GlassButton{Text="取消"};cancel.Fit();
        applyButton.Click+=(_,_)=>{try{ApplyDraft();DialogResult=DialogResult.OK;Close();}catch(Exception ex){status.Text="適用できません："+ex.Message;}};
        cancel.Click+=(_,_)=>{DialogResult=DialogResult.Cancel;Close();};
        footer.Controls.AddRange(new Control[]{applyButton,cancel,status});
        CancelButton=cancel;
        grid.DefaultCellStyle.BackColor=Theme.Base;grid.DefaultCellStyle.ForeColor=Theme.Text;
        grid.DefaultCellStyle.SelectionBackColor=Theme.Hover;grid.DefaultCellStyle.SelectionForeColor=Theme.Text;
        grid.ColumnHeadersDefaultCellStyle.BackColor=Theme.BaseTop;grid.ColumnHeadersDefaultCellStyle.ForeColor=Theme.Text;
        grid.RowHeadersDefaultCellStyle.BackColor=Theme.BaseTop;grid.RowHeadersDefaultCellStyle.ForeColor=Theme.Text;
        grid.RowTemplate.Height=21;
        for(int c=0;c<Steps;c++)grid.Columns.Add("s"+c,(c+1).ToString());
        grid.Rows.Add(Rows);
        foreach(var selector in new[]{page,lowest,channel})selector.ValueChanged+=(_,_)=>RefreshGrid();
        grid.CellClick+=(_,e)=>{if(e.RowIndex>=0&&e.ColumnIndex>=0)Change(e.RowIndex,e.ColumnIndex);};
        grid.KeyDown+=(_,e)=>{if((e.KeyCode==Keys.Space||e.KeyCode==Keys.Delete)&&grid.CurrentCell!=null){
            e.Handled=true;e.SuppressKeyPress=true;Change(grid.CurrentCell.RowIndex,grid.CurrentCell.ColumnIndex,e.KeyCode==Keys.Delete);}};
        Controls.AddRange(new Control[]{grid,footer,controls});RefreshGrid();
    }
    int Boundary(int step) => checked(((int)page.Value-1)*barTicks+(int)((long)step*barTicks/Steps));
    int Pitch(int row) => (int)lowest.Value+Rows-1-row;
    Note Hit(int row,int col) {int pitch=Pitch(row),a=Boundary(col),b=Boundary(col+1);
        if(b<=a)return null;
        return draft.FirstOrDefault(n=>n.Channel==(int)channel.Value-1&&n.Pitch==pitch&&n.StartTick<b&&n.EndTick>a);}
    static string PitchName(int pitch) {string[] names={"C","C♯","D","D♯","E","F","F♯","G","G♯","A","A♯","B"};return names[pitch%12]+(pitch/12-1);}
    void RefreshGrid() {
        for(int r=0;r<Rows;r++) {
            int p=Pitch(r),key=p%12;bool black=key is 1 or 3 or 6 or 8 or 10;
            grid.Rows[r].HeaderCell.Value=PitchName(p);
            grid.Rows[r].HeaderCell.Style.BackColor=black?Theme.Base:Theme.Card;
            for(int c=0;c<Steps;c++){var cell=grid.Rows[r].Cells[c];var note=Hit(r,c);
                cell.Value=note!=null?"●":null;
                cell.Style.BackColor=note!=null?Theme.Accent: black?Theme.Base:Theme.Card;
                cell.Style.ForeColor=note!=null?Color.Black:Theme.Text;
            }
        }
        status.Text=draft.Count+" 音 · クリック/Spaceで追加・削除、適用してから通常再生";
    }
    void Change(int row,int col,bool deleteOnly=false){try{ToggleCell(row,col,deleteOnly);RefreshGrid();}catch(Exception ex){status.Text=ex.Message;}}
    internal void ToggleCell(int row,int col,bool deleteOnly=false) {
        if(row<0||row>=Rows||col<0||col>=Steps)throw new ArgumentOutOfRangeException();
        var hit=Hit(row,col);if(hit!=null){draft.Remove(hit);return;}if(deleteOnly)return;
        int start=Boundary(col),end=Boundary(Math.Min(Steps,col+(int)length.Value));
        if(end<=start)throw new InvalidOperationException("この小節の分解能では入力できません。");
        int pitch=Pitch(row),ch=(int)channel.Value-1;
        if(draft.Any(n=>n.Pitch==pitch&&n.Channel==ch&&n.StartTick<end&&n.EndTick>start))throw new InvalidOperationException("同じ音が重なります。");
        if(draft.Count>=65536)throw new InvalidOperationException("MIDIノートの上限です。");
        draft.Add(new Note(pitch,(int)velocity.Value,start,end-start,ch));
    }
    internal void ApplyDraft() {if(!draft.SequenceEqual(original))commit(draft.ToArray());}
}

internal sealed class MidiSummaryLane : Control {
    readonly Note[] notes;readonly TempoMap tempo;readonly int frames;
    internal MidiSummaryLane(Note[] notes,TempoMap tempo,int frames) {
        this.notes=notes;this.tempo=tempo;this.frames=Math.Max(1,frames);
        Height=Lanes.RowHeight;Margin=new Padding(0,0,0,Theme.Gap);Cursor=Cursors.Hand;DoubleBuffered=true;
        AccessibleName="MIDI 1 ピアノロール";AccessibleRole=AccessibleRole.PushButton;
        TabStop=true;KeyDown+=(o,e)=>{if(e.KeyCode==Keys.Enter||e.KeyCode==Keys.Space){e.Handled=true;e.SuppressKeyPress=true;OnClick(EventArgs.Empty);}};
    }
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);var g=e.Graphics;g.Clear(Theme.Lane);
        using var split=new Pen(Theme.Stroke);g.DrawLine(split,Lanes.Header,0,Lanes.Header,Height);
        Theme.Label(g,"MIDI 1  ·  内蔵音源",Theme.Bold,new Rectangle(12,8,Lanes.Header-20,26),Theme.Text,TextFormatFlags.Left);
        Theme.Label(g,notes.Length+" 音 · クリックでピアノロール",Theme.Small,new Rectangle(12,40,Lanes.Header-20,25),Theme.TextDim,TextFormatFlags.Left);
        var area=new Rectangle(Lanes.Header+1,8,Math.Max(1,Width-Lanes.Header-8),Height-16);
        using var brush=new SolidBrush(Theme.Accent);
        if(notes.Length==0) Theme.Label(g,"ここから音符を入力",Theme.Small,area,Theme.TextDim,TextFormatFlags.VerticalCenter|TextFormatFlags.HorizontalCenter);
        else foreach(var note in notes) {
            int x=area.X+(int)(tempo.TickToFrame(note.StartTick)*(double)area.Width/frames);
            int end=area.X+(int)(tempo.TickToFrame(note.EndTick)*(double)area.Width/frames);
            int y=area.Y+(127-note.Pitch)*Math.Max(1,area.Height-4)/128;
            if(x<area.Right)g.FillRectangle(brush,x,y,Math.Max(2,Math.Min(area.Right,end)-x),3);
        }
        if(Focused)ControlPaint.DrawFocusRectangle(g,ClientRectangle);
    }
}
