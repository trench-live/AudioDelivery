using System;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Diagnostics;
using NAudio.Wave;

sealed class PcSender : IDisposable {
    readonly Destination target;
    readonly Receiver local;
    Thread thread;
    volatile bool stopping;
    public volatile string Status="Подключение…";
    public volatile bool Connected;
    public bool Running {get{return thread!=null && thread.IsAlive;}}
    public PcSender(Destination destination,Receiver receiver){target=destination;local=receiver;}
    public void Start(){
        local.SetSending(true);
        thread=new Thread(Run){IsBackground=true};thread.Start();
    }
    void Run(){
        try {
            while(!stopping){
                try{Stream();}
                catch(Exception e){Connected=false;if(!stopping){Status="Не передаётся: "+e.Message;for(int i=0;i<10&&!stopping;i++)Thread.Sleep(100);}}
            }
        }finally{Connected=false;local.SetSending(false);}
    }
    void Stream(){
        Connected=false;Status="Подключение к "+target.Name+"…";
        string transcript;
        using(var link=new PcLink(()=>stopping))transcript=link.Connect(target,"play");
        if(stopping)return;
        using(var socket=new UdpClient())
        using(var capture=new SystemCapture())
        using(var aes=Aes.Create())
        using(var auth=new HMACSHA256(Receiver.Mac(target.Key,"mac|"+transcript))){
            socket.Client.ReceiveTimeout=1;
            var endpoint=new IPEndPoint(IPAddress.Parse(target.Host),Receiver.Port);
            {
                aes.Mode=CipherMode.ECB;aes.Padding=PaddingMode.None;
                aes.Key=Receiver.Mac(target.Key,"enc|"+transcript);
                using(var encrypt=aes.CreateEncryptor()){
                    byte[] packet=new byte[992],counter=new byte[960],mask=new byte[960],pcm=new byte[960];
                    packet[0]=65;packet[1]=68;packet[2]=50;packet[3]=80;
                    var clock=Stopwatch.StartNew();long lastAck=0;int acknowledged=-1,seq=0;
                    Status="Ожидаем подтверждение приёмника…";
                    long lastSound=-10000;
                    try{
                        while(!stopping){
                            if(seq==int.MaxValue)throw new InvalidOperationException("Обновление сеанса.");
                            // Keep real-time pacing while dropping accumulated capture data after a stall.
                            long due=(long)seq*5;
                            if(clock.ElapsedMilliseconds<due){Thread.Sleep(1);continue;}
                            if(clock.ElapsedMilliseconds-due>100){
                                seq=(int)(clock.ElapsedMilliseconds/5);
                                capture.Clear();
                            }
                            capture.Read(pcm);
                            for(int sample=0;sample<pcm.Length;sample+=2)
                                if(Math.Abs((int)(short)(pcm[sample]|pcm[sample+1]<<8))>32){lastSound=clock.ElapsedMilliseconds;break;}
                            byte[] number=BitConverter.GetBytes(IPAddress.HostToNetworkOrder(seq));
                            Buffer.BlockCopy(number,0,packet,12,4);
                            for(int i=0;i<60;i++){Buffer.BlockCopy(number,0,counter,i*16,4);counter[i*16+15]=(byte)i;}
                            encrypt.TransformBlock(counter,0,960,mask,0);
                            for(int i=0;i<960;i++)packet[16+i]=(byte)(pcm[i]^mask[i]);
                            Buffer.BlockCopy(auth.ComputeHash(packet,0,976),0,packet,976,16);
                            socket.Send(packet,packet.Length,endpoint);
                            while(socket.Available>0){
                                IPEndPoint source=new IPEndPoint(IPAddress.Any,0);byte[] ack=socket.Receive(ref source);
                                if(!source.Equals(endpoint)||ack.Length!=21||ack[0]!=75)continue;
                                int n=IPAddress.NetworkToHostOrder(BitConverter.ToInt32(ack,1));
                                if(n>acknowledged&&n<=seq&&Receiver.Matches(auth.ComputeHash(ack,0,5),ack,5,16)){acknowledged=n;lastAck=clock.ElapsedMilliseconds;Connected=true;Status=lastAck-lastSound<1000?"Передача → "+target.Name:"Подключено · в источнике тишина";}
                            }
                            if(clock.ElapsedMilliseconds-lastAck>2000)throw new InvalidOperationException("Связь прервалась. Повторное подключение…");
                            seq++;
                        }
                    }finally{Connected=false;}
                }
            }
        }
    }
    public void Dispose(){stopping=true;if(thread!=null)thread.Join();}
}
