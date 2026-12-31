using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows.Forms;

sealed class Surface : Panel {
    public Surface(){BackColor=Color.White;}
    protected override void OnResize(EventArgs e){base.OnResize(e);if(Width<24||Height<24)return;
        using(var path=new GraphicsPath()){
            int d=24;path.AddArc(0,0,d,d,180,90);path.AddArc(Width-d,0,d,d,270,90);path.AddArc(Width-d,Height-d,d,d,0,90);path.AddArc(0,Height-d,d,d,90,90);path.CloseFigure();
            var previous=Region;Region=new Region(path);if(previous!=null)previous.Dispose();
        }
    }
}
sealed class PanelWindow : UiWindow {
    static readonly Color Paper=Color.FromArgb(246,248,245), Ink=Color.FromArgb(27,44,38),
        Muted=Color.FromArgb(83,99,90), Green=Color.FromArgb(28,83,61);
    readonly Receiver receiver;
    DiagnosticsView diagnostics;
    DateTime diagnosticRefresh;
    readonly Label title,detail;
    readonly ScrollArea rows;
    readonly Panel card;
    readonly Button accept,reject;
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer {Interval=300};
    Device[] entries;
    readonly Dictionary<string,Label> sourceStates=new Dictionary<string,Label>();
    readonly Destinations destinations;
    readonly UiSelect target=new UiSelect();
    readonly UiSlider gain=new UiSlider(OutputGain.MaximumDb,1," дБ"){AccessibleName="Усиление исходящего звука"};
    readonly Label gainValue=Caption("0 дБ",10,Green,true);
    readonly Button transmit=ActionButton("Передавать",true);
    readonly Button addPc=ActionButton("Добавить ПК",false);
    readonly Button forgetPc=ActionButton("Забыть",false);
    readonly Label sendState=Caption("",10,Muted);
    PcSender sender;
    CancellationTokenSource pairing;
    Form approval;
    bool closed;
    PairRequest shown;
    static Label Caption(string text,int size,Color color,bool bold=false) {
        return new Label {Text=text,Font=new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular),
            ForeColor=color,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft};
    }
    static Button ActionButton(string text,bool primary) {return new UiButton {Text=text,Primary=primary};}
    public PanelWindow(Receiver r):base("AudioDelivery",480,708) {
        receiver=r;
        destinations=new Destinations(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AudioDelivery"));
        StartPosition=FormStartPosition.CenterScreen;
        var minimize=new UiButton {Glyph="minus",AccessibleName="Свернуть"};minimize.SetBounds(394,12,30,28);Controls.Add(minimize);minimize.Click+=(s,e)=>WindowState=FormWindowState.Minimized;
        var mark=new PictureBox {Image=UI.Logo,SizeMode=PictureBoxSizeMode.Zoom};mark.SetBounds(24,62,48,48);Controls.Add(mark);
        var brand=Caption("AudioDelivery",21,Ink,true);brand.SetBounds(86,61,300,48);Controls.Add(brand);
        var settings=new UiButton {Glyph="settings",AccessibleName="Настройки"};settings.SetBounds(414,66,40,40);Controls.Add(settings);settings.Click+=(s,e)=>DesktopHost.Settings(this);
        card=new Surface();card.SetBounds(24,132,432,138);Controls.Add(card);
        title=Caption("",19,Ink,true);title.SetBounds(20,12,392,38);card.Controls.Add(title);
        detail=Caption("",10,Muted);detail.SetBounds(20,51,392,30);card.Controls.Add(detail);
        accept=ActionButton("Подключить",true);accept.SetBounds(20,88,135,34);card.Controls.Add(accept);
        reject=ActionButton("Отклонить",false);reject.SetBounds(165,88,122,34);card.Controls.Add(reject);
        accept.Click+=(s,e)=>Decide(true);reject.Click+=(s,e)=>Decide(false);
        var heading=Caption("Устройства",12,Ink,true);heading.SetBounds(24,286,194,28);Controls.Add(heading);
        var receiveSwitch=new UiSwitch {Text="Принимать звук",Checked=receiver.Receiving,BackColor=Paper,Font=heading.Font};
        receiveSwitch.SetBounds(248,282,208,36);Controls.Add(receiveSwitch);
        receiveSwitch.Click+=(s,e)=>{
            try{receiver.SetReceiving(receiveSwitch.Checked);}
            catch(Exception ex){receiveSwitch.Checked=receiver.Receiving;UI.Error(this,ex.Message);}
            RefreshDevices();
        };
        rows=new ScrollArea();rows.SetBounds(24,322,432,178);Controls.Add(rows);
        var sendingHeading=Caption("Передача",12,Ink,true);sendingHeading.SetBounds(24,514,110,28);Controls.Add(sendingHeading);
        var gainLabel=Caption("Усиление",10,Muted);gainLabel.SetBounds(141,514,78,28);Controls.Add(gainLabel);
        gain.SetBounds(221,510,166,36);Controls.Add(gain);
        gainValue.TextAlign=ContentAlignment.MiddleRight;
        gainValue.SetBounds(388,514,68,28);Controls.Add(gainValue);
        gain.ValueChanged+=(s,e)=>{
            var d=target.SelectedItem as Destination;
            if(d!=null)d.GainDb=gain.Value;
            gainValue.Text=gain.Value==0?"0 дБ":"+"+gain.Value+" дБ";
        };
        gain.MouseCaptureChanged+=(s,e)=>{if(!gain.Capture)SaveGain();};
        gain.KeyUp+=(s,e)=>SaveGain();
        target.SetBounds(24,552,256,40);Controls.Add(target);
        transmit.SetBounds(290,552,166,40);Controls.Add(transmit);
        addPc.Text="Добавить";addPc.SetBounds(24,604,104,34);Controls.Add(addPc);
        forgetPc.Text="Удалить";forgetPc.SetBounds(136,604,96,34);Controls.Add(forgetPc);
        sendState.SetBounds(242,602,214,36);Controls.Add(sendState);
        ReloadTargets();
        LoadGain();
        target.SelectedIndexChanged+=(s,e)=>{
            if(sender!=null)StopSending();
            LoadGain();
            var d=target.SelectedItem as Destination;
            if(d!=null)try{destinations.Select(d.Id);}catch(Exception ex){sendState.Text=ex.Message;}
        };
        addPc.Click+=async(s,e)=>await AddComputer();
        forgetPc.Click+=(s,e)=>{
            var d=target.SelectedItem as Destination;if(d==null)return;
            if(!UI.Confirm(this,d.Name))return;
            StopSending();
            try{destinations.Forget(d);ReloadTargets();}catch(Exception ex){UI.Error(this,ex.Message);}
        };
        transmit.Click+=(s,e)=>{
            if(sender!=null){StopSending();return;}
            var d=target.SelectedItem as Destination;if(d==null)return;
            sender=new PcSender(d,receiver,destinations.SaveAddress);sender.Start();transmit.Text="Остановить";UpdateSenderControls();
        };
        var mainView=new Panel {Bounds=new Rectangle(0,180,480,528),BackColor=Paper};
        var mainControls=Controls.Cast<Control>().Where(c=>c.Top>=132).ToArray();
        foreach(var control in mainControls){Controls.Remove(control);control.Top-=132;mainView.Controls.Add(control);}Controls.Add(mainView);
        diagnostics=new DiagnosticsView(
            ()=>sender==null?receiver.PlaybackOverview():sender.Status+"\n"+sender.Details,
            ()=>sender==null?receiver.DiagnosticSnapshot():sender.Status+"\n"+sender.Details
        ){Bounds=mainView.Bounds,Visible=false};Controls.Add(diagnostics);
        var soundTab=new UiButton {Text="Звук",Primary=true};soundTab.SetBounds(24,128,208,38);Controls.Add(soundTab);
        var diagnosticTab=new UiButton {Text="Диагностика"};diagnosticTab.SetBounds(240,128,216,38);Controls.Add(diagnosticTab);
        soundTab.Click+=(s,e)=>{diagnostics.Visible=false;mainView.Visible=true;soundTab.Primary=true;diagnosticTab.Primary=false;soundTab.Invalidate();diagnosticTab.Invalidate();};
        diagnosticTab.Click+=(s,e)=>{mainView.Visible=false;diagnostics.Visible=true;soundTab.Primary=false;diagnosticTab.Primary=true;soundTab.Invalidate();diagnosticTab.Invalidate();diagnostics.RefreshData();};
        VisibleChanged+=(s,e)=>{
            if(closed || Disposing)return;
            timer.Enabled=Visible;
            if(Visible)RefreshDevices();else CancelPairing();
        };
        timer.Tick+=(s,e)=>RefreshDevices();
        FormClosed+=(s,e)=>{
            closed=true;
            timer.Dispose();
            CancelPairing();
            StopSending();
            Diagnostics.Flush();
        };
    }
    void LoadGain(){
        var d=target.SelectedItem as Destination;
        gain.Enabled=d!=null;
        if(d==null){gain.Value=0;return;}
        try{d.GainDb=destinations.ReadGain(d);}
        catch(IOException){sendState.Text="Не удалось загрузить усиление";}
        catch(UnauthorizedAccessException){sendState.Text="Нет доступа к настройкам";}
        gain.Value=d.GainDb;
    }
    void SaveGain(){
        if(closed || Disposing)return;
        var d=target.SelectedItem as Destination;
        if(d==null)return;
        try{destinations.SaveGain(d);}
        catch(IOException){UI.Error(this,"Не удалось сохранить усиление.");}
        catch(UnauthorizedAccessException){UI.Error(this,"Нет доступа к настройкам.");}
    }
    void ReloadTargets(){
        var selected=destinations.Items.FirstOrDefault(d=>d.Id==destinations.Selected);
        target.SetItems(destinations.Items,selected ?? destinations.Items.LastOrDefault());
        UpdateSenderControls();
    }
    void UpdateSenderControls(){
        addPc.Enabled=target.Enabled=pairing==null && sender==null;
        transmit.Enabled=pairing==null && target.SelectedItem!=null;
        forgetPc.Enabled=sender==null && transmit.Enabled;
    }
    void StopSending(){
        if(sender!=null){sender.Dispose();sender=null;}
        if(!closed){transmit.Text="Передавать";UpdateSenderControls();}
    }
    bool ChooseSearch(out string host){
        host=null;
        using(var choose=new UiWindow("Добавить приёмник",396,230)){
            var search=ActionButton("Найти в сети",true);
            search.SetBounds(24,58,348,42);search.DialogResult=DialogResult.OK;
            var help=Caption("Или укажите IP-адрес с экрана приёмника",10,Muted);
            help.SetBounds(24,118,348,28);
            var box=new Surface();box.SetBounds(24,154,214,44);
            var input=new TextBox {BorderStyle=BorderStyle.None,ForeColor=Ink,Font=new Font("Segoe UI",12),
                AccessibleName="IP-адрес приёмника",MaxLength=15};
            input.SetBounds(14,10,186,24);box.Controls.Add(input);
            var direct=ActionButton("По IP",false);
            direct.SetBounds(248,154,124,44);direct.DialogResult=DialogResult.Yes;direct.Enabled=false;
            input.TextChanged+=(s,e)=>{direct.Enabled=input.Text.Trim().Length!=0;choose.AcceptButton=direct.Enabled?direct:search;};
            choose.Controls.AddRange(new Control[]{search,help,box,direct});
            choose.AcceptButton=search;
            var result=choose.ShowDialog(this);
            if(result==DialogResult.Yes)host=input.Text.Trim();
            return result==DialogResult.OK || result==DialogResult.Yes;
        }
    }
    Destination ChooseDestination(Destination[] found) {
        if(found.Length==1)return found[0];
        using(var choose=new UiWindow("Выберите устройство",380,300)){
            var list=new UiSelect();list.SetBounds(24,78,332,42);list.SetItems(found,found[0]);
            var ok=ActionButton("Выбрать",true);ok.SetBounds(232,232,124,40);ok.DialogResult=DialogResult.OK;
            choose.Controls.Add(list);choose.Controls.Add(ok);choose.AcceptButton=ok;
            return choose.ShowDialog(this)==DialogResult.OK?list.SelectedItem as Destination:null;
        }
    }
    void CancelPairing(){
        if(pairing!=null)pairing.Cancel();
        if(UI.Available(approval))approval.Close();
    }
    static Task<bool> KnownPeer(Destination pc,CancellationToken token){
        return Task.Run(()=>{
            using(var link=new PcLink(()=>token.IsCancellationRequested)){
                try{link.Connect(pc,"pair");return true;}
                catch(IOException){return false;}
            }
        },token);
    }
    async Task ConfirmPair(Destination pc,CancellationTokenSource attempt){
        var token=attempt.Token;
        string digits=await Task.Run(()=>{
            using(var link=new PcLink(()=>token.IsCancellationRequested))return link.BeginPair(pc);
        },token);
        token.ThrowIfCancellationRequested();
        using(var prompt=new UiWindow(pc.Name,410,210)){
            var number=Caption(digits.Substring(0,3)+"  "+digits.Substring(3),28,Ink,true);number.SetBounds(24,64,360,50);
            var help=Caption("Сверьте код и подтвердите на приёмнике.",11,Muted);help.SetBounds(24,124,360,60);
            prompt.Controls.Add(number);prompt.Controls.Add(help);
            prompt.FormClosed+=(s,e)=>{if(approval==prompt)attempt.Cancel();};
            approval=prompt;
            try{
                prompt.Show(this);
                var deadline=DateTime.UtcNow.AddSeconds(45);
                while(DateTime.UtcNow<deadline){
                    if(await KnownPeer(pc,token))return;
                    token.ThrowIfCancellationRequested();
                }
                throw new IOException("Запрос не подтверждён.");
            }finally{approval=null;}
        }
    }
    async Task AddComputer(){
        if(pairing!=null || sender!=null || !UI.Available(this))return;
        string host;if(!ChooseSearch(out host) || !UI.Available(this))return;
        var attempt=pairing=new CancellationTokenSource();
        var token=attempt.Token;
        UpdateSenderControls();
        try{
            sendState.Text="Поиск устройств…";
            var found=await Task.Run(()=>{
                using(var link=new PcLink(()=>token.IsCancellationRequested))return link.Discover(receiver.PcId,host);
            },token);
            token.ThrowIfCancellationRequested();
            if(found.Length==0)throw new IOException(host==null?"Включите приём на телефоне или ПК в той же сети.":
                "Приёмник не ответил. Проверьте IP-адрес и включите приём звука.");
            var pc=ChooseDestination(found);
            token.ThrowIfCancellationRequested();
            if(pc==null){sendState.Text="";return;}
            // A changed address must be proven with the saved key before reuse.
            var saved=destinations.Items.FirstOrDefault(d=>d.Id==pc.Id);
            bool known=false;
            if(saved!=null){
                pc.Key=saved.Key;pc.Link=saved.Link;
                known=await KnownPeer(pc,token);
                token.ThrowIfCancellationRequested();
                if(known)pc.Name=saved.Name;
            }
            if(!known)await ConfirmPair(pc,attempt);
            token.ThrowIfCancellationRequested();
            destinations.Add(pc);destinations.Selected=pc.Id;ReloadTargets();
            sendState.Text=known?"Уже подключён":"Подключён";
        }catch(OperationCanceledException){
            if(!token.IsCancellationRequested)throw;
        }catch(Exception e){
            if(!token.IsCancellationRequested && UI.Available(this)){
                sendState.Text="Подключение не завершено";
                UI.Error(this,e.Message);
            }
        }finally{
            pairing=null;
            attempt.Dispose();
            if(!closed && !Disposing && !IsDisposed){
                if(token.IsCancellationRequested)sendState.Text="";
                UpdateSenderControls();
            }
        }
    }
    bool ChooseReplacement(PairRequest request,Device[] candidates,out Device replace){
        replace=null;
        using(var dialog=new UiWindow("Совпадает имя устройства",420,290)){
            var code=Caption(request.Digits.Substring(0,3)+"  "+request.Digits.Substring(3),20,Ink,true);
            code.SetBounds(24,48,372,42);
            var hint=Caption("Сверьте код. Заменять можно только свою старую запись. Её доступ будет отозван.",10,Muted);
            hint.SetBounds(24,92,372,52);
            var list=new UiSelect();list.SetBounds(24,152,372,42);list.SetItems(candidates,candidates[0]);
            var add=ActionButton("Добавить отдельно",true);add.SetBounds(24,224,208,42);add.DialogResult=DialogResult.OK;
            var swap=ActionButton("Заменить",false);swap.SetBounds(244,224,152,42);swap.DialogResult=DialogResult.Yes;
            dialog.Controls.AddRange(new Control[]{code,hint,list,add,swap});
            var result=dialog.ShowDialog(this);
            if(result==DialogResult.Yes)replace=list.SelectedItem as Device;
            return result==DialogResult.OK || replace!=null;
        }
    }
    void Decide(bool allow) {
        // Modal dialogs run a nested message loop. A timer may have displayed
        // a different request by the time the dialog returns.
        var request=shown;
        if(request==null)return;
        Device replace=null;
        if(allow){
            var candidates=receiver.Replacements(request);
            if(candidates.Length>0 && !ChooseReplacement(request,candidates,out replace))return;
        }
        if(!UI.Available(this))return;
        if(!receiver.Decide(request,allow,replace))UI.Error(this,"Запрос истёк или устройство уже подключилось.");
        RefreshDevices();
    }
    void RefreshDevices() {
        if(closed || !UI.Available(this) || OwnedForms.Any(f=>f.Visible && f.Modal))return;
        if(diagnostics!=null && diagnostics.Visible && DateTime.UtcNow>=diagnosticRefresh){diagnosticRefresh=DateTime.UtcNow.AddSeconds(1);diagnostics.RefreshData();}
        var failure=receiver.TakePairingError();
        if(failure!=null){UI.Error(this,failure);return;}
        if(sender!=null)sendState.Text=sender.Status;
        foreach(var entry in sourceStates)entry.Value.Text=receiver.IsActive(entry.Key)?"В эфире":"Ожидание";
        shown=receiver.Pending;
        var saved=receiver.Devices();
        bool request=shown!=null;
        accept.Visible=reject.Visible=request;
        if(request) {
            title.Text=shown.Digits.Substring(0,3)+"  "+shown.Digits.Substring(3);
            detail.Text=shown.Name+" · сверьте код";
        } else {
            bool idle=receiver.Status=="Ожидание телефона";
            title.Text=sender==null && !receiver.Receiving?"Приём выключен":idle?"Готов":receiver.Status.StartsWith("Трансляция")?"Принимаем":sender!=null?(sender.Connected?"Передаём":"Подключение…"):receiver.Status.StartsWith("Восстанавливаем")?"Восстанавливаем связь":"Приёмник недоступен";
            detail.Text=sender!=null?sender.Status:idle || !receiver.Receiving?Environment.MachineName:receiver.Status;
        }
        card.Height=138;
        if(entries!=null && entries.SequenceEqual(saved))return;
        entries=saved;sourceStates.Clear();
        while(rows.Content.Controls.Count>0)rows.Content.Controls[0].Dispose();
        if(saved.Length==0){var empty=Caption("Нет устройств",10,Muted);empty.Size=new Size(403,34);rows.Content.Controls.Add(empty);}
        foreach(var device in saved) {
            var row=new Surface {Size=new Size(412,80),Margin=new Padding(0,0,0,8)};
            var name=Caption(device.ToString(),11,Ink);name.SetBounds(12,0,278,30);row.Controls.Add(name);
            var forget=new UiButton {Glyph="close",AccessibleName="Удалить "+device.Name};forget.SetBounds(370,10,30,28);row.Controls.Add(forget);
            forget.Click+=(s,e)=>{if(UI.Confirm(this,device.ToString()))
                try {receiver.Forget(device.Id);} catch(Exception ex){UI.Error(this,ex.Message);}};
            var volume=new UiSlider {Value=receiver.Volume(device.Id),BackColor=Color.White};
            volume.SetBounds(8,34,282,40);row.Controls.Add(volume);
            volume.ValueChanged+=(s,e)=>receiver.SetVolume(device.Id,volume.Value);
            var activity=Caption("",9,Muted);activity.SetBounds(300,40,100,26);row.Controls.Add(activity);
            sourceStates[device.Id]=activity;
            rows.Content.Controls.Add(row);
        }
    }
    [STAThread]
    internal static void Launch() {
        Application.EnableVisualStyles();
        try {
            string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AudioDelivery");
            bool first;
            using(var instance=new Mutex(true,"Local\\AudioDelivery.Instance",out first))
            using(var reopen=new EventWaitHandle(false,EventResetMode.AutoReset,"Local\\AudioDelivery.Open")) {
            if(!first){reopen.Set();return;}
            using(var r=new Receiver(Path.Combine(folder,"devices.dat"),Receiver.Port)) {
                var worker=new Thread(r.Run) {IsBackground=true};worker.Start();
                using(var panel=new PanelWindow(r))using(var host=new DesktopHost(panel,r,reopen))Application.Run(panel);
            }
            }
        } catch(Exception e){UI.Error(null,e.Message);}
    }
}
