using System;
using System.Drawing;
using System.Windows.Forms;

sealed class DiagnosticsView : Panel {
    readonly Label summary=UI.Text("",11),log=UI.Text("",10);
    readonly Func<string> overview;
    public DiagnosticsView(Func<string> overview,Func<string> snapshot){
        this.overview=overview;BackColor=UI.Paper;
        AddSection("Звуковой поток",summary,0,124);
        AddSection("Последние события",log,176,258);
        var save=new UiButton {Text="Сохранить журнал",Primary=true};save.SetBounds(24,480,200,38);Controls.Add(save);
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
        var heading=UI.Text(title,13,true);
        heading.SetBounds(24,y,432,32);Controls.Add(heading);
        var area=new ScrollArea {BackColor=Color.White};
        area.SetBounds(24,y+36,432,height);Controls.Add(area);
        body.Margin=new Padding(12,10,0,10);body.Width=388;body.TextAlign=ContentAlignment.TopLeft;
        body.AutoEllipsis=false;area.Content.Controls.Add(body);
    }
    static void UpdateText(Label label,string value){
        if(label.Text==value)return;
        label.Text=value;
        label.Height=TextRenderer.MeasureText(value,label.Font,new Size(label.Width,int.MaxValue),TextFormatFlags.WordBreak).Height+8;
    }
    public void RefreshData(){
        UpdateText(summary,overview());
        UpdateText(log,Diagnostics.Recent());
    }
}
