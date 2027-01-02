using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Keep the native caret, clipboard and IME, but draw the container ourselves.
sealed class UiField : Surface {
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr flag,string text);
    public readonly TextBox Input;
    readonly UiButton clear;
    bool invalid;
    public bool Invalid {
        set{if(invalid!=value){invalid=value;Invalidate();}}
    }
    public UiField(string label,string hint,int limit){
        BackColor=UI.Tint;Radius=14;
        Input=new TextBox {AccessibleName=label,MaxLength=limit,BorderStyle=BorderStyle.None,
            BackColor=BackColor,ForeColor=UI.TextColor,Font=new Font("Segoe UI",11.5f)};
        Input.HandleCreated+=(s,e)=>SendMessage(Input.Handle,0x1501,(IntPtr)1,hint);
        EditMenu.Bind(Input);
        clear=new UiButton {Glyph="close",AccessibleName="Очистить",TabStop=false,Visible=false};
        clear.Click+=(s,e)=>{Input.Clear();Input.Focus();};
        Input.TextChanged+=(s,e)=>clear.Visible=Input.TextLength>0;
        Input.GotFocus+=(s,e)=>Invalidate();
        Input.LostFocus+=(s,e)=>Invalidate();
        Click+=(s,e)=>Input.Focus();
        Controls.Add(Input);Controls.Add(clear);
    }
    protected override void OnLayout(LayoutEventArgs e){
        base.OnLayout(e);
        if(Input==null || clear==null)return;
        Input.SetBounds(14,(Height-Input.PreferredHeight)/2,Math.Max(1,Width-54),Input.PreferredHeight);
        clear.SetBounds(Width-36,(Height-26)/2,26,26);
    }
    protected override void OnPaint(PaintEventArgs e){
        base.OnPaint(e);
        if(!invalid && !Input.Focused)return;
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using(var path=UI.Round(new Rectangle(1,1,Width-3,Height-3),Radius-1))
        using(var line=new Pen(invalid?UI.Danger:UI.Mix(UI.Ink,UI.Paper,.44f),1.4f))e.Graphics.DrawPath(line,path);
    }
}

static class NameEditor {
    public static void Alias(Form owner,string original,string alias,Action<string> save){
        Edit(owner,null,original,alias,save);
    }
    public static void Edit(Form owner,UiSwitch start,string original,string custom,Action<string> save){
        bool own=start!=null;
        int bottom=own?318:232;
        using(var dialog=new UiWindow(own?"Настройки":"Переименовать",420,bottom+66)){
            dialog.DismissOnBackdrop=own;
            var card=new Surface {Radius=19,Bounds=new Rectangle(20,66,380,148)};
            var title=UI.Text(own?"Имя устройства":"Локальное имя",11,true);
            title.SetBounds(16,10,224,30);
            var field=new UiField(title.Text,original,120){Bounds=new Rectangle(16,47,348,46)};
            var input=field.Input;
            input.Text=custom==original?"":custom??"";
            var hint=UI.Text("",10);
            hint.SetBounds(16,98,348,41);
            var reset=new UiButton {Text="Сбросить",Plain=true,AccessibleName="Вернуть исходное имя"};
            reset.SetBounds(258,9,108,32);
            card.Controls.AddRange(new Control[]{title,field,hint,reset});
            dialog.Controls.Add(card);
            var cancel=new UiButton {Text="Отмена",DialogResult=DialogResult.Cancel};
            cancel.SetBounds(20,bottom,184,44);
            var done=new UiButton {Text="Готово",Primary=true};
            done.SetBounds(216,bottom,184,44);
            Func<bool> useDefault=()=>String.IsNullOrWhiteSpace(input.Text) || input.Text.Trim()==original;
            Action validate=()=>{
                bool valid=useDefault() || DeviceNames.Valid(input.Text.Trim());
                done.Enabled=valid;
                field.Invalid=!valid;
                reset.Visible=!useDefault();
                hint.ForeColor=valid?UI.Muted:UI.Danger;
                hint.Text=!valid?"До 32 символов без переносов строк и служебных знаков.":
                    own?"Это имя видно другим устройствам при поиске и подключении.":
                    "Имя видно только на этом ПК. Исходное имя — "+original+".";
            };
            reset.Click+=(s,e)=>{input.Clear();input.Focus();};
            input.TextChanged+=(s,e)=>validate();
            done.Click+=(s,e)=>{
                try{
                    save(useDefault()?null:input.Text.Trim());
                    dialog.DialogResult=DialogResult.OK;
                }catch(Exception ex){UI.Error(dialog,ex.Message);}
            };
            if(own){
                var group=new Surface {Radius=19,Bounds=new Rectangle(20,228,380,72)};
                var icon=new UiGlyph("power"){Bounds=new Rectangle(11,17,34,38)};
                var heading=UI.Text("Автозапуск",11,true);
                heading.SetBounds(52,10,238,26);
                var help=UI.Text("В трее при входе в Windows",10);
                help.SetBounds(52,36,246,24);
                start.AccessibleName=start.Text;
                start.Text="";
                start.SetBounds(306,13,58,46);
                foreach(var part in new Control[]{group,icon,heading,help}){
                    part.Cursor=Cursors.Hand;
                    part.Click+=(s,e)=>start.Checked=!start.Checked;
                }
                group.Controls.AddRange(new Control[]{icon,heading,help,start});
                dialog.Controls.Add(group);
            }
            dialog.Controls.AddRange(new Control[]{cancel,done});
            dialog.AcceptButton=done;dialog.CancelButton=cancel;
            dialog.Shown+=(s,e)=>{input.Focus();input.SelectAll();};
            validate();
            dialog.ShowDialog(owner);
        }
    }
}
