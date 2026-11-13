using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

sealed class SignalMark : Control {
    public SignalMark() { Size=new Size(50,50); AccessibleRole=AccessibleRole.Graphic; AccessibleName="AudioDelivery"; }
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics; g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var fill=new SolidBrush(Color.FromArgb(197,249,214)))
        using(var pen=new Pen(Color.FromArgb(25,62,48),3)) {
            g.FillEllipse(fill,1,1,46,46); pen.StartCap=pen.EndCap=LineCap.Round;
            int[] heights={8,17,27,14,7};
            for(int i=0;i<5;i++)g.DrawLine(pen,12+i*6,24-heights[i]/2,12+i*6,24+heights[i]/2);
        }
    }
}
sealed class PanelWindow : Form {
    static readonly Color Paper=Color.FromArgb(246,248,245), Ink=Color.FromArgb(27,44,38),
        Muted=Color.FromArgb(83,99,90), Green=Color.FromArgb(28,83,61);
    readonly Receiver receiver;
    readonly Label title,detail;
    readonly FlowLayoutPanel rows;
    readonly Panel card;
    readonly Button accept,reject;
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer {Interval=300};
    Device[] entries;
    string shown;
    static Label Caption(string text,int size,Color color,bool bold=false) {
        return new Label {Text=text,Font=new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular),
            ForeColor=color,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft};
    }
    static Button ActionButton(string text,bool primary) {
        var button=new Button {Text=text,FlatStyle=FlatStyle.Flat,BackColor=primary?Green:Color.White,
            ForeColor=primary?Color.White:Muted,Font=new Font("Segoe UI",10),Cursor=Cursors.Hand,Height=36};
        button.FlatAppearance.BorderSize=primary?0:1;button.FlatAppearance.BorderColor=Color.FromArgb(214,222,216);
        return button;
    }
    public PanelWindow(Receiver r) {
        receiver=r;Text="AudioDelivery";BackColor=Paper;ForeColor=Ink;
        AutoScaleMode=AutoScaleMode.Dpi;AutoScaleDimensions=new SizeF(96,96);
        ClientSize=new Size(490,410);FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=false;
        StartPosition=FormStartPosition.CenterScreen;
        var mark=new SignalMark {Location=new Point(24,22)}; Controls.Add(mark);
        var brand=Caption("AudioDelivery",19,Ink,true);brand.SetBounds(86,19,370,34);Controls.Add(brand);
        var machine=Caption(Environment.MachineName,10,Muted);machine.SetBounds(87,53,370,24);Controls.Add(machine);
        card=new Panel {BackColor=Color.White};card.SetBounds(24,96,442,156);Controls.Add(card);
        var accent=new Panel {BackColor=Green};accent.SetBounds(0,0,4,156);card.Controls.Add(accent);
        title=Caption("",19,Ink,true);title.SetBounds(20,14,405,40);card.Controls.Add(title);
        detail=Caption("",11,Muted);detail.SetBounds(21,54,399,46);card.Controls.Add(detail);
        accept=ActionButton("Подключить",true);accept.SetBounds(20,106,125,36);card.Controls.Add(accept);
        reject=ActionButton("Отклонить",false);reject.SetBounds(153,106,110,36);card.Controls.Add(reject);
        accept.Click+=(s,e)=>Decide(true);reject.Click+=(s,e)=>Decide(false);
        var heading=Caption("Сохранённые телефоны",12,Ink,true);heading.SetBounds(24,267,430,30);Controls.Add(heading);
        rows=new FlowLayoutPanel {FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true};
        rows.SetBounds(24,303,442,90);Controls.Add(rows);
        timer.Tick+=(s,e)=>RefreshDevices();timer.Start();RefreshDevices();
        FormClosed+=(s,e)=>timer.Dispose();
    }
    void Decide(bool allow) {
        try {receiver.Decide(shown,allow); RefreshDevices();}catch(Exception e){MessageBox.Show(e.Message,Text);}
    }
    void RefreshDevices() {
        shown=receiver.Digits;
        var saved=receiver.Devices();
        bool request=shown!=null;
        accept.Visible=reject.Visible=request;
        if(request) {
            title.Text=shown.Substring(0,3)+"  "+shown.Substring(3);
            detail.Text="Сверьте цифры на телефоне "+receiver.PendingName+".";
        } else {
            bool idle=receiver.Status=="Ожидание телефона";
            title.Text=idle?"Готов к подключению":receiver.Status.StartsWith("Трансляция")?"Звук с телефона":"Приёмник недоступен";
            detail.Text=idle?(saved.Length==0?"На телефоне откройте AudioDelivery и нажмите «Добавить ПК».":"Включите «Звук на ПК» на сохранённом телефоне."):receiver.Status;
        }
        int height=request?156:109;card.Height=height;
        if(entries!=null && entries.SequenceEqual(saved))return;
        entries=saved;
        while(rows.Controls.Count>0)rows.Controls[0].Dispose();
        if(saved.Length==0){var empty=Caption("Пока нет подключённых телефонов",10,Muted);empty.Size=new Size(403,34);rows.Controls.Add(empty);}
        foreach(var device in saved) {
            var row=new Panel {Size=new Size(408,38),Margin=new Padding(0,0,0,4)};
            var name=Caption(device.Name,11,Ink);name.SetBounds(0,0,305,36);row.Controls.Add(name);
            var forget=ActionButton("Забыть",false);forget.SetBounds(315,0,89,34);row.Controls.Add(forget);
            forget.Click+=(s,e)=>{if(MessageBox.Show("Забыть "+device.Name+"?",Text,MessageBoxButtons.YesNo)==DialogResult.Yes)
                try {receiver.Forget(device.Id);} catch(Exception ex){MessageBox.Show(ex.Message,Text);}};
            rows.Controls.Add(row);
        }
    }
    [STAThread]
    static void Main() {
        Application.EnableVisualStyles();
        try {
            string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AudioDelivery");
            using(var r=new Receiver(Path.Combine(folder,"devices.dat"),Receiver.Port)) {
                var worker=new Thread(r.Run) {IsBackground=true};worker.Start();
                Application.Run(new PanelWindow(r));
            }
        } catch(Exception e){MessageBox.Show(e.Message,"AudioDelivery");}
    }
}
