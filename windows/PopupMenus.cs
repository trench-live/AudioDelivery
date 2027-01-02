using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// The popup remains a WinForms menu for outside clicks, Escape and screen placement.
// The outline, commands and choice rows use the same palette as the device cards.
sealed class PopupStyle : ToolStripRenderer {
    public const TextFormatFlags Label=TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|
        TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix;

    public static void Apply(ToolStripDropDown popup){
        popup.Renderer=new PopupStyle();
        popup.BackColor=UI.Paper;
        popup.DropShadowEnabled=true;
        popup.ShowItemToolTips=false;
        popup.SizeChanged+=(s,e)=>{
            if(popup.Width<=0 || popup.Height<=0 || popup.Disposing)return;
            using(var path=UI.Round(popup.ClientRectangle,17))popup.Region=new Region(path);
        };
        var fade=new UiMotion(popup,t=>popup.Opacity=.72+.28*t);
        popup.Opened+=(s,e)=>fade.Start(135);
        popup.Closed+=(s,e)=>fade.Stop();
    }
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e){
        e.Graphics.Clear(UI.Paper);
    }
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e){
        var box=e.ToolStrip.ClientRectangle;
        if(box.Width<3 || box.Height<3)return;
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using(var path=UI.Round(new RectangleF(.6f,.6f,box.Width-1.2f,box.Height-1.2f),16))
        using(var pen=new Pen(UI.Line))e.Graphics.DrawPath(pen,path);
    }
}

sealed class UiSelect : UiButton {
    // WinForms still uses the popup while raising Closed. Only dispose it with its owner.
    readonly ChoicePopup popup=new ChoicePopup();
    object[] choices=new object[0];
    public event EventHandler SelectedIndexChanged;
    public object SelectedItem{get;private set;}
    public UiSelect(){
        Text="Выбрать приёмник";
        AccessibleRole=AccessibleRole.ComboBox;
        popup.Opened+=(s,e)=>Invalidate();
        popup.Closed+=(s,e)=>Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;
        g.Clear(Parent==null?UI.Paper:Parent.BackColor);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        bool open=popup.Visible;
        var ink=Enabled?UI.Ink:UI.Muted;
        var tint=Enabled?UI.Mix(UI.Tint,UI.Soft,open || Pressed?1:HoverAmount):UI.Canvas;
        var bounds=new Rectangle(0,0,Width-1,Height-1);
        UI.Fill(g,bounds,tint,13);
        if(open || (Focused && ShowFocusCues)){
            using(var edge=UI.Round(bounds,13))
            using(var pen=new Pen(open?UI.Mix(UI.Line,ink,.45f):ink))g.DrawPath(pen,edge);
        }
        TextRenderer.DrawText(g,Text,Font,new Rectangle(14,0,Width-54,Height),ink,PopupStyle.Label);
        UI.Glyph(g,open?"up":"chevron",new Rectangle(Width-37,0,32,Height),ink);
    }
    public void SetItems(IEnumerable<object> items,object current){
        Dismiss();
        choices=new List<object>(items).ToArray();
        Choose(current);
    }
    void Choose(object value){
        if(IsDisposed || Disposing || SelectedItem==value)return;
        SelectedItem=value;
        Text=value==null?"Выбрать приёмник":value.ToString();
        var changed=SelectedIndexChanged;
        if(changed!=null)changed(this,EventArgs.Empty);
    }
    void Dismiss(){
        if(popup!=null && !popup.IsDisposed && popup.Visible)popup.Close();
    }
    protected override void OnEnabledChanged(EventArgs e){if(!Enabled)Dismiss();base.OnEnabledChanged(e);}
    protected override void OnVisibleChanged(EventArgs e){if(!Visible)Dismiss();base.OnVisibleChanged(e);}
    protected override void OnHandleDestroyed(EventArgs e){Dismiss();base.OnHandleDestroyed(e);}
    protected override void Dispose(bool disposing){
        if(disposing && !popup.IsDisposed){Dismiss();popup.Dispose();}
        base.Dispose(disposing);
    }
    protected override bool ProcessCmdKey(ref Message m,Keys key){
        if(key==Keys.F4 || key==Keys.Down || key==(Keys.Alt|Keys.Down)){
            PerformClick();
            return true;
        }
        return base.ProcessCmdKey(ref m,key);
    }
    protected override void OnClick(EventArgs e){
        base.OnClick(e);
        if(IsDisposed || Disposing || !Visible || !Enabled || choices.Length==0)return;
        if(popup.Visible){Dismiss();return;}
        PrepareMenu().Show(this,new Point(0,Height+5));
    }
    internal ToolStripDropDown PrepareMenu(){
        // Only rebuild between openings. A selection handler may immediately
        // replace the list or close a parent dialog.
        var snapshot=choices;
        popup.Populate(Width,snapshot,SelectedItem,choice=>{
            if(snapshot!=choices || IsDisposed || Disposing)return;
            Dismiss();
            if(snapshot==choices && Enabled)Choose(choice);
        });
        return popup;
    }
}

sealed class ChoicePopup : ToolStripDropDown {
    sealed class Option : UiButton {
        public Option(string text,bool selected){
            Text=text;
            Primary=selected;
            AccessibleRole=AccessibleRole.ListItem;
            AccessibleDescription=selected?"Выбрано":null;
            Margin=Padding.Empty;
        }
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;
            g.Clear(UI.Paper);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            var fill=UI.Mix(Primary?UI.Tint:UI.Paper,UI.Soft,Pressed || (Focused && ShowFocusCues)?1:HoverAmount);
            UI.Fill(g,new Rectangle(0,1,Width,Height-2),fill,11);
            TextRenderer.DrawText(g,Text,Font,new Rectangle(9,0,Width-48,Height),
                Primary?UI.Ink:UI.TextColor,PopupStyle.Label);
            if(Primary)UI.Glyph(g,"check",new Rectangle(Width-36,0,30,Height),UI.Ink);
        }
    }
    ScrollArea area;
    int index;
    public ChoicePopup(){
        Padding=new Padding(6);
        PopupStyle.Apply(this);
    }
    public void Populate(int width,object[] items,object current,Action<object> select){
        if(Items.Count!=0)Items[0].Dispose();
        const int rowHeight=42;
        int inner=Math.Max(64,width-Padding.Horizontal);
        int gutter=items.Length>5?16:0;
        int rowWidth=inner-gutter;
        area=new ScrollArea(gutter){Size=new Size(inner,Math.Max(1,Math.Min(5,items.Length))*rowHeight),BackColor=UI.Paper};
        area.Content.SuspendLayout();
        index=0;
        for(int i=0;i<items.Length;i++){
            var item=items[i];
            bool selected=Equals(item,current);
            if(selected)index=i;
            var row=new Option(item.ToString(),selected){Size=new Size(rowWidth,rowHeight)};
            row.Click+=(s,e)=>{if(!row.IsDisposed)select(item);};
            area.Content.Controls.Add(row);
        }
        area.Content.ResumeLayout(true);
        Items.Add(new ToolStripControlHost(area){Margin=Padding.Empty,Padding=Padding.Empty,AutoSize=false,Size=area.Size});
    }
    void FocusRow(int position){
        if(area==null || area.IsDisposed || area.Content.Controls.Count==0)return;
        index=Math.Max(0,Math.Min(area.Content.Controls.Count-1,position));
        var row=area.Content.Controls[index];
        int top=row.Top+area.Content.Top;
        if(top<0)area.MoveBy(top);
        else if(top+row.Height>area.Height)area.MoveBy(top+row.Height-area.Height);
        row.Focus();
    }
    protected override void OnOpened(EventArgs e){
        base.OnOpened(e);
        FocusRow(index);
    }
    protected override bool ProcessDialogKey(Keys key){
        switch(key){
            case Keys.Up:FocusRow(index-1);return true;
            case Keys.Down:FocusRow(index+1);return true;
            case Keys.Home:FocusRow(0);return true;
            case Keys.End:FocusRow(int.MaxValue);return true;
            case Keys.Enter:case Keys.Space:
                if(area!=null && !area.IsDisposed && index<area.Content.Controls.Count)
                    ((Option)area.Content.Controls[index]).PerformClick();
                return true;
            case Keys.F4:case Keys.Alt|Keys.Up:Close();return true;
        }
        return base.ProcessDialogKey(key);
    }
}

// Use menu items (rather than a list of labels) so keyboard navigation and
// accessibility keep working both inside the app and from the system tray.
sealed class ActionMenu : ContextMenuStrip {
    sealed class Command : ToolStripMenuItem {
        public string Glyph,Hint;
        public bool Destructive;
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            var ink=!Enabled?UI.Muted:Destructive?UI.Danger:UI.TextColor;
            var symbol=Destructive?UI.Danger:UI.Ink;
            if(Destructive){
                using(var line=new Pen(UI.Line))g.DrawLine(line,14,0,Width-14,0);
            }
            if(Enabled && (Selected || Pressed)){
                var fill=Destructive?UI.Mix(UI.Paper,UI.Danger,Pressed ? .14f : .08f):Pressed?UI.Soft:UI.Tint;
                UI.Fill(g,new Rectangle(0,1,Width,Height-2),fill,11);
            }
            TextRenderer.DrawText(g,Text,Font,new Rectangle(11,0,Width-(Hint==null?51:82),Height),ink,PopupStyle.Label);
            if(Hint!=null)TextRenderer.DrawText(g,Hint,Font,new Rectangle(Width-78,0,65,Height),
                UI.Muted,PopupStyle.Label|TextFormatFlags.Right);
            if(Glyph!=null)UI.Glyph(g,Glyph,new Rectangle(Width-38,0,30,Height),symbol);
        }
    }
    protected override Padding DefaultPadding{get{return new Padding(0,6,0,6);}}
    static readonly Font CommandFont=new Font("Segoe UI",10.5f);
    public ActionMenu(){
        ShowImageMargin=ShowCheckMargin=false;
        Font=CommandFont;
        PopupStyle.Apply(this);
    }
    public ToolStripMenuItem Add(string text,string glyph,EventHandler click,bool destructive=false,string hint=null){
        var row=new Command{AutoSize=false,Text=text,Glyph=glyph,Destructive=destructive,Hint=hint,Margin=new Padding(6,0,6,0)};
        row.Click+=click;
        int required=TextRenderer.MeasureText(text,Font).Width+(hint==null?70:98);
        MinimumSize=new Size(Math.Max(226,Math.Max(required,MinimumSize.Width)),0);
        Items.Add(row);
        foreach(ToolStripItem item in Items)item.Size=new Size(MinimumSize.Width-12,Math.Max(hint==null?42:36,Font.Height+14));
        return row;
    }
}

sealed class DeviceActions : UiButton {
    readonly ActionMenu menu=new ActionMenu();
    public DeviceActions(){Glyph="more";Plain=true;}
    public void Bind(Action rename,Action forget){
        menu.Add("Переименовать","pencil",(s,e)=>InvokeAfterClose(rename));
        menu.Add("Забыть устройство","trash",(s,e)=>InvokeAfterClose(forget),true);
    }
    void InvokeAfterClose(Action action){
        if(!IsHandleCreated || Disposing || IsDisposed)return;
        // Let the menu close completely before a dialog or card update.
        BeginInvoke((Action)(()=>{if(!IsDisposed && !Disposing && Enabled && Visible)action();}));
    }
    protected override void OnClick(EventArgs e){
        base.OnClick(e);
        if(Visible && Enabled && !menu.IsDisposed)menu.Show(this,new Point(Width,Height+5),ToolStripDropDownDirection.BelowLeft);
    }
    protected override void Dispose(bool disposing){
        if(disposing && menu!=null)menu.Dispose();
        base.Dispose(disposing);
    }
}

static class EditMenu {
    public static void Bind(TextBox input){
        var menu=new ActionMenu();
        var undo=menu.Add("Отменить",null,(s,e)=>input.Undo(),hint:"Ctrl+Z");
        var cut=menu.Add("Вырезать",null,(s,e)=>ClipboardAction(input.Cut),hint:"Ctrl+X");
        var copy=menu.Add("Копировать",null,(s,e)=>ClipboardAction(input.Copy),hint:"Ctrl+C");
        var paste=menu.Add("Вставить",null,(s,e)=>ClipboardAction(input.Paste),hint:"Ctrl+V");
        var clear=menu.Add("Удалить",null,(s,e)=>input.SelectedText="",hint:"Del");
        var all=menu.Add("Выделить всё",null,(s,e)=>input.SelectAll(),hint:"Ctrl+A");
        menu.Opening+=(s,e)=>{
            undo.Enabled=!input.ReadOnly && input.CanUndo;
            copy.Enabled=input.SelectionLength>0 && !input.UseSystemPasswordChar && input.PasswordChar=='\0';
            cut.Enabled=copy.Enabled && !input.ReadOnly;
            clear.Enabled=input.SelectionLength>0 && !input.ReadOnly;
            paste.Enabled=false;
            if(!input.ReadOnly)ClipboardAction(()=>paste.Enabled=Clipboard.ContainsText());
            all.Enabled=input.TextLength>0;
        };
        input.ContextMenuStrip=menu;
        input.Disposed+=(s,e)=>menu.Dispose();
    }
    static void ClipboardAction(Action action){
        try{action();}catch(ExternalException){}catch(System.Threading.ThreadStateException){}
    }
}
