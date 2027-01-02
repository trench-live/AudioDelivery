using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

sealed class DesktopHost : IDisposable {
    const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    readonly Form window;
    readonly Receiver receiver;
    readonly NotifyIcon tray;
    readonly Bonjour.Publisher publisher;
    readonly RegisteredWaitHandle reopen;
    volatile bool disposed;
    bool exiting;
    string request;
    readonly System.Windows.Forms.Timer notices=new System.Windows.Forms.Timer {Interval=1500};
    public DesktopHost(Form window,Receiver receiver,EventWaitHandle reopen){
        this.window=window;this.receiver=receiver;
        this.reopen=ThreadPool.RegisterWaitForSingleObject(reopen,Reopen,null,Timeout.Infinite,false);
        publisher=new Bonjour.Publisher(receiver.PcId);
        var menu=new ActionMenu();
        menu.Add("Открыть AudioDelivery","open",(s,e)=>Open());
        menu.Add("Выйти","power",(s,e)=>{exiting=true;window.Close();},true);
        tray=new NotifyIcon {Icon=UI.Icon,Text="AudioDelivery",ContextMenuStrip=menu,Visible=true};
        tray.DoubleClick+=(s,e)=>Open();tray.BalloonTipClicked+=(s,e)=>Open();
        notices.Tick+=(s,e)=>{
            publisher.Refresh(receiver.Discoverable);
            string next=receiver.Digits;
            if(next!=null && next!=request && !window.Visible)
                tray.ShowBalloonTip(5000,"Запрос подключения","Откройте AudioDelivery, чтобы сверить код и подключить устройство.",ToolTipIcon.Info);
            request=next;
        };notices.Start();
        window.FormClosing+=(s,e)=>{
            if(!exiting && e.CloseReason==CloseReason.UserClosing){e.Cancel=true;window.Hide();}
        };
        SystemEvents.PowerModeChanged+=PowerChanged;
        window.Shown+=(s,e)=>{
            publisher.Refresh(receiver.Discoverable);
            if(Array.IndexOf(Environment.GetCommandLineArgs(),"--background")>=0)window.Hide();
        };
    }
    void Reopen(object state,bool timeout){
        if(disposed || !window.IsHandleCreated)return;
        try{window.BeginInvoke(new Action(Open));}
        catch(InvalidOperationException){
            // The window can lose its handle between the check and BeginInvoke.
            if(!disposed && window.IsHandleCreated && !window.Disposing && !window.IsDisposed)throw;
        }
    }
    void PowerChanged(object sender,PowerModeChangedEventArgs e){if(!disposed && e.Mode==PowerModes.Resume)receiver.Resume();}
    public void Open(){
        if(disposed || exiting || window.IsDisposed || window.Disposing)return;
        foreach(var owned in window.OwnedForms)if(UI.Available(owned) && owned.Modal){owned.Activate();return;}
        window.Show();window.WindowState=FormWindowState.Normal;window.Activate();
    }
    public static bool AutoStart {
        get{using(var key=Registry.CurrentUser.OpenSubKey(RunKey))return key!=null && key.GetValue("AudioDelivery")!=null;}
        set{using(var key=Registry.CurrentUser.CreateSubKey(RunKey)){
            if(value)key.SetValue("AudioDelivery","\""+Application.ExecutablePath+"\" --background");
            else key.DeleteValue("AudioDelivery",false);
        }}
    }
    public static void Settings(Form owner,Receiver receiver){
        bool auto=AutoStart;
        var start=new UiSwitch {Text="Автозапуск Windows",Checked=auto,BackColor=UI.Paper};
        NameEditor.Edit(owner,start,Environment.MachineName,receiver.LocalName,value=>{
            if((value??Environment.MachineName)!=receiver.LocalName)receiver.SetLocalName(value);
            if(start.Checked!=auto)AutoStart=start.Checked;
        });
    }

    public void Dispose(){
        if(disposed)return;
        disposed=true;
        reopen.Unregister(null);
        notices.Dispose();
        publisher.Dispose();
        SystemEvents.PowerModeChanged-=PowerChanged;
        var menu=tray.ContextMenuStrip;
        tray.Visible=false;
        tray.ContextMenuStrip=null;
        tray.Dispose();
        menu.Dispose();
    }
}
