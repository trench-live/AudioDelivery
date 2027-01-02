using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

// Each half is still a real keyboard-accessible button. They draw adjacent
// slices of one moving selection, without moving the hit targets themselves.
sealed class ModePicker : Panel {
    sealed class Choice : UiButton {
        readonly ModePicker bar;
        readonly bool receiver;
        public Choice(ModePicker bar,bool receiver){
            this.bar=bar;this.receiver=receiver;
            Text=receiver?"Приём":"Передача";
            AccessibleName=Text;
            Click+=(s,e)=>bar.choose(receiver);
        }
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.Clear(UI.Canvas);
            int width=bar.ClientSize.Width;
            UI.Fill(g,new Rectangle(-Left,0,width-1,Height-1),Color.FromArgb(229,235,232),14);
            float x=3+(width/2f-3)*bar.position-Left;
            UI.Fill(g,new RectangleF(x,4,width/2f-4,Height-6),Color.FromArgb(28,16,45,34),11);
            UI.Fill(g,new RectangleF(x,3,width/2f-4,Height-7),UI.Paper,11);
            float selected=receiver?bar.position:1-bar.position;
            var ink=UI.Mix(UI.Muted,UI.TextColor,Math.Max(selected,.7f*HoverAmount));
            TextRenderer.DrawText(g,Text,Font,ClientRectangle,ink,
                TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
            if(Focused && ShowFocusCues)ControlPaint.DrawFocusRectangle(g,new Rectangle(9,8,Width-18,Height-16));
        }
    }

    readonly Action<bool> choose;
    readonly Choice output,input;
    readonly UiMotion motion;
    float position,from,to;
    public ModePicker(Action<bool> choose){
        this.choose=choose;
        output=new Choice(this,false);
        input=new Choice(this,true);
        Controls.AddRange(new Control[]{output,input});
        motion=new UiMotion(this,t=>{
            position=from+(to-from)*t;
            output.Invalidate();input.Invalidate();
        });
    }
    protected override void OnLayout(LayoutEventArgs e){
        base.OnLayout(e);
        if(input==null)return;
        output.SetBounds(0,0,Width/2,Height);
        input.SetBounds(Width/2,0,Width-Width/2,Height);
    }
    public void ShowReceiver(bool value){
        input.AccessibleDescription=value?"Выбрано":null;
        output.AccessibleDescription=value?null:"Выбрано";
        from=position;to=value?1:0;
        if(from!=to)motion.Start(205);
        else motion.Stop();
    }
}
