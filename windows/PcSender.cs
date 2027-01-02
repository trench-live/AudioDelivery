using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Diagnostics;

sealed class PcSender : IDisposable {
    readonly Destination target;
    readonly Receiver local;
    readonly Action saveAddress;
    Thread thread;
    volatile bool stopping;
    public volatile string Status="Подключение…";
    public volatile bool Connected;
    public volatile string Details="";
    public bool Running {get{return thread!=null && thread.IsAlive;}}
    public PcSender(Destination destination,Receiver receiver,Action saveAddress){
        target=destination;local=receiver;this.saveAddress=saveAddress;
    }
    public void Start(){
        local.SetSending(true);
        thread=new Thread(Run){IsBackground=true};thread.Start();
    }
    void Run(){
        try {
            while(!stopping){
                try{Stream();}
                catch(Exception e){Connected=false;if(!stopping){Diagnostics.Add("Передатчик: ошибка "+e.GetType().Name);Status="Не передаётся: "+e.Message;for(int i=0;i<10&&!stopping;i++)Thread.Sleep(100);}}
            }
        }finally{Connected=false;local.SetSending(false);}
    }
    void Stream(){
        Connected=false;Details="";Status="Подключение к "+target+"…";
        string transcript;
        var oldAddress=target.Host;
        var oldName=target.Name;
        var initialName=local.LocalName;
        using(var link=new PcLink(()=>stopping,initialName))transcript=link.Connect(target,"play");
        if(stopping)return;
        if(target.Host!=oldAddress || target.Name!=oldName)saveAddress();
        using(var socket=new UdpClient())
        using(var capture=new SystemCapture())
        using(var player=new PcPlayer(target,transcript,local,initialName,saveAddress))
        using(var audio=new PcAudioLink(target.Key,transcript)){
            socket.Client.ReceiveTimeout=1;
            var endpoint=new IPEndPoint(IPAddress.Parse(target.Host),Receiver.Port);
            var clock=Stopwatch.StartNew();
            byte[] pcm=new byte[960];
            var gain=new OutputGain();
            long lastResponse=0,lastAck=-10000,lastSound=-10000;
            long nextDue=0,nextProbe=0,nextReport=1000;
            int resets=0,peak=0;
            string streaming="Передача → "+target;
            string label=target.ToString();
            Status="Ожидаем подтверждение приёмника…";
            try{
                while(!stopping){
                    long now=clock.ElapsedMilliseconds;
                    if(now<nextDue){Thread.Sleep(1);continue;}
                    if(now-nextDue>40){
                        capture.Clear();
                        resets++;
                        nextDue=now;
                    }
                    nextDue+=5;
                    if(now>=nextProbe){
                        Send(socket,endpoint,audio.Probe());
                        nextProbe=now+700;
                    }
                    capture.Read(pcm);
                    int level=gain.Apply(pcm,target.GainDb);
                    peak=Math.Max(peak,level);
                    if(level>2)lastSound=now;
                    Send(socket,endpoint,audio.Seal(pcm,now));
                    byte[] parity=audio.RepairPacket();
                    if(parity!=null)Send(socket,endpoint,parity);
                    byte[] update=player.TakePacket();
                    if(update!=null)try{Send(socket,endpoint,update);}catch(SocketException){}

                    // Keep the 5 ms audio clock running even under a burst of feedback.
                    for(int i=0;i<32 && socket.Available>0;i++){
                        IPEndPoint source=new IPEndPoint(IPAddress.Any,0);
                        byte[] reply=socket.Receive(ref source);
                        if(!source.Equals(endpoint))continue;
                        if(MediaChannel.Recognized(reply,true) || MediaChannel.Recognized(reply,true,names:true)){
                            player.Receive(reply);
                            continue;
                        }
                        if(reply.Length==25){
                            foreach(byte[] repeat in audio.RequestedAudio(reply))Send(socket,endpoint,repeat);
                            continue;
                        }
                        int previous=audio.LastProbeAck;
                        if(audio.AcceptReply(reply))lastResponse=lastAck=now;
                        else if(audio.LastProbeAck!=previous)lastResponse=now;
                    }
                    if(now-lastResponse>10000)throw new InvalidOperationException("Связь прервалась. Повторное подключение…");
                    if(!Connected && now-lastAck<2000)Connected=true;
                    if(now-lastAck>=2000 && now>=2000){
                        Connected=false;
                        Status="Ждём подтверждения аудио";
                    }else if(Connected){
                        if(now-lastSound<1000)Status=streaming;
                        else if(now>=1000)Status="Подключено · в источнике тишина";
                    }
                    if(now>=nextReport){
                        if(label!=target.ToString()){label=target.ToString();streaming="Передача → "+label;}
                        Details="Пик сигнала Windows: "+peak+" из 32768\nВосстановление: "+audio.RepairMode+
                            "\nАудиопакеты: "+audio.Sent+" · резервные: "+audio.ParitySent+" · повторы: "+audio.Repeated;
                        if(nextReport%5000==0)Diagnostics.Add("Передатчик: "+Details.Replace("\n"," · ")+" · сбросы: "+resets);
                        peak=0;
                        nextReport+=1000;
                    }
                }
            }finally{Connected=false;}
        }
    }
    static void Send(UdpClient socket,IPEndPoint endpoint,byte[] packet){
        socket.Send(packet,packet.Length,endpoint);
    }
    public void Dispose(){stopping=true;if(thread!=null)thread.Join();}
}
