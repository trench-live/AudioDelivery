using System;
using System.Net;
using System.Security.Cryptography;

sealed class AudioSession : IDisposable {
    public readonly string Transcript;
    public long LastAudio,LastSeen;
    int lastProbe=-1;
    public int Volume;
    readonly MediaChannel media;
    readonly LiveDeviceNames names;
    readonly IPAddress host;
    IPEndPoint controller;
    MediaState player;
    readonly Aes aes;
    readonly ICryptoTransform encrypt;
    readonly HMACSHA256 auth;
    readonly byte[] counters=new byte[960],mask=new byte[960];
    int highest=-1;
    long received, gaps, reordered, stale;
    long offset=long.MaxValue, lastReport;
    long firstLateArrival=-1, firstLateStamp;
    public string PlaybackInfo(long now){
        if(output==null)return "Ожидаем первый звук";
        if(now-LastAudio>2000)return "Ожидаем продолжения потока";
        return "Запас звука ≈ "+output.QueueMs+" мс · пропущено фрагментов за сеанс: "+output.Missing;
    }
    public string Summary {get{return "Пакеты: "+received+" · разрывы нумерации: "+gaps+" · переставлены: "+reordered+" · устарели: "+stale+"\n"+(output==null?"Вывод ещё не начат":"Буфер: "+output.BufferMs+" мс · очередь ≈ "+output.QueueMs+" мс\nПропуски на выводе: "+output.Missing+" · опоздали: "+output.Late+" · сбросы: "+output.Resets+" · отброшено: "+output.Discarded+" · перезапуски: "+output.Restarts);}}
    ulong seen;
    Output output;
    public AudioSession(Device device,string transcript,long now,int volume,IPAddress host=null,string localName=null){
        this.host=host;
        media=new MediaChannel(device.Key,transcript,false);
        names=new LiveDeviceNames(device.Key,transcript,false,localName);
        Transcript=transcript;LastAudio=LastSeen=now;Volume=volume;
        aes=Aes.Create();aes.Mode=CipherMode.ECB;aes.Padding=PaddingMode.None;
        aes.Key=Receiver.Mac(device.Key,"enc|"+transcript);encrypt=aes.CreateEncryptor();
        auth=new HMACSHA256(Receiver.Mac(device.Key,"mac|"+transcript));
    }
    public string ReadName(byte[] packet,IPEndPoint peer){
        return peer.Address.Equals(host)?names.ReadName(packet):null;
    }
    public byte[] NameUpdate(string own,long now){
        return names.TakePacket(own,now);
    }
    public bool Metadata(byte[] packet,IPEndPoint peer,long now){
        if(!peer.Address.Equals(host))return false;
        var state=media.ReadState(packet,now);
        if(state==null)return false;
        controller=peer;
        player=state.Track>0?state:null;
        return true;
    }
    public MediaState Player(long now){
        if(player!=null && now-player.Received>=6000)player=null;
        return player;
    }
    public bool SendCommand(long now,MediaState shown,int action,int value,Action<byte[],IPEndPoint> send){
        var live=Player(now);
        if(live==null || !live.SameTrack(shown))return false;
        var command=media.Command(live,action,value);
        if(command==null)return false;
        send(command,controller);
        return true;
    }
    public bool Accept(byte[] data,long now) {
        int seq=IPAddress.NetworkToHostOrder(BitConverter.ToInt32(data,12));
        if(seq<0 || (highest>=seq && (highest-seq>=64 || (seen & (1UL<<(highest-seq)))!=0)))return false;
        if(!Receiver.Matches(auth.ComputeHash(data,0,976),data,976,16))return false;
        received++;if(highest>=0 && seq>highest+1)gaps+=seq-highest-1;if(seq<highest)reordered++;
        if(seq>highest){long gap=(long)seq-highest;seen=gap>=64?1:(seen<<(int)gap)|1;highest=seq;}
        else seen|=1UL<<(highest-seq);
        long stamp=IPAddress.NetworkToHostOrder(BitConverter.ToInt64(data,4));
        if(stamp>0){
            long observed=now-stamp;
            offset=Math.Min(offset,observed);
            if(observed-offset>240){
                if(firstLateArrival<0){firstLateArrival=now;firstLateStamp=stamp;}
                // A burst of old packets cannot reset the clock. Resume when both
                // arrival time and the authenticated sender timeline have advanced.
                if(seq!=highest || now-firstLateArrival<300 || stamp-firstLateStamp<300){
                    stale++;LastSeen=now;return true;
                }
                offset=observed;
                Diagnostics.Add("Приём возобновлён после задержки потока");
            }
            firstLateArrival=-1;
        }
        for(int i=0;i<60;i++){Buffer.BlockCopy(data,12,counters,i*16,4);counters[i*16+15]=(byte)i;}
        encrypt.TransformBlock(counters,0,960,mask,0);
        for(int i=0;i<960;i++)data[16+i]^=mask[i];
        if(output==null)output=new Output(seq);
        output.Volume=Volume;output.Add(seq,data);output.Pump();
        LastAudio=LastSeen=now;return true;
    }
    public byte[] Probe(byte[] data,long now) {
        if(data.Length!=21 || data[0]!=80)return null;
        int n=IPAddress.NetworkToHostOrder(BitConverter.ToInt32(data,1));
        if(n<0 || n<=lastProbe || !Receiver.Matches(auth.ComputeHash(data,0,5),data,5,16))return null;
        lastProbe=n;LastSeen=now;
        var reply=(byte[])data.Clone();reply[0]=81;
        Buffer.BlockCopy(auth.ComputeHash(reply,0,5),0,reply,5,16);return reply;
    }
    public byte[] Acknowledge(byte[] packet) {
        var ack=new byte[21];ack[0]=75;Buffer.BlockCopy(packet,12,ack,1,4);
        Buffer.BlockCopy(auth.ComputeHash(ack,0,5),0,ack,5,16);return ack;
    }
    public void Pump(){if(output!=null){output.Volume=Volume;output.Pump();}}
    public void Report(long now,int number){if(now-lastReport<5000)return;lastReport=now;Diagnostics.Add("Источник "+number+" · "+Summary.Replace("\n"," · "));}
    public void Dispose(){Diagnostics.Add("Сеанс завершён · "+Summary.Replace("\n"," · "));if(output!=null)output.Dispose();encrypt.Dispose();aes.Dispose();auth.Dispose();}
}
