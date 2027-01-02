using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading;

// The control worker keeps player queries, encoding and writes to the
// destination store off the five-millisecond audio capture loop.
sealed class PcPlayer : IDisposable {
    readonly Destination target;
    readonly MediaChannel channel;
    readonly MediaPlayerBridge bridge;
    readonly Receiver local;
    readonly LiveDeviceNames names;
    readonly Action saveAddress;
    byte[] pendingName;
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly Timer timer;
    readonly ConcurrentQueue<byte[]> incoming=new ConcurrentQueue<byte[]>();
    readonly object gate=new object();
    long nextRefresh;
    volatile bool closed;
    sealed class Pending {
        public int Access;
        public byte[] Packet;
    }
    Pending pending;
    MediaState published;

    public PcPlayer(Destination destination,string transcript,Receiver local,string initialName,Action saveAddress){
        target=destination;
        this.local=local;
        this.saveAddress=saveAddress;
        names=new LiveDeviceNames(target.Key,transcript,true,initialName);
        channel=new MediaChannel(target.Key,transcript,true);
        bridge=new MediaPlayerBridge(()=>!closed && target.SharePlayer,()=>!closed && target.AllowControls,()=>target.PlayerGeneration);
        timer=new Timer(Update,null,0,120);
    }
    public void Receive(byte[] packet){
        if((target.AllowControls || MediaChannel.Recognized(packet,true,names:true)) && incoming.Count<8)
            incoming.Enqueue(packet);
    }
    public byte[] TakePacket(){
        var name=Interlocked.Exchange(ref pendingName,null);
        if(name!=null)return name;
        var update=Interlocked.Exchange(ref pending,null);
        return update!=null && target.PlayerGeneration==update.Access?update.Packet:null;
    }
    void Perform(int track,int action,int position){
        if(!closed && target.AllowControls)bridge.Command(track,action,position);
    }
    void Update(object ignored){
        if(closed || !Monitor.TryEnter(gate))return;
        try{
            if(closed)return;
            int policy=target.PlayerGeneration;
            int access=policy&3;
            long time=clock.ElapsedMilliseconds;
            var nameUpdate=names.TakePacket(local.LocalName,time);
            if(nameUpdate!=null)Interlocked.Exchange(ref pendingName,nameUpdate);
            var current=bridge.Current;
            bool available=access!=0 && current.Track>0;
            if(available){
                int flags=current.Flags & (access==3?63:1);
                if(published==null || published.Track!=current.Track || published.Flags!=flags ||
                   published.Duration!=current.Duration || published.Title!=current.Title ||
                   published.Artist!=current.Artist || published.App!=current.App || time>=nextRefresh ||
                   (current.Duration>0 && Math.Abs((long)published.PositionAt(time)-current.Position)>900)){
                    var state=new MediaState(current.Track,flags,current.Position,current.Duration,
                        current.Title,current.Artist,current.App,null,time);
                    Publish(state.Encode(),policy);
                    published=state;
                    nextRefresh=time+2000;
                }
            }else if(published!=null){
                Publish("0|0|0|0|||",policy);
                published=null;
            }
            byte[] packet;
            for(int i=0;i<8 && !closed && incoming.TryDequeue(out packet);i++){
                if(MediaChannel.Recognized(packet,true,names:true)){
                    var name=names.ReadName(packet);
                    if(name!=null && target.Name!=name){
                        target.Name=name;
                        saveAddress();
                    }
                }else if(access==3)channel.AcceptCommand(packet,published,Perform);
            }
        }catch(CryptographicException){
            // A bad media update must not tear down the audio session.
        }finally{Monitor.Exit(gate);}
    }
    void Publish(string text,int access){
        Interlocked.Exchange(ref pending,new Pending {Access=access, Packet=channel.Seal(text)});
    }
    public void Dispose(){
        closed=true;
        timer.Dispose();
        lock(gate)bridge.Dispose();
    }
}
