using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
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
    readonly Dictionary<string,Label> sourceStates=new Dictionary<string,Label>();
    readonly Destinations destinations;
    readonly ComboBox target=new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList};
    readonly Button transmit=ActionButton("Передавать",true);
    readonly Button addPc=ActionButton("Добавить ПК",false);
    readonly Button forgetPc=ActionButton("Забыть",false);
    readonly Label sendState=Caption("Выберите компьютер для передачи системного звука.",10,Muted);
    PcSender sender;
    bool pairing;
    int operation;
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
        receiver=r;
        destinations=new Destinations(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AudioDelivery"));
        Text="AudioDelivery";BackColor=Paper;ForeColor=Ink;
        AutoScaleMode=AutoScaleMode.Dpi;AutoScaleDimensions=new SizeF(96,96);
        ClientSize=new Size(490,650);FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=false;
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
        var heading=Caption("Источники звука",12,Ink,true);heading.SetBounds(24,267,430,30);Controls.Add(heading);
        rows=new FlowLayoutPanel {FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true};
        rows.SetBounds(24,303,442,160);
        var sendingHeading=Caption("Передача на другой ПК",12,Ink,true);sendingHeading.SetBounds(24,480,442,28);Controls.Add(sendingHeading);
        target.SetBounds(24,518,274,30);target.Font=new Font("Segoe UI",11);Controls.Add(target);
        transmit.SetBounds(310,515,156,36);Controls.Add(transmit);
        addPc.SetBounds(24,557,132,34);Controls.Add(addPc);
        forgetPc.SetBounds(166,557,90,34);Controls.Add(forgetPc);
        sendState.SetBounds(24,598,442,43);Controls.Add(sendState);
        ReloadTargets();
        target.SelectedIndexChanged+=(s,e)=>{
            if(sender!=null)StopSending();
            var d=target.SelectedItem as Destination;
            if(d!=null)try{destinations.Select(d.Id);}catch(Exception ex){sendState.Text=ex.Message;}
        };
        addPc.Click+=async(s,e)=>await AddComputer();
        forgetPc.Click+=(s,e)=>{
            var d=target.SelectedItem as Destination;if(d==null)return;
            if(MessageBox.Show("Забыть "+d.Name+"?",Text,MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
            StopSending();
            try{destinations.Forget(d);ReloadTargets();}catch(Exception ex){MessageBox.Show(ex.Message,Text);}
        };
        transmit.Click+=(s,e)=>{
            if(sender!=null){StopSending();return;}
            var d=target.SelectedItem as Destination;if(d==null)return;
            sender=new PcSender(d,receiver);sender.Start();transmit.Text="Остановить";
        };Controls.Add(rows);
        timer.Tick+=(s,e)=>RefreshDevices();timer.Start();RefreshDevices();
        FormClosed+=(s,e)=>{operation++;timer.Dispose();StopSending();};
    }
    void ReloadTargets(){
        target.Items.Clear();foreach(var d in destinations.Items)target.Items.Add(d);
        if(target.Items.Count>0){
            var selected=destinations.Items.FirstOrDefault(d=>d.Id==destinations.Selected);
            target.SelectedItem=selected ?? destinations.Items.Last();
        }
    }
    void StopSending(){if(sender!=null){sender.Dispose();sender=null;}transmit.Text="Передавать";}
    async Task AddComputer(){
        if(pairing)return;
        pairing=true;int ticket=++operation;
        Form approval=null;
        try{
            sendState.Text="Поиск компьютеров…";
            var found=await Task.Run(()=>{using(var link=new PcLink())return link.Discover(receiver.PcId);});
            if(ticket!=operation)return;
            if(found.Length==0)throw new IOException("Откройте AudioDelivery на другом ПК в той же сети.");
            Destination selected=found[0];
            if(found.Length>1){
                using(var choose=new Form {Text="Выберите компьютер",ClientSize=new Size(360,230),StartPosition=FormStartPosition.CenterParent}){
                    var list=new ListBox {Dock=DockStyle.Fill};list.Items.AddRange(found);
                    var ok=ActionButton("Выбрать",true);ok.Dock=DockStyle.Bottom;ok.DialogResult=DialogResult.OK;
                    choose.Controls.Add(list);choose.Controls.Add(ok);
                    if(choose.ShowDialog(this)!=DialogResult.OK||list.SelectedItem==null)return;
                    selected=(Destination)list.SelectedItem;
                }
            }
            var pc=selected;
            string digits=await Task.Run(()=>{using(var link=new PcLink())return link.BeginPair(pc);});
            if(ticket!=operation)return;
            approval=new Form {Text=pc.Name,ClientSize=new Size(410,170),BackColor=Paper,StartPosition=FormStartPosition.CenterParent};
            var number=Caption(digits.Substring(0,3)+"  "+digits.Substring(3),28,Ink,true);number.SetBounds(24,20,360,50);
            var help=Caption("Сверьте цифры и нажмите «Подключить» на принимающем компьютере.",11,Muted);help.SetBounds(24,80,360,65);
            approval.Controls.Add(number);approval.Controls.Add(help);approval.Show(this);
            bool cancelled=false;approval.FormClosed+=(s,e)=>cancelled=true;
            var deadline=DateTime.UtcNow.AddSeconds(45);bool approved=false;
            while(ticket==operation&&!cancelled&&DateTime.UtcNow<deadline){
                approved=await Task.Run(()=>{
                    try{using(var link=new PcLink())link.Connect(pc,"pair");return true;}
                    catch(IOException){return false;}
                });
                if(approved)break;
            }
            if(ticket!=operation||cancelled)return;
            if(!approved)throw new IOException("Запрос не подтверждён.");
            destinations.Add(pc);ReloadTargets();sendState.Text="Сохранён компьютер "+pc.Name;
        }catch(Exception e){if(ticket==operation){sendState.Text="Подключение не завершено";MessageBox.Show(this,e.Message,Text);}}
        finally{if(approval!=null)approval.Dispose();pairing=false;}
    }
    void Decide(bool allow) {
        try {receiver.Decide(shown,allow); RefreshDevices();}catch(Exception e){MessageBox.Show(e.Message,Text);}
    }
    void RefreshDevices() {
        addPc.Enabled=!pairing && sender==null;
        target.Enabled=!pairing && sender==null;
        transmit.Enabled=!pairing && target.SelectedItem!=null;
        forgetPc.Enabled=!pairing && target.SelectedItem!=null;
        if(sender!=null)sendState.Text=sender.Status;
        foreach(var entry in sourceStates)entry.Value.Text=receiver.IsActive(entry.Key)?"Принимаем звук":"Ожидание";
        shown=receiver.Digits;
        var saved=receiver.Devices();
        bool request=shown!=null;
        accept.Visible=reject.Visible=request;
        if(request) {
            title.Text=shown.Substring(0,3)+"  "+shown.Substring(3);
            detail.Text= "Сверьте цифры на устройстве "+receiver.PendingName+".";
        } else {
            bool idle=receiver.Status=="Ожидание телефона";
            title.Text=idle?"Готов к подключению":receiver.Status.StartsWith("Трансляция")?"Принимаем звук":sender!=null?(sender.Connected?"Передаём звук":"Подключение…"):receiver.Status.StartsWith("Восстанавливаем")?"Восстанавливаем связь":"Приёмник недоступен";
            detail.Text=sender!=null?sender.Status:idle?(saved.Length==0?"На источнике звука откройте AudioDelivery и нажмите «Добавить ПК».":"Включите передачу на телефоне или другом компьютере."):receiver.Status;
        }
        int height=request?156:109;card.Height=height;
        if(entries!=null && entries.SequenceEqual(saved))return;
        entries=saved;sourceStates.Clear();
        while(rows.Controls.Count>0)rows.Controls[0].Dispose();
        if(saved.Length==0){var empty=Caption("Добавьте телефон или другой компьютер",10,Muted);empty.Size=new Size(403,34);rows.Controls.Add(empty);}
        foreach(var device in saved) {
            var row=new Panel {Size=new Size(408,85),Margin=new Padding(0,0,0,4)};
            var name=Caption(device.Name,11,Ink);name.SetBounds(0,0,290,30);row.Controls.Add(name);
            var forget=ActionButton("Забыть",false);forget.SetBounds(315,0,89,34);row.Controls.Add(forget);
            forget.Click+=(s,e)=>{if(MessageBox.Show("Забыть "+device.Name+"?",Text,MessageBoxButtons.YesNo)==DialogResult.Yes)
                try {receiver.Forget(device.Id);} catch(Exception ex){MessageBox.Show(ex.Message,Text);}};
            var volume=new TrackBar {Minimum=0,Maximum=100,Value=receiver.Volume(device.Id),TickStyle=TickStyle.None,SmallChange=5,LargeChange=10};
            volume.SetBounds(0,34,290,40);row.Controls.Add(volume);
            volume.ValueChanged+=(s,e)=>receiver.SetVolume(device.Id,volume.Value);
            var activity=Caption("",9,Muted);activity.SetBounds(315,38,90,30);row.Controls.Add(activity);
            sourceStates[device.Id]=activity;
            rows.Controls.Add(row);
        }
    }
    [STAThread]
    internal static void Launch() {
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
