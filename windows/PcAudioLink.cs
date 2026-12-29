using System;
using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography;

// One sender session. Wire format matches SecureLink and PacketRepair on Android.
sealed class PcAudioLink : IDisposable {
    const int AudioBytes=992, TagBytes=16, HeaderBytes=16;
    const int History=128, Group=3, Stride=4, RequestLimit=12, MaxRepeats=2;
    const byte ProbeType=80, ProbeAck=81, AudioAck=75, LegacyRepair=82, InterleavedRepair=83, Missing=78;
    readonly byte[] audio=new byte[AudioBytes],parity=new byte[8+AudioBytes+TagBytes];
    readonly byte[] counters=new byte[960],mask=new byte[960];
    readonly byte[][] history=new byte[History][];
    readonly byte[] repeats=new byte[History];
    readonly HMACSHA256 auth;
    readonly Aes aes;
    readonly ICryptoTransform encrypt;
    int probes,acknowledged=-1;
    byte repairMode;
    public int Sent {get;private set;}
    public int LastProbeAck {get;private set;}
    public int ParitySent {get;private set;}
    public int Repeated {get;private set;}
    public string RepairMode {
        get{
            if(repairMode==InterleavedRepair)return "с чередованием";
            if(repairMode==LegacyRepair)return "по три пакета";
            return "выключено";
        }
    }

    public PcAudioLink(byte[] key,string transcript){
        LastProbeAck=-1;
        auth=new HMACSHA256(Receiver.Mac(key,"mac|"+transcript));
        aes=Aes.Create();
        aes.Mode=CipherMode.ECB;
        aes.Padding=PaddingMode.None;
        aes.Key=Receiver.Mac(key,"enc|"+transcript);
        encrypt=aes.CreateEncryptor();
        WriteInt(audio,0,0x41443250);
        for(int i=0;i<60;i++)counters[i*16+15]=(byte)i;
    }
    static int ReadInt(byte[] bytes,int offset){
        return IPAddress.NetworkToHostOrder(BitConverter.ToInt32(bytes,offset));
    }
    static void WriteInt(byte[] bytes,int offset,int value){
        Buffer.BlockCopy(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(value)),0,bytes,offset,4);
    }
    void Sign(byte[] packet){
        int length=packet.Length-TagBytes;
        Buffer.BlockCopy(auth.ComputeHash(packet,0,length),0,packet,length,TagBytes);
    }
    bool Verified(byte[] packet){
        int length=packet.Length-TagBytes;
        return Receiver.Matches(auth.ComputeHash(packet,0,length),packet,length,TagBytes);
    }
    public byte[] Probe(){
        var ping=new byte[21];
        ping[0]=ProbeType;
        WriteInt(ping,1,probes++);
        Sign(ping);
        return ping;
    }
    public bool AcceptReply(byte[] data){
        if(data.Length!=21 || !Verified(data))return false;
        int number=ReadInt(data,1);
        if(number<0)return false;
        if(data[0]==ProbeAck && number<probes && number>LastProbeAck)LastProbeAck=number;
        if(data[0]==LegacyRepair || data[0]==InterleavedRepair){
            // A new receiver also sends the legacy reply for older senders.
            if(number<probes && repairMode!=InterleavedRepair)repairMode=data[0];
            return false;
        }
        if(data[0]!=AudioAck || number<=acknowledged || number>=Sent)return false;
        acknowledged=number;
        return true;
    }
    public byte[] Seal(byte[] pcm,long nowMs){
        if(Sent==int.MaxValue)throw new InvalidOperationException("Обновление сеанса.");
        int number=Sent++;
        WriteInt(audio,12,number);
        Buffer.BlockCopy(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(nowMs+1)),0,audio,4,8);
        for(int i=0;i<60;i++)Buffer.BlockCopy(audio,12,counters,i*16,4);
        encrypt.TransformBlock(counters,0,counters.Length,mask,0);
        for(int i=0;i<mask.Length;i++)audio[HeaderBytes+i]=(byte)(pcm[i]^mask[i]);
        Sign(audio);
        if(repairMode!=0){
            int index=number%History;
            if(history[index]==null)history[index]=new byte[AudioBytes];
            Buffer.BlockCopy(audio,0,history[index],0,AudioBytes);
            repeats[index]=0;
        }
        return audio;
    }
    public byte[] RepairPacket(){
        if(repairMode==0)return null;
        bool interleaved=repairMode==InterleavedRepair;
        int stride=interleaved?Stride:1;
        int first=Sent-1-(interleaved?Group*Stride:Group-1);
        if(first<0 || first%(Group*stride)>=stride)return null;
        WriteInt(parity,0,interleaved?0x41444632:0x41444631);
        WriteInt(parity,4,first);
        Array.Clear(parity,8,AudioBytes);
        for(int i=0;i<Group;i++){
            int number=first+i*stride;
            byte[] original=history[number%History];
            if(original==null || ReadInt(original,12)!=number)return null;
            for(int j=0;j<AudioBytes;j++)parity[8+j]^=original[j];
        }
        Sign(parity);
        ParitySent++;
        return parity;
    }
    // Send synchronously before sealing another frame. Reuse the exact signed datagram.
    public IEnumerable<byte[]> RequestedAudio(byte[] request){
        if(repairMode==0 || request.Length!=25 || request[0]!=Missing || !Verified(request))yield break;
        int first=ReadInt(request,1);
        uint bits=unchecked((uint)ReadInt(request,5));
        if(first<0 || first>=Sent)yield break;
        int count=0;
        for(uint pending=bits;pending!=0;pending&=pending-1)count++;
        if(count>RequestLimit)yield break;
        for(int bit=0;bit<32 && bit<Sent-first;bit++){
            if((bits&(1u<<bit))==0)continue;
            int number=first+bit,index=number%History;
            byte[] original=history[index];
            if(original==null || ReadInt(original,12)!=number || repeats[index]>=MaxRepeats)continue;
            repeats[index]++;
            Repeated++;
            yield return original;
        }
    }
    public void Dispose(){
        encrypt.Dispose();
        aes.Dispose();
        auth.Dispose();
    }
}
