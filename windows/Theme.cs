using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Collections.Generic;

static class UI {
    public static readonly Color Paper=Color.FromArgb(245,247,244), Ink=Color.FromArgb(23,62,50), Muted=Color.FromArgb(108,124,115), Soft=Color.FromArgb(230,237,230), Accent=Color.FromArgb(191,244,207);
    public static readonly Image Logo=Image.FromStream(Assembly.GetExecutingAssembly().GetManifestResourceStream("app.png"));
    public static readonly Icon Icon=new Icon(Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"));
    public static GraphicsPath Round(RectangleF r,float radius){
        var p=new GraphicsPath();float d=Math.Min(radius*2,Math.Min(r.Width,r.Height));
        p.AddArc(r.X,r.Y,d,d,180,90);p.AddArc(r.Right-d,r.Y,d,d,270,90);p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);p.AddArc(r.X,r.Bottom-d,d,d,90,90);p.CloseFigure();return p;
    }
    public static void Fill(Graphics g,RectangleF r,Color color,int radius){using(var p=Round(r,radius))using(var b=new SolidBrush(color))g.FillPath(b,p);}
    public static Label Text(string text,int size=10,bool bold=false){return new Label {Text=text,Font=new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular),ForeColor=bold?Ink:Muted,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft};}
    public static void Glyph(Graphics g,string icon,Rectangle r,Color color){
        float x=r.X+r.Width/2f,y=r.Y+r.Height/2f;
        using(var p=new Pen(color,1.7f)){p.StartCap=p.EndCap=LineCap.Round;p.LineJoin=LineJoin.Round;
            if(icon=="close"){g.DrawLine(p,x-4,y-4,x+4,y+4);g.DrawLine(p,x+4,y-4,x-4,y+4);}
            if(icon=="minus")g.DrawLine(p,x-5,y,x+5,y);
            if(icon=="plus"){g.DrawLine(p,x-5,y,x+5,y);g.DrawLine(p,x,y-5,x,y+5);}
            if(icon=="chevron")g.DrawLines(p,new[]{new PointF(x-4,y-2),new PointF(x,y+2),new PointF(x+4,y-2)});
            if(icon=="settings"){g.DrawEllipse(p,x-6,y-6,12,12);g.DrawEllipse(p,x-2,y-2,4,4);for(int i=0;i<8;i++){double a=i*Math.PI/4;g.DrawLine(p,x+(float)Math.Cos(a)*6,y+(float)Math.Sin(a)*6,x+(float)Math.Cos(a)*9,y+(float)Math.Sin(a)*9);}}
        }
    }
    public static void Error(IWin32Window owner,string message){using(var d=new Dialog("Не получилось",message,false))d.ShowDialog(owner);}
    public static bool Confirm(IWin32Window owner,string message){using(var d=new Dialog("Удалить устройство?",message,true))return d.ShowDialog(owner)==DialogResult.OK;}
}
class UiButton : Button {
    public bool Primary;public string Glyph;
    bool hover,pressed;
    public UiButton(){SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;Font=new Font("Segoe UI",10);Cursor=Cursors.Hand;Size=new Size(110,38);}
    protected override void OnMouseEnter(EventArgs e){hover=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){hover=pressed=false;Invalidate();base.OnMouseLeave(e);}
    protected override void OnMouseDown(MouseEventArgs e){pressed=true;Invalidate();base.OnMouseDown(e);}
    protected override void OnMouseUp(MouseEventArgs e){pressed=false;Invalidate();base.OnMouseUp(e);}
    protected override void OnEnabledChanged(EventArgs e){Invalidate();base.OnEnabledChanged(e);}
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;g.Clear(Parent==null?UI.Paper:Parent.BackColor);
        Color fill=!Enabled?UI.Soft:Primary?(pressed?Color.FromArgb(40,84,66):hover?Color.FromArgb(34,80,62):UI.Ink):(hover?Color.FromArgb(218,231,220):UI.Soft);
        UI.Fill(g,new Rectangle(0,0,Width-1,Height-1),fill,10);Color ink=!Enabled?UI.Muted:Primary?Color.White:UI.Ink;
        if(Glyph!=null)UI.Glyph(g,Glyph,ClientRectangle,ink);
        else TextRenderer.DrawText(g,Text,Font,ClientRectangle,ink,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
        if(Focused && ShowFocusCues)ControlPaint.DrawFocusRectangle(g,new Rectangle(4,4,Width-8,Height-8),ink,fill);
    }
}
class UiWindow : Form {
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h,int m,IntPtr w,IntPtr l);
    public UiWindow(string title,int width,int height){
        Text=title;Icon=UI.Icon;BackColor=UI.Paper;ForeColor=UI.Ink;Font=new Font("Segoe UI",10);ClientSize=new Size(width,height);
        FormBorderStyle=FormBorderStyle.None;StartPosition=FormStartPosition.CenterParent;AutoScaleMode=AutoScaleMode.Dpi;AutoScaleDimensions=new SizeF(96,96);DoubleBuffered=true;
        var caption=UI.Text(title=="AudioDelivery"?"":title,10,true);caption.SetBounds(24,12,width-140,28);Controls.Add(caption);
        caption.MouseDown+=(s,e)=>{if(e.Button==MouseButtons.Left){ReleaseCapture();SendMessage(Handle,0xA1,(IntPtr)2,IntPtr.Zero);}};
        var close=new UiButton {Glyph="close",AccessibleName="Закрыть",TabStop=true};close.SetBounds(width-48,12,30,28);close.Click+=(s,e)=>Close();Controls.Add(close);
        KeyPreview=true;
    }
    protected override void OnPaint(PaintEventArgs e){base.OnPaint(e);using(var p=new Pen(UI.Soft))e.Graphics.DrawRectangle(p,0,0,Width-1,Height-1);}
}
sealed class Dialog : UiWindow {
    public Dialog(string title,string message,bool confirm):base(title,420,220){
        var text=UI.Text(message,11);text.SetBounds(24,64,372,90);Controls.Add(text);
        var ok=new UiButton {Text=confirm?"Удалить":"Понятно",Primary=true,DialogResult=DialogResult.OK};ok.SetBounds(272,166,124,36);Controls.Add(ok);AcceptButton=ok;
        var cancel=new UiButton {Text="Отмена",DialogResult=DialogResult.Cancel};cancel.SetBounds(138,166,124,36);if(confirm)Controls.Add(cancel);CancelButton=cancel;
    }
}
sealed class UiSwitch : CheckBox {
    public UiSwitch(){SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);AutoSize=false;Cursor=Cursors.Hand;Height=42;}
    protected override void OnPaint(PaintEventArgs e){var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;g.Clear(BackColor);TextRenderer.DrawText(g,Text,Font,new Rectangle(0,0,Width-62,Height),UI.Ink,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);UI.Fill(g,new Rectangle(Width-48,(Height-26)/2,46,26),Checked?UI.Ink:UI.Soft,13);using(var b=new SolidBrush(Checked?UI.Accent:Color.White))g.FillEllipse(b,Checked?Width-26:Width-44,(Height-18)/2,18,18);if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,ClientRectangle);}
}
sealed class UiSlider : Control {
    readonly int maximum,step;
    readonly string unit;
    int value;bool drag;public event EventHandler ValueChanged;
    public int Value{
        get{return value;}
        set{
            int n=Math.Max(0,Math.Min(maximum,value));
            if(this.value==n)return;
            this.value=n;
            AccessibleDescription=n+unit;
            Invalidate();
            if(ValueChanged!=null)ValueChanged(this,EventArgs.Empty);
        }
    }
    public UiSlider(int maximum=100,int step=5,string unit="%"){
        this.maximum=maximum;this.step=step;this.unit=unit;
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.Selectable,true);
        TabStop=true;Cursor=Cursors.Hand;AccessibleRole=AccessibleRole.Slider;
        AccessibleName="Громкость";AccessibleDescription="0"+unit;Height=34;
    }
    void Position(int x){Value=(int)Math.Round((x-8)*(double)maximum/Math.Max(1,Width-16));}
    protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);if(e.Button!=MouseButtons.Left)return;Focus();Capture=drag=true;Position(e.X);}
    protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);if(drag)Position(e.X);}
    protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);Capture=drag=false;}
    protected override bool IsInputKey(Keys k){return k==Keys.Left||k==Keys.Right||k==Keys.Home||k==Keys.End||base.IsInputKey(k);}
    protected override void OnKeyDown(KeyEventArgs e){
        if(e.KeyCode==Keys.Left)Value-=step;
        if(e.KeyCode==Keys.Right)Value+=step;
        if(e.KeyCode==Keys.Home)Value=0;
        if(e.KeyCode==Keys.End)Value=maximum;
        base.OnKeyDown(e);
    }
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;g.Clear(BackColor);
        int x=8+(Width-16)*Value/maximum,y=Height/2;
        var ink=Enabled?UI.Ink:UI.Muted;
        UI.Fill(g,new Rectangle(8,y-2,Width-16,4),UI.Soft,2);
        if(x>8)UI.Fill(g,new Rectangle(8,y-2,x-8,4),ink,2);
        using(var b=new SolidBrush(ink))g.FillEllipse(b,x-6,y-6,12,12);
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,ClientRectangle);
    }
}
sealed class ScrollArea : Panel {
    public readonly FlowLayoutPanel Content=new FlowLayoutPanel {FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink};
    int offset;bool dragging;int last;
    public ScrollArea(){DoubleBuffered=true;Controls.Add(Content);Content.SizeChanged+=(s,e)=>Arrange();Content.MouseWheel+=(s,e)=>MoveBy(-e.Delta/3);TabStop=true;}
    int Limit {get{return Math.Max(0,Content.Height-Height);}}
    void MoveBy(int amount){offset=Math.Max(0,Math.Min(Limit,offset+amount));Content.Top=-offset;Invalidate();}
    void Arrange(){Content.MaximumSize=new Size(Math.Max(1,Width-16),0);MoveBy(0);}
    protected override void OnSizeChanged(EventArgs e){base.OnSizeChanged(e);Arrange();}
    protected override void OnMouseWheel(MouseEventArgs e){MoveBy(-e.Delta/3);}
    protected override void OnMouseDown(MouseEventArgs e){if(e.X<Width-14)return;dragging=Capture=true;last=e.Y;}
    protected override void OnMouseMove(MouseEventArgs e){if(!dragging)return;MoveBy((e.Y-last)*Math.Max(1,Content.Height)/Math.Max(1,Height));last=e.Y;}
    protected override void OnMouseUp(MouseEventArgs e){dragging=Capture=false;}
    protected override void OnPaint(PaintEventArgs e){base.OnPaint(e);if(Limit==0)return;int h=Math.Max(24,Height*Height/Content.Height),y=offset*(Height-h)/Limit;e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;UI.Fill(e.Graphics,new Rectangle(Width-7,y,5,h),Color.FromArgb(184,200,187),2);}
}
sealed class UiSelect : UiButton {
    public readonly List<object> Items=new List<object>();object selected;
    public event EventHandler SelectedIndexChanged;
    public object SelectedItem{get{return selected;}set{if(selected==value)return;selected=value;Text=selected==null?"Выбрать приёмник":selected.ToString();Invalidate();if(SelectedIndexChanged!=null)SelectedIndexChanged(this,EventArgs.Empty);}}
    public UiSelect(){Text="Выбрать приёмник";AccessibleRole=AccessibleRole.ComboBox;}
    protected override void OnPaint(PaintEventArgs e){base.OnPaint(e);UI.Glyph(e.Graphics,"chevron",new Rectangle(Width-28,0,22,Height),Enabled?UI.Ink:UI.Muted);}
    protected override void OnClick(EventArgs e){base.OnClick(e);if(Items.Count==0)return;
        var area=new ScrollArea {Size=new Size(Width,Math.Min(240,Items.Count*42+8)),BackColor=UI.Paper,Padding=new Padding(4)};
        var host=new ToolStripControlHost(area){Margin=Padding.Empty,Padding=Padding.Empty,AutoSize=false,Size=area.Size};
        var popup=new ToolStripDropDown {Padding=Padding.Empty,AutoClose=true,DropShadowEnabled=true};popup.Items.Add(host);
        foreach(var item in Items){var choice=item;var button=new UiButton {Text=item.ToString(),Size=new Size(Width-20,38),Margin=new Padding(4,4,0,0),Primary=Equals(item,selected)};area.Content.Controls.Add(button);button.Click+=(s,a)=>{SelectedItem=choice;popup.Close();};}
        popup.Closed+=(s,a)=>popup.Dispose();popup.Show(this,new Point(0,Height+4));
    }
}
sealed class MenuStyle : ToolStripProfessionalRenderer {
    public MenuStyle():base(new MenuColors()){RoundedEdges=false;}
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e){}
    sealed class MenuColors : ProfessionalColorTable {
        public override Color ToolStripDropDownBackground{get{return UI.Paper;}}
        public override Color ImageMarginGradientBegin{get{return UI.Paper;}}public override Color ImageMarginGradientMiddle{get{return UI.Paper;}}public override Color ImageMarginGradientEnd{get{return UI.Paper;}}
        public override Color MenuItemSelected{get{return UI.Soft;}}public override Color MenuItemBorder{get{return UI.Soft;}}
    }
}
