using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows.Forms;


class Surface : Panel {
    public int Radius=24;
    public Surface(){DoubleBuffered=true;BackColor=Color.White;}
    protected override void OnPaintBackground(PaintEventArgs e){
        e.Graphics.Clear(Parent==null?UI.Canvas:Parent.BackColor);
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        UI.Fill(e.Graphics,ClientRectangle,BackColor,Radius);
    }
}
sealed class UiGlyph : Control {
    string symbol;
    public string Symbol { get{return symbol;}set{if(symbol!=value){symbol=value;Invalidate();}} }
    public UiGlyph(string symbol){this.symbol=symbol;ForeColor=UI.Ink;DoubleBuffered=true;TabStop=false;}
    protected override void OnPaint(PaintEventArgs e){
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        UI.Glyph(e.Graphics,symbol,ClientRectangle,ForeColor);
    }
}
sealed class PanelWindow : UiWindow {
    static readonly Color Ink=UI.TextColor, Muted=UI.Muted;
    readonly Receiver receiver;
    readonly DiagnosticsView diagnostics;
    readonly UiButton chart=new UiButton {Glyph="chart",AccessibleName="Диагностика"};
    readonly ModePicker tabs;
    readonly Label localName=UI.Text("");
    readonly UiGlyph editName=new UiGlyph("pencil");
    readonly UiMotion reveal;
    Control currentPage;
    readonly Panel sending=new Panel(),receiving=new Panel();
    readonly UiSwitch receiveSwitch=new UiSwitch {Text="Принимать звук"};
    readonly UiSwitch share=new UiSwitch {Text="Передавать название и исполнителя"};
    readonly UiSwitch controls=new UiSwitch {Text="Разрешить управление плеером"};
    readonly UiGlyph antenna=new UiGlyph("station");
    DateTime diagnosticRefresh;
    readonly Label title=UI.Text("",12,true),detail=UI.Text("");
    readonly ScrollArea rows=new ScrollArea();
    readonly Button accept=ActionButton("Подключить",true),reject=ActionButton("Отклонить",false);
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer {Interval=300};
    Device[] entries;
    readonly Dictionary<string,SourceCard> cards=new Dictionary<string,SourceCard>();
    readonly System.Windows.Forms.Timer dragScroll=new System.Windows.Forms.Timer {Interval=25};
    Control grip;
    SourceCard moving;
    int fromSlot,toSlot,gripOffset,pressY;
    readonly Destinations destinations;
    readonly UiSelect target=new UiSelect();
    readonly UiSlider gain=new UiSlider(OutputGain.MaximumDb,1," дБ"){AccessibleName="Усиление исходящего звука"};
    readonly Label gainValue=UI.Text("0 дБ",11,true);
    readonly Button transmit=ActionButton("Передавать звук",true);
    readonly UiButton addPc=new UiButton {Text="Добавить приёмник"};
    readonly DeviceActions pcActions=new DeviceActions {AccessibleName="Настройки приёмника"};
    readonly Label sendState=UI.Text("");
    readonly Label sendTitle=UI.Text("",15,true);
    readonly Label sourceHeading=UI.Text("Источники",14,true);
    readonly Label noSources=UI.Text("Сопряжённых устройств пока нет.");
    PcSender sender;
    CancellationTokenSource pairing;
    Form approval;
    bool closed,receiveMode;
    PairRequest shown;
    static Label Caption(string text,int size,Color color,bool bold=false) {
        var label=UI.Text(text,size,bold);label.ForeColor=color;return label;
    }
    static Button ActionButton(string text,bool primary) {return new UiButton {Text=text,Primary=primary};}
    static void Place(Control parent,Control item,int x,int y,int width,int height){
        item.SetBounds(x,y,width,height);
        parent.Controls.Add(item);
    }
    public PanelWindow(Receiver r,string folder=null):base("AudioDelivery",480,708,true) {
        receiver=r;
        destinations=new Destinations(folder??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AudioDelivery"));
        StartPosition=FormStartPosition.CenterScreen;
        var mark=new PictureBox {Image=UI.Logo,SizeMode=PictureBoxSizeMode.Zoom};
        Place(this,mark,24,45,48,48);
        var brand=UI.Text("AudioDelivery",19,true);
        Place(this,brand,82,35,252,38);
        Place(this,localName,83,72,238,24);
        Place(this,editName,322,73,20,22);
        editName.ForeColor=UI.Muted;
        RefreshName();
        var settings=new UiButton {Glyph="settings",AccessibleName="Настройки"};
        Place(this,chart,360,48,42,42);
        Place(this,settings,414,48,42,42);
        foreach(var control in new Control[]{settings,brand,localName,editName}){
            control.Cursor=Cursors.Hand;
            control.Click+=(s,e)=>{DesktopHost.Settings(this,receiver);RefreshName();RefreshDevices();};
        }
        tabs=new ModePicker(input=>ShowMode(input,false));
        Place(this,tabs,24,110,432,44);
        Place(this,receiving,24,172,454,530);
        Place(this,sending,24,172,432,530);
        MakeReceiver();MakeSender();
        diagnostics=new DiagnosticsView(
            ()=>sender==null?receiver.PlaybackOverview():sender.Status+"\n"+sender.Details,
            ()=>sender==null?receiver.DiagnosticSnapshot():sender.Status+"\n"+sender.Details
        ){Bounds=new Rectangle(0,172,480,530),Visible=false};Controls.Add(diagnostics);
        chart.Click+=(s,e)=>ShowMode(receiveMode,!diagnostics.Visible);
        reveal=new UiMotion(this,t=>currentPage.Top=172+(int)Math.Round((1-t)*10));
        ShowMode(receiver.Receiving,false);
        VisibleChanged+=(s,e)=>{
            if(closed || Disposing)return;
            timer.Enabled=Visible;
            if(Visible)RefreshDevices();else {EndMove(false);CancelPairing();}
        };
        timer.Tick+=(s,e)=>RefreshDevices();
        dragScroll.Tick+=(s,e)=>PreviewMove(true);
        KeyDown+=(s,e)=>{
            if(grip!=null && e.KeyCode==Keys.Escape){EndMove(false);e.SuppressKeyPress=true;}
        };
        FormClosed+=(s,e)=>{
            closed=true;
            EndMove(false);
            dragScroll.Dispose();
            timer.Dispose();
            CancelPairing();
            StopSending();
            Diagnostics.Flush();
        };
    }
    void RefreshName(){
        localName.Text=receiver.LocalName;
        localName.Width=Math.Min(238,TextRenderer.MeasureText(localName.Text,localName.Font).Width+1);
        editName.Left=localName.Right+1;
    }
    void ShowMode(bool input,bool showDiagnostics){
        receiveMode=input;
        chart.Primary=showDiagnostics;
        chart.Invalidate();
        tabs.ShowReceiver(input);
        Control next=showDiagnostics?(Control)diagnostics:input?receiving:sending;
        bool changing=next!=currentPage;
        currentPage=next;
        receiving.Visible=!showDiagnostics && input;
        sending.Visible=!showDiagnostics && !input;
        diagnostics.Visible=showDiagnostics;
        if(showDiagnostics)diagnostics.RefreshData();
        if(changing)reveal.Start(170);
    }
    void MakeReceiver(){
        var card=new Surface();
        Place(receiving,card,0,0,432,118);
        receiveSwitch.Checked=receiver.Receiving;
        receiveSwitch.Font=new Font("Segoe UI",14,FontStyle.Bold);
        Place(card,receiveSwitch,20,10,392,42);
        Place(card,antenna,16,58,32,36);
        Place(card,title,56,50,352,28);
        Place(card,detail,56,77,356,25);
        Place(card,accept,20,66,190,38);
        Place(card,reject,222,66,190,38);
        accept.Visible=reject.Visible=false;
        accept.Click+=(s,e)=>Decide(true);reject.Click+=(s,e)=>Decide(false);
        receiveSwitch.Click+=(s,e)=>{
            try{receiver.SetReceiving(receiveSwitch.Checked);}
            catch(Exception ex){receiveSwitch.Checked=receiver.Receiving;UI.Error(this,ex.Message);}
            RefreshDevices();
        };
        Place(receiving,sourceHeading,0,126,432,34);
        Place(receiving,noSources,1,166,430,36);
        Place(receiving,rows,0,166,451,362);
    }
    void MakeSender(){
        var device=new Surface();
        Place(sending,device,0,0,432,244);
        Place(device,sendTitle,20,12,392,34);
        Place(device,sendState,20,46,392,26);
        Place(device,target,20,79,344,43);
        Place(device,pcActions,372,79,40,43);
        transmit.Font=new Font("Segoe UI",11,FontStyle.Bold);
        Place(device,transmit,20,135,392,46);
        Place(device,addPc,20,189,392,38);
        var gainCard=new Surface();
        Place(sending,gainCard,0,260,432,99);
        Place(gainCard,UI.Text("Усиление передачи",12,true),20,12,282,32);
        gainValue.TextAlign=ContentAlignment.MiddleRight;
        Place(gainCard,gainValue,316,12,96,32);
        Place(gainCard,gain,14,46,404,38);
        gain.ValueChanged+=(s,e)=>{
            var d=target.SelectedItem as Destination;
            if(d!=null)d.GainDb=gain.Value;
            gainValue.Text=gain.Value==0?"0 дБ":"+"+gain.Value+" дБ";
        };
        gain.MouseCaptureChanged+=(s,e)=>{if(!gain.Capture)SaveGain();};
        gain.KeyUp+=(s,e)=>SaveGain();
        var preferences=new Surface();
        Place(sending,preferences,0,375,432,140);
        Place(preferences,UI.Text("Плеер",12,true),20,11,392,30);
        Place(preferences,share,20,44,392,38);
        Place(preferences,controls,20,87,392,38);
        share.Click+=(s,e)=>ChangeAccess();
        controls.Click+=(s,e)=>ChangeAccess();
        ReloadTargets();
        LoadPreferences();
        target.SelectedIndexChanged+=(s,e)=>{
            if(sender!=null)StopSending();
            LoadPreferences();
            var d=target.SelectedItem as Destination;
            if(d!=null)try{destinations.Select(d.Id);}catch(Exception ex){sendState.Text=ex.Message;}
        };
        addPc.Click+=async(s,e)=>await AddComputer();
        pcActions.Bind(()=>{
            var d=target.SelectedItem as Destination;if(d==null)return;
            NameEditor.Alias(this,d.Name,d.Alias,name=>destinations.SetAlias(d,name));
            RefreshDevices();
        },()=>{
            var d=target.SelectedItem as Destination;if(d==null)return;
            if(!UI.Confirm(this,d.ToString()))return;
            StopSending();
            try{destinations.Forget(d);ReloadTargets();}catch(Exception ex){UI.Error(this,ex.Message);}
        });
        transmit.Click+=(s,e)=>{
            if(sender!=null){StopSending();return;}
            var d=target.SelectedItem as Destination;if(d==null)return;
            sender=new PcSender(d,receiver,destinations.SaveAddress);sender.Start();UpdateSenderControls();
        };
    }
    void ChangeAccess(){
        var d=target.SelectedItem as Destination;
        if(d==null)return;
        try{destinations.SetAccess(d,share.Checked,controls.Checked);}
        catch(IOException){UI.Error(this,"Не удалось сохранить разрешения для этого приёмника.");}
        catch(UnauthorizedAccessException){UI.Error(this,"Нет доступа к настройкам приёмника.");}
        UpdateAccess(d);
    }
    void UpdateAccess(Destination d){
        share.Checked=d!=null && d.SharePlayer;
        controls.Enabled=share.Checked && pairing==null;
        controls.Checked=d!=null && d.AllowControls;
    }
    void LoadPreferences(){
        var d=target.SelectedItem as Destination;
        LoadGain();
        sendState.Text=d==null?"Включите приём на другом устройстве в этой сети.":d.Host;
        if(d!=null)try{destinations.ReadAccess(d);}
        catch(IOException){sendState.Text="Не удалось загрузить разрешения";}
        catch(UnauthorizedAccessException){sendState.Text="Нет доступа к настройкам";}
        UpdateAccess(d);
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
        var d=target.SelectedItem as Destination;
        bool ready=d!=null;
        target.Visible=transmit.Visible=pcActions.Visible=gain.Parent.Visible=share.Parent.Visible=ready;
        target.Parent.Height=ready?244:146;
        addPc.SetBounds(20,ready?189:82,392,ready?38:46);
        addPc.Primary=!ready;
        addPc.Invalidate();
        addPc.Enabled=pairing==null && sender==null;
        target.Enabled=addPc.Enabled && d!=null;
        share.Enabled=pairing==null && d!=null;
        UpdateAccess(d);
        transmit.Text=sender==null?"Передавать звук":"Остановить";
        sendTitle.Text=sender!=null?"Подключение…":pairing!=null?"Сопряжение…":d==null?"Выберите приёмник":"Готово к передаче";
        transmit.Enabled=pairing==null && target.SelectedItem!=null;
        pcActions.Enabled=transmit.Enabled;
    }
    void StopSending(){
        if(sender!=null){sender.Dispose();sender=null;}
        if(!closed){
            var d=target.SelectedItem as Destination;
            sendState.Text=d==null?"Включите приём на другом устройстве в этой сети.":d.Host;
            UpdateSenderControls();
        }
    }
    bool ChooseSearch(out string host){
        host=null;
        using(var choose=new UiWindow("Добавить приёмник",420,252)){
            var search=ActionButton("Найти в сети",true);
            search.SetBounds(20,66,380,46);search.DialogResult=DialogResult.OK;
            var group=new Surface {Radius=19,Bounds=new Rectangle(20,128,380,104)};
            var help=Caption("Или укажите IP-адрес приёмника",10,Muted);
            help.SetBounds(14,8,352,29);
            var box=new UiField("IP-адрес приёмника","IP-адрес",15);
            box.SetBounds(14,43,222,46);
            var input=box.Input;
            var direct=ActionButton("По IP",false);
            direct.SetBounds(246,43,120,46);direct.DialogResult=DialogResult.Yes;direct.Enabled=false;
            input.TextChanged+=(s,e)=>{direct.Enabled=input.Text.Trim().Length!=0;choose.AcceptButton=direct.Enabled?direct:search;};
            group.Controls.AddRange(new Control[]{help,box,direct});
            choose.Controls.AddRange(new Control[]{search,group});
            choose.AcceptButton=search;
            var result=choose.ShowDialog(this);
            if(result==DialogResult.Yes)host=input.Text.Trim();
            return result==DialogResult.OK || result==DialogResult.Yes;
        }
    }
    Destination ChooseDestination(Destination[] found) {
        if(found.Length==1)return found[0];
        using(var choose=new UiWindow("Выберите устройство",420,216)){
            var card=new Surface {Radius=18,Bounds=new Rectangle(20,66,380,70)};
            var list=new UiSelect();list.SetBounds(12,12,356,46);list.SetItems(found,found[0]);
            card.Controls.Add(list);
            var ok=ActionButton("Выбрать",true);ok.SetBounds(20,152,380,44);ok.DialogResult=DialogResult.OK;
            choose.Controls.Add(card);choose.Controls.Add(ok);choose.AcceptButton=ok;
            return choose.ShowDialog(this)==DialogResult.OK?list.SelectedItem as Destination:null;
        }
    }
    void CancelPairing(){
        if(pairing!=null)pairing.Cancel();
        if(UI.Available(approval))approval.Close();
    }
    Task<bool> KnownPeer(Destination pc,CancellationToken token){
        return Task.Run(()=>{
            using(var link=new PcLink(()=>token.IsCancellationRequested,receiver.LocalName)){
                try{link.Connect(pc,"pair");return true;}
                catch(IOException){return false;}
            }
        },token);
    }
    async Task ConfirmPair(Destination pc,CancellationTokenSource attempt){
        var token=attempt.Token;
        string digits=await Task.Run(()=>{
            using(var link=new PcLink(()=>token.IsCancellationRequested,receiver.LocalName))return link.BeginPair(pc);
        },token);
        token.ThrowIfCancellationRequested();
        using(var prompt=new UiWindow(pc.Name,410,210)){
            var card=new Surface {Radius=19,Bounds=new Rectangle(20,66,370,124)};
            var number=Caption(digits.Substring(0,3)+"  "+digits.Substring(3),28,UI.Ink,true);
            number.SetBounds(12,10,346,54);
            var help=Caption("Сверьте код и подтвердите подключение на приёмнике.",10,Muted);
            help.SetBounds(20,64,330,48);
            number.TextAlign=help.TextAlign=ContentAlignment.MiddleCenter;
            card.Controls.Add(number);card.Controls.Add(help);prompt.Controls.Add(card);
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
                if(known && !pc.VerifiedName)pc.Name=saved.Name;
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
        using(var dialog=new UiWindow("Совпадает имя устройства",420,328)){
            var card=new Surface {Radius=19,Bounds=new Rectangle(20,66,380,180)};
            var code=Caption(request.Digits.Substring(0,3)+"  "+request.Digits.Substring(3),20,UI.Ink,true);
            code.TextAlign=ContentAlignment.MiddleCenter;
            code.SetBounds(16,10,348,42);
            var hint=Caption("Сверьте код. Заменять можно только свою старую запись. Её доступ будет отозван.",10,Muted);
            hint.SetBounds(16,54,348,56);
            var list=new UiSelect();list.SetBounds(16,118,348,46);list.SetItems(candidates,candidates[0]);
            card.Controls.AddRange(new Control[]{code,hint,list});
            var add=ActionButton("Добавить отдельно",true);add.SetBounds(20,262,216,44);add.DialogResult=DialogResult.OK;
            var swap=new UiButton {Text="Заменить",Destructive=true,DialogResult=DialogResult.Yes};swap.SetBounds(248,262,152,44);
            dialog.Controls.AddRange(new Control[]{card,add,swap});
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
        if(closed || grip!=null || !UI.Available(this) || OwnedForms.Any(f=>f.Visible && f.Modal))return;
        if(diagnostics.Visible && DateTime.UtcNow>=diagnosticRefresh){
            diagnosticRefresh=DateTime.UtcNow.AddSeconds(1);diagnostics.RefreshData();
        }
        var failure=receiver.TakePairingError();
        if(failure!=null){UI.Error(this,failure);return;}
        var destination=target.SelectedItem as Destination;
        if(destination!=null && target.Text!=destination.ToString())target.Text=destination.ToString();
        if(sender!=null){
            sendTitle.Text=sender.Connected?"Передаём звук":"Подключение…";
            sendState.Text=sender.Status;
        }
        var pending=receiver.Pending;
        if(pending!=null && shown!=pending && sender==null && pairing==null)ShowMode(true,false);
        shown=pending;
        UpdateReceiver(receiver.Devices());
    }
    void UpdateReceiver(Device[] saved){
        bool request=shown!=null;
        accept.Visible=reject.Visible=request;
        receiveSwitch.Visible=antenna.Visible=!request;
        if(request) {
            title.SetBounds(20,6,392,30);
            detail.SetBounds(20,36,392,24);
            title.Text=shown.Digits.Substring(0,3)+"  "+shown.Digits.Substring(3);
            detail.Text=shown.Name+" · сверьте код";
        } else {
            title.SetBounds(56,50,352,28);
            detail.SetBounds(56,77,356,25);
            string status=receiver.Status;
            bool playing=status.StartsWith("Трансляция");
            bool idle=status=="Ожидание телефона";
            antenna.Symbol=playing?"wave":"station";
            receiveSwitch.Enabled=sender==null;
            title.Text=sender!=null?"Идёт передача":!receiver.Receiving?"Приём выключен":
                idle?"Ожидаем звук":playing?"Принимаем звук":
                status.StartsWith("Восстанавливаем")?"Восстанавливаем связь…":"Приёмник недоступен";
            detail.Text=sender!=null?"Для приёма остановите передачу.":!receiver.Receiving?"Устройство скрыто для других.":idle || playing?receiver.LocalName:status;
        }
        if(entries==null || !entries.SequenceEqual(saved))RebuildCards(saved);
        foreach(var device in saved){
            var card=cards[device.Id];
            card.SetLabel(saved.Any(d=>d!=device && d.Label==device.Label)?device.ToString():device.Label);
            int position;
            var live=receiver.Player(device.Id,out position);
            card.UpdateContent(receiver.IsActive(device.Id),live,position);
        }
    }
    void RebuildCards(Device[] saved){
        entries=saved;
        noSources.Visible=saved.Length==0;
        rows.Visible=saved.Length>0;
        rows.Content.SuspendLayout();
        cards.Clear();
        while(rows.Content.Controls.Count>0)rows.Content.Controls[0].Dispose();
        foreach(var device in saved){
            var row=new SourceCard(device.Label,receiver.Volume(device.Id),()=>{
                NameEditor.Alias(this,device.Name,device.Alias,name=>receiver.SetAlias(device.Id,name));
                RefreshDevices();
            },()=>{
                if(UI.Confirm(this,device.ToString()))
                    try{receiver.Forget(device.Id);}
                    catch(Exception ex){UI.Error(this,ex.Message);}
            },level=>receiver.SetVolume(device.Id,level),
              (shownState,action,value)=>receiver.Command(device.Id,shownState,action,value));
            cards[device.Id]=row;
            if(saved.Length>1)row.EnableReorder(handle=>BindMove(row,handle));
            rows.Content.Controls.Add(row);
        }
        rows.Content.ResumeLayout();
    }
    void BindMove(SourceCard row,Control handle){
        handle.MouseDown+=(s,e)=>{
            if(e.Button!=MouseButtons.Left || grip!=null)return;
            grip=handle;
            moving=row;
            fromSlot=toSlot=rows.Content.Controls.GetChildIndex(row);
            pressY=MousePosition.Y;
            gripOffset=row.PointToClient(MousePosition).Y;
            handle.Capture=true;
        };
        handle.MouseMove+=(s,e)=>{if(grip==handle)PreviewMove(false);};
        handle.MouseUp+=(s,e)=>{if(grip==handle && e.Button==MouseButtons.Left)EndMove(true);};
        handle.MouseCaptureChanged+=(s,e)=>{if(grip==handle && !handle.Capture)EndMove(false);};
    }
    void PreviewMove(bool scroll){
        if(grip==null)return;
        var point=MousePosition;
        if(!dragScroll.Enabled){
            if(Math.Abs(point.Y-pressY)<SystemInformation.DragSize.Height)return;
            // Hold the flow layout still while the card follows the pointer.
            // Do not recreate any cards or touch the receiver during a drag.
            rows.Content.SuspendLayout();
            moving.BringToFront();
            moving.BackColor=UI.Soft;
            dragScroll.Start();
        }
        if(scroll){
            int y=rows.PointToClient(point).Y;
            if(y<30)rows.MoveBy(-12);
            else if(y>rows.Height-30)rows.MoveBy(12);
        }
        int gap=moving.Height+moving.Margin.Vertical;
        int top=Math.Max(0,Math.Min(rows.Content.Height-gap,rows.Content.PointToClient(point).Y-gripOffset));
        int slot=0,offset=0;
        foreach(var device in entries){
            var row=cards[device.Id];
            if(row==moving)continue;
            int height=row.Height+row.Margin.Vertical;
            bool above=top>offset+height/2;
            if(above)slot++;
            row.Top=offset+row.Margin.Top+(above?0:gap);
            offset+=height;
        }
        moving.Top=top;
        toSlot=slot;
    }
    void EndMove(bool drop){
        if(grip==null)return;
        var handle=grip;
        var row=moving;
        grip=null;
        moving=null;
        if(handle.Capture)handle.Capture=false;
        if(!dragScroll.Enabled)return;
        dragScroll.Stop();
        int finalSlot=fromSlot;
        string failure=null;
        try{
            if(drop && fromSlot!=toSlot){
                var order=entries.ToList();
                order.RemoveAt(fromSlot);
                order.Insert(toSlot,entries[fromSlot]);
                var next=order.ToArray();
                if(receiver.Reorder(next)){entries=next;finalSlot=toSlot;}
            }
        }catch(Exception ex){failure=ex.Message;}
        row.BackColor=Color.White;
        rows.Content.Controls.SetChildIndex(row,finalSlot);
        rows.Content.ResumeLayout(false);
        rows.Content.PerformLayout();
        if(failure!=null)UI.Error(this,"Не удалось сохранить порядок источников. "+failure);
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
