using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Diagnostics;

// Only an active transition owns a timer. All callbacks stay on the UI thread.
sealed class UiMotion {
    [DllImport("user32.dll", EntryPoint="SystemParametersInfoW")]
    static extern bool Parameters(uint action,uint unused,out int value,uint flags);
    public static bool Allowed {
        get{
            int enabled;
            return !SystemInformation.HighContrast && Parameters(0x1042,0,out enabled,0) && enabled!=0;
        }
    }
    readonly Control owner;
    readonly Action<float> paint;
    readonly Stopwatch clock=new Stopwatch();
    Timer timer;
    int duration;

    public UiMotion(Control owner,Action<float> paint){
        this.owner=owner;this.paint=paint;
        owner.Disposed+=(s,e)=>Stop();
    }
    public void Start(int milliseconds){
        Stop();
        if(owner.IsDisposed || owner.Disposing)return;
        if(!owner.Visible || !owner.IsHandleCreated || milliseconds<=0 || !Allowed){paint(1);return;}
        duration=milliseconds;
        timer=new Timer {Interval=15};
        timer.Tick+=Step;
        clock.Restart();
        timer.Start();
        paint(0);
    }
    void Step(object sender,EventArgs e){
        if(timer!=sender)return;
        if(owner.IsDisposed || owner.Disposing){Stop();return;}
        float remaining=1-clock.ElapsedMilliseconds/(float)duration;
        if(remaining<=0 || !owner.Visible){Stop();paint(1);return;}
        paint(1-remaining*remaining*remaining);
    }
    public void Stop(){
        if(timer==null)return;
        timer.Dispose();timer=null;
        clock.Stop();
    }
}

static class UI {
    public static readonly Color Canvas=Color.FromArgb(244,247,245), Paper=Color.White,
        Ink=Color.FromArgb(23,61,51), Muted=Color.FromArgb(94,111,104), Soft=Color.FromArgb(228,237,232),
        Tint=Color.FromArgb(239,245,242), Line=Color.FromArgb(218,229,223), Danger=Color.FromArgb(181,51,58),
        Accent=Color.FromArgb(191,245,207);
    public static Color Mix(Color from,Color to,float progress){
        return Color.FromArgb((int)(from.R+(to.R-from.R)*progress),(int)(from.G+(to.G-from.G)*progress),
                              (int)(from.B+(to.B-from.B)*progress));
    }
    public static readonly Color TextColor=Color.FromArgb(24,36,32);
    public static readonly Image Logo=Image.FromStream(Assembly.GetExecutingAssembly().GetManifestResourceStream("app.png"));
    public static readonly Icon Icon=new Icon(Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"));
    public static GraphicsPath Round(RectangleF r,float radius){
        var p=new GraphicsPath();float d=Math.Min(radius*2,Math.Min(r.Width,r.Height));
        p.AddArc(r.X,r.Y,d,d,180,90);p.AddArc(r.Right-d,r.Y,d,d,270,90);p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);p.AddArc(r.X,r.Bottom-d,d,d,90,90);p.CloseFigure();return p;
    }
    public static void Fill(Graphics g,RectangleF r,Color color,int radius){
        if(r.Width<=0 || r.Height<=0)return;
        using(var p=Round(r,radius))using(var b=new SolidBrush(color))g.FillPath(b,p);
    }
    public static Label Text(string text,int size=10,bool bold=false){return new Label {Text=text,UseMnemonic=false,Font=new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular),ForeColor=bold?TextColor:Muted,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft};}
    public static void Glyph(Graphics g,string icon,Rectangle r,Color color){
        float x=r.X+r.Width/2f,y=r.Y+r.Height/2f;
        using(var p=new Pen(color,1.7f)){p.StartCap=p.EndCap=LineCap.Round;p.LineJoin=LineJoin.Round;
            if(icon=="close"){g.DrawLine(p,x-4,y-4,x+4,y+4);g.DrawLine(p,x+4,y-4,x-4,y+4);}
            if(icon=="minus")g.DrawLine(p,x-5,y,x+5,y);
            if(icon=="check")g.DrawLines(p,new[]{new PointF(x-6,y),new PointF(x-2,y+4),new PointF(x+6,y-5)});
            if(icon=="pencil"){
                g.DrawPolygon(p,new[]{new PointF(x-6,y+6),new PointF(x-5,y+2),new PointF(x+4,y-7),
                    new PointF(x+7,y-4),new PointF(x-2,y+5)});
                g.DrawLine(p,x+2,y-5,x+5,y-2);
            }
            if(icon=="open"){
                g.DrawLine(p,x-2,y+2,x+7,y-7);
                g.DrawLines(p,new[]{new PointF(x+1,y-7),new PointF(x+7,y-7),new PointF(x+7,y-1)});
                g.DrawLines(p,new[]{new PointF(x-3,y-6),new PointF(x-7,y-6),new PointF(x-7,y+7),new PointF(x+6,y+7),new PointF(x+6,y+3)});
            }
            if(icon=="power"){g.DrawArc(p,x-7,y-7,14,14,-56,292);g.DrawLine(p,x,y-9,x,y-1);}
            if(icon=="alert"){
                g.DrawEllipse(p,x-8,y-8,16,16);g.DrawLine(p,x,y-4,x,y+1);g.DrawLine(p,x,y+4,x,y+4.3f);
            }
            if(icon=="plus"){g.DrawLine(p,x-5,y,x+5,y);g.DrawLine(p,x,y-5,x,y+5);}
            if(icon=="more"){
                using(var brush=new SolidBrush(color))
                    for(int i=-1;i<=1;i++)g.FillEllipse(brush,x+i*6-1.6f,y-1.6f,3.2f,3.2f);
            }
            if(icon=="chevron" || icon=="up"){
                int d=icon=="up"?-1:1;
                g.DrawLines(p,new[]{new PointF(x-5,y-2*d),new PointF(x,y+3*d),new PointF(x+5,y-2*d)});
            }
            if(icon=="chart"){
                p.Width=2.8f;
                g.DrawLine(p,x-7,y+6,x-7,y);
                g.DrawLine(p,x,y+6,x,y-8);
                g.DrawLine(p,x+7,y+6,x+7,y-4);
            }
            if(icon=="wave"){
                p.Width=2.4f;
                int[] heights={3,7,10,5,2};
                for(int i=0;i<5;i++)g.DrawLine(p,x-8+i*4,y-heights[i],x-8+i*4,y+heights[i]);
            }
            if(icon=="station"){
                g.DrawArc(p,x-9,y-9,18,18,135,90);g.DrawArc(p,x-9,y-9,18,18,-45,90);
                g.DrawArc(p,x-5,y-5,10,10,135,90);g.DrawArc(p,x-5,y-5,10,10,-45,90);
                g.DrawLine(p,x,y,x,y+8);
            }
            if(icon=="speaker" || icon=="muted"){
                using(var brush=new SolidBrush(color))
                    g.FillPolygon(brush,new[]{new PointF(x-8,y-3),new PointF(x-5,y-3),new PointF(x,y-7),
                        new PointF(x,y+7),new PointF(x-5,y+3),new PointF(x-8,y+3)});
                if(icon=="speaker"){
                    g.DrawArc(p,x-3,y-4,8,8,-55,110);
                    g.DrawArc(p,x-6,y-7,14,14,-53,106);
                }else{g.DrawLine(p,x+3,y-2,x+7,y+2);g.DrawLine(p,x+3,y+2,x+7,y-2);}
            }
            if(icon=="play" || icon=="prev" || icon=="next"){
                int d=icon=="prev"?-1:1;
                float mid=icon=="play"?x+1:x-2*d;
                using(var brush=new SolidBrush(color))
                    g.FillPolygon(brush,new[]{new PointF(mid-d*5,y-7),new PointF(mid+d*6,y),new PointF(mid-d*5,y+7)});
                if(icon!="play")g.DrawLine(p,x+d*6,y-6,x+d*6,y+6);
            }
            if(icon=="pause"){p.Width=3.5f;g.DrawLine(p,x-3,y-5,x-3,y+5);g.DrawLine(p,x+3,y-5,x+3,y+5);}
            if(icon=="trash"){
                g.DrawLines(p,new[]{new PointF(x-5,y-3),new PointF(x-4,y+7),new PointF(x+4,y+7),new PointF(x+5,y-3)});
                g.DrawLine(p,x-6,y-5,x+6,y-5);g.DrawLine(p,x-2,y-7,x+2,y-7);
            }
            if(icon=="settings"){
                var rim=new PointF[32];
                for(int i=0;i<rim.Length;i++){
                    double a=(i-0.5)*Math.PI/16;
                    float radius=(i%4<2)?10f:7.8f;
                    rim[i]=new PointF(x+(float)Math.Cos(a)*radius,y+(float)Math.Sin(a)*radius);
                }
                g.DrawPolygon(p,rim);g.DrawEllipse(p,x-3.5f,y-3.5f,7,7);
            }
        }
    }
    public static bool Available(Form owner){return owner!=null && !owner.IsDisposed && !owner.Disposing && owner.Visible;}
    public static void Error(Form owner,string message){
        if(owner!=null && !Available(owner))return;
        using(var d=new Dialog("РќРµ РїРѕР»СѓС‡РёР»РѕСЃСЊ",message,false))d.ShowDialog(owner);
    }
    public static bool Confirm(Form owner,string message){
        using(var d=new Dialog("РЈРґР°Р»РёС‚СЊ СѓСЃС‚СЂРѕР№СЃС‚РІРѕ?",message,true))
            return Available(owner) && d.ShowDialog(owner)==DialogResult.OK && Available(owner);
    }
}
class UiButton : Button {
    public bool Primary,Plain,Destructive;
    public string Glyph;
    protected float HoverAmount {get;private set;}
    protected bool Pressed {get;private set;}
    readonly UiMotion hover;
    float start,end;
    public UiButton(){
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
        FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;UseMnemonic=false;
        Font=new Font("Segoe UI Semibold",10.5f);Cursor=Cursors.Hand;Size=new Size(110,38);
        hover=new UiMotion(this,t=>{HoverAmount=start+(end-start)*t;Invalidate();});
    }
    void Highlight(bool over){
        start=HoverAmount;end=over?1:0;
        hover.Start(over?110:150);
    }
    protected override void OnMouseEnter(EventArgs e){Highlight(true);base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){Pressed=false;Highlight(false);base.OnMouseLeave(e);}
    protected override void OnMouseDown(MouseEventArgs e){Pressed=e.Button==MouseButtons.Left;Invalidate();base.OnMouseDown(e);}
    protected override void OnMouseUp(MouseEventArgs e){Pressed=false;Invalidate();base.OnMouseUp(e);}
    protected override void OnMouseCaptureChanged(EventArgs e){if(!Capture){Pressed=false;Invalidate();}base.OnMouseCaptureChanged(e);}
    protected override void OnEnabledChanged(EventArgs e){
        if(!Enabled && hover!=null){hover.Stop();HoverAmount=0;Pressed=false;}
        Invalidate();base.OnEnabledChanged(e);
    }
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        Color canvas=Parent==null?UI.Canvas:Parent.BackColor;
        g.Clear(canvas);
        Color tint=Destructive?UI.Danger:UI.Ink;
        Color ink=Enabled?(Primary?(Destructive?Color.White:UI.Accent):tint):UI.Muted;
        Color normal=Primary?tint:Plain?canvas:UI.Soft;
        Color rollover=Primary?UI.Mix(tint,Color.White,.105f):UI.Mix(UI.Soft,tint,.065f);
        Color fill=!Enabled?(Plain?canvas:UI.Tint):Pressed?UI.Mix(rollover,Color.Black,.07f):UI.Mix(normal,rollover,HoverAmount);
        int inset=Pressed?1:0;
        var bounds=new Rectangle(inset,inset,Width-1-2*inset,Height-1-2*inset);
        if(fill!=canvas)UI.Fill(g,bounds,fill,Glyph!=null?Height/2:Math.Min(16,Height/2));
        if(Glyph!=null)UI.Glyph(g,Glyph,ClientRectangle,ink);
        else TextRenderer.DrawText(g,Text,Font,new Rectangle(5,inset,Width-10,Height),ink,
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|
            TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix);
        if(Focused && ShowFocusCues)ControlPaint.DrawFocusRectangle(g,new Rectangle(5,5,Width-10,Height-10),ink,fill);
    }
}

class UiWindow : Form {
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h,int m,IntPtr w,IntPtr l);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int flag,ref int value,int size);
    readonly bool sheet;
    readonly UiMotion entrance;
    bool clipped;
    public bool DismissOnBackdrop {get;set;}
    public UiWindow(string title,int width,int height,bool main=false){
        sheet=!main;
        Text=title;Icon=UI.Icon;BackColor=UI.Canvas;ForeColor=UI.Ink;Font=new Font("Segoe UI",10.5f);ClientSize=new Size(width,height);
        FormBorderStyle=FormBorderStyle.None;StartPosition=FormStartPosition.CenterParent;
        AutoScaleMode=AutoScaleMode.Dpi;AutoScaleDimensions=new SizeF(96,96);DoubleBuffered=true;
        MouseDown+=Drag;
        if(sheet){
            var caption=UI.Text(title,15,true);
            caption.SetBounds(24,15,width-94,36);Controls.Add(caption);
            caption.MouseDown+=Drag;
        }else{
            var minimize=new UiButton {Glyph="minus",AccessibleName="Свернуть",Plain=true};
            minimize.SetBounds(width-86,8,32,32);Controls.Add(minimize);
            minimize.Click+=(s,e)=>WindowState=FormWindowState.Minimized;
        }
        var close=new UiButton {Glyph="close",AccessibleName="Закрыть",TabStop=true,Plain=main};
        close.SetBounds(width-(sheet?54:48),sheet?17:8,32,32);close.Click+=(s,e)=>Close();Controls.Add(close);
        KeyPreview=true;
        if(sheet){
            ShowInTaskbar=false;
            entrance=new UiMotion(this,t=>Opacity=.3+.7*t);
        }
    }
    void Drag(object sender,MouseEventArgs e){
        if(e.Button==MouseButtons.Left){ReleaseCapture();SendMessage(Handle,0xA1,(IntPtr)2,IntPtr.Zero);}
    }
    protected override void OnHandleCreated(EventArgs e){
        base.OnHandleCreated(e);
        int round=2;
        // Windows 11 can keep the native shadow and antialias window corners.
        clipped=DwmSetWindowAttribute(Handle,33,ref round,sizeof(int))!=0;
        ClipCorners();
    }
    void ClipCorners(){
        // A minimized window can still have outer bounds and an empty client area.
        var bounds=ClientRectangle;
        if(!clipped || bounds.Width<2 || bounds.Height<2)return;
        using(var path=UI.Round(bounds,sheet?22:18))Region=new Region(path);
    }
    protected override void OnSizeChanged(EventArgs e){base.OnSizeChanged(e);ClipCorners();}
    protected override void OnLoad(EventArgs e){
        if(sheet && UiMotion.Allowed)Opacity=.3;
        base.OnLoad(e);
    }
    protected override void OnShown(EventArgs e){
        base.OnShown(e);
        if(sheet && Opacity<1)entrance.Start(155);
    }
    // Keep focus on the dialog, even when its backdrop accepts clicks.
    sealed class Shade : Form {
        protected override bool ShowWithoutActivation {get{return true;}}
        protected override void WndProc(ref Message m){
            const int WM_MOUSEACTIVATE=0x21, MA_NOACTIVATE=3;
            if(m.Msg==WM_MOUSEACTIVATE){m.Result=(IntPtr)MA_NOACTIVATE;return;}
            base.WndProc(ref m);
        }
        public Shade(Form parent){
            FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;StartPosition=FormStartPosition.Manual;
            Bounds=parent.RectangleToScreen(parent.ClientRectangle);BackColor=Color.FromArgb(8,28,21);
            Opacity=SystemInformation.HighContrast ? .01 : .20;
            using(var path=UI.Round(ClientRectangle,16))Region=new Region(path);
        }
    }
    public new DialogResult ShowDialog(IWin32Window owner){
        var parent=owner as UiWindow;
        if(!UI.Available(parent) || (SystemInformation.HighContrast && !DismissOnBackdrop))return base.ShowDialog(owner);
        using(var shade=new Shade(parent)){
            shade.Show(parent);
            // ShowDialog disables existing windows. Enable only the backdrop once
            // the modal loop is running, so clicks cannot reach the controls below.
            if(!DismissOnBackdrop)return base.ShowDialog(owner);
            shade.Enabled=false;
            shade.MouseClick+=(s,e)=>{
                if(e.Button==MouseButtons.Left && Enabled && Visible)DialogResult=DialogResult.Cancel;
            };
            EventHandler ready=(s,e)=>{if(!shade.IsDisposed)shade.Enabled=true;};
            Shown+=ready;
            try{return base.ShowDialog(owner);}
            finally{Shown-=ready;}
        }
    }
    protected override bool ProcessDialogKey(Keys key){
        if(key==Keys.Escape && Modal){DialogResult=DialogResult.Cancel;return true;}
        return base.ProcessDialogKey(key);
    }
    protected override void OnPaint(PaintEventArgs e){
        base.OnPaint(e);
        if(ClientSize.Width<2 || ClientSize.Height<2)return;
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using(var path=UI.Round(new Rectangle(0,0,ClientSize.Width-1,ClientSize.Height-1),clipped?(sheet?22:18):8))
        using(var p=new Pen(UI.Line))e.Graphics.DrawPath(p,path);
    }
}
sealed class Dialog : UiWindow {
    public Dialog(string title,string message,bool confirm):base(title,420,214){
        var text=UI.Text(message,11);
        text.SetBounds(24,62,372,72);
        Controls.Add(text);
        var ok=new UiButton {Text=confirm?"Удалить":"Понятно",Primary=true,Destructive=confirm,DialogResult=DialogResult.OK};
        ok.SetBounds(confirm?216:24,148,confirm?180:372,44);
        Controls.Add(ok);AcceptButton=ok;
        if(confirm){
            var cancel=new UiButton {Text="Отмена",DialogResult=DialogResult.Cancel};
            cancel.SetBounds(24,148,180,44);Controls.Add(cancel);CancelButton=cancel;
        }
    }
}
sealed class UiSwitch : CheckBox {
    readonly UiMotion motion;
    float position,from,to;
    public UiSwitch(){
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
        AutoSize=false;Cursor=Cursors.Hand;Height=42;
        motion=new UiMotion(this,t=>{position=from+(to-from)*t;Invalidate();});
    }
    protected override void OnCheckedChanged(EventArgs e){
        from=position;to=Checked?1:0;
        if(motion!=null)motion.Start(170);
        base.OnCheckedChanged(e);
    }
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;g.Clear(BackColor);
        if(Text.Length>0)TextRenderer.DrawText(g,Text,Font,new Rectangle(0,0,Width-60,Height),Enabled?UI.TextColor:UI.Muted,
            TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
        float x=Width-51,y=(Height-29)/2f;
        Color track=UI.Mix(Color.FromArgb(209,218,214),UI.Ink,position);
        UI.Fill(g,new RectangleF(x,y,50,29),Enabled?track:UI.Mix(track,BackColor,.50f),15);
        float left=x+2.5f+21*position;
        using(var shadow=new SolidBrush(Color.FromArgb(24,19,40,30)))g.FillEllipse(shadow,left-.5f,y+3.5f,25,25);
        g.FillEllipse(Brushes.White,left,y+2.5f,24,24);
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,ClientRectangle);
    }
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
        AccessibleName="Р“СЂРѕРјРєРѕСЃС‚СЊ";AccessibleDescription="0"+unit;Height=34;
    }
    void Position(int x){Value=(int)Math.Round((x-8)*(double)maximum/Math.Max(1,Width-16));}
    protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);if(e.Button!=MouseButtons.Left)return;Focus();Capture=drag=true;Position(e.X);}
    protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);if(drag)Position(e.X);}
    protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);Capture=drag=false;}
    protected override void OnMouseCaptureChanged(EventArgs e){if(!Capture)drag=false;base.OnMouseCaptureChanged(e);}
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
        if(Enabled){
            using(var border=new Pen(Color.FromArgb(166,187,175))) {
                g.FillEllipse(Brushes.White,x-7,y-7,14,14);
                g.DrawEllipse(border,x-7,y-7,14,14);
            }
        }
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,ClientRectangle);
    }
}
sealed class ScrollArea : Panel {
    public readonly FlowLayoutPanel Content=new FlowLayoutPanel {FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink};
    readonly int gutter;
    int offset;bool dragging;int last;
    public ScrollArea(int gutter=16){
        this.gutter=gutter;
        DoubleBuffered=true;Controls.Add(Content);
        Content.SizeChanged+=(s,e)=>Arrange();
        Content.MouseWheel+=(s,e)=>MoveBy(-e.Delta/3);TabStop=true;
    }
    int Limit {get{return Math.Max(0,Content.Height-Height);}}
    public void MoveBy(int amount){offset=Math.Max(0,Math.Min(Limit,offset+amount));Content.Top=-offset;Invalidate();}
    void Arrange(){Content.MaximumSize=new Size(Math.Max(1,Width-gutter),0);MoveBy(0);}
    protected override void OnSizeChanged(EventArgs e){base.OnSizeChanged(e);Arrange();}
    protected override void OnMouseWheel(MouseEventArgs e){MoveBy(-e.Delta/3);}
    protected override void OnMouseDown(MouseEventArgs e){if(e.X<Width-14)return;dragging=Capture=true;last=e.Y;}
    protected override void OnMouseMove(MouseEventArgs e){if(!dragging)return;MoveBy((e.Y-last)*Math.Max(1,Content.Height)/Math.Max(1,Height));last=e.Y;}
    protected override void OnMouseUp(MouseEventArgs e){dragging=Capture=false;}
    protected override void OnPaint(PaintEventArgs e){base.OnPaint(e);if(Limit==0)return;int h=Math.Max(24,Height*Height/Content.Height),y=offset*(Height-h)/Limit;e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;UI.Fill(e.Graphics,new Rectangle(Width-7,y,5,h),Color.FromArgb(184,200,187),2);}
}
