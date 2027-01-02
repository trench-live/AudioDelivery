using System;
using System.Drawing;
using System.Windows.Forms;

sealed class DiagnosticsView : Panel {
    readonly Label summary=UI.Text("",11),log=UI.Text("",10);
    readonly Func<string> overview;
    public DiagnosticsView(Func<string> overview,Func<string> snapshot){
        this.overview=overview;BackColor=UI.Canvas;
        AddSection("Звуковой поток",summary,0,168);
        AddSection("Последние события",log,184,248);
        var save=new UiButton {Text="Сохранить журнал",Primary=true};save.SetBounds(24,448,432,42);Controls.Add(save);
        var version=UI.Text("AudioDelivery · "+Diagnostics.Version,9);
        version.TextAlign=ContentAlignment.MiddleCenter;
        version.SetBounds(24,496,432,24);Controls.Add(version);
        save.Click+=(s,e)=>{
            var owner=FindForm();
            using(var dialog=new SaveFileDialog {Filter="Текстовый журнал|*.txt",FileName="AudioDelivery-PC-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".txt"}){
                if(dialog.ShowDialog(owner)!=DialogResult.OK || !UI.Available(owner))return;
                try{System.IO.File.WriteAllText(dialog.FileName,"AudioDelivery "+Diagnostics.Version+" · Windows\r\n"+snapshot()+"\r\n\r\n"+Diagnostics.Read());}
                catch(System.IO.IOException ex){UI.Error(owner,ex.Message);}
                catch(UnauthorizedAccessException ex){UI.Error(owner,ex.Message);}
            }
        };
    }
    void AddSection(string title,Label body,int y,int height){
        var card=new Surface {Bounds=new Rectangle(24,y,432,height)};
        Controls.Add(card);
        var heading=UI.Text(title,13,true);
        heading.SetBounds(20,12,392,32);card.Controls.Add(heading);
        var area=new ScrollArea {BackColor=Color.White};
        area.SetBounds(20,54,398,height-72);card.Controls.Add(area);
        body.Margin=Padding.Empty;body.Width=382;body.TextAlign=ContentAlignment.TopLeft;
        body.AutoEllipsis=false;area.Content.Controls.Add(body);
    }
    static void UpdateText(Label label,string value){
        if(label.Text==value)return;
        label.Text=value;
        label.Height=TextRenderer.MeasureText(value,label.Font,new Size(label.Width,int.MaxValue),TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix).Height+8;
    }
    public void RefreshData(){
        UpdateText(summary,overview());
        UpdateText(log,Diagnostics.Recent());
    }
}
