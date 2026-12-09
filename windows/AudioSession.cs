using System;
using System.Net;
using System.Security.Cryptography;

sealed class AudioSession : IDisposable {
    public readonly string Transcript;
    public long LastAudio;
    public int Volume;
    readonly Aes aes;
    readonly ICryptoTransform encrypt;
    readonly HMACSHA256 auth;
    readonly byte[] counters=new byte[960],mask=new byte[960];
    int highest=-1;
    ulong seen;
    Output output;
    public AudioSession(Device device,string transcript,long now,int volume){
        Transcript=transcript;LastAudio=now;Volume=volume;
        aes=Aes.Create();aes.Mode=CipherMode.ECB;aes.Padding=PaddingMode.None;
        aes.Key=Receiver.Mac(device.Key,"enc|"+transcript);encrypt=aes.CreateEncryptor();
        auth=new HMACSHA256(Receiver.Mac(device.Key,"mac|"+transcript));
    }
    public bool Accept(byte[] data,long now) {
        int seq=IPAddress.NetworkToHostOrder(BitConverter.ToInt32(data,12));
        if(seq<0 || (highest>=seq && (highest-seq>=64 || (seen & (1UL<<(highest-seq)))!=0)))return false;
        if(!Receiver.Matches(auth.ComputeHash(data,0,976),data,976,16))return false;
        if(seq>highest){long gap=(long)seq-highest;seen=gap>=64?1:(seen<<(int)gap)|1;highest=seq;}
        else seen|=1UL<<(highest-seq);
        for(int i=0;i<60;i++){Buffer.BlockCopy(data,12,counters,i*16,4);counters[i*16+15]=(byte)i;}
        encrypt.TransformBlock(counters,0,960,mask,0);
        for(int i=0;i<960;i++)data[16+i]^=mask[i];
        if(output==null)output=new Output(seq);
        output.Volume=Volume;output.Add(seq,data);output.Pump();
        LastAudio=now;return true;
    }
    public byte[] Acknowledge(byte[] packet) {
        var ack=new byte[21];ack[0]=75;Buffer.BlockCopy(packet,12,ack,1,4);
        Buffer.BlockCopy(auth.ComputeHash(ack,0,5),0,ack,5,16);return ack;
    }
    public void Pump(){if(output!=null){output.Volume=Volume;output.Pump();}}
    public void Dispose(){if(output!=null)output.Dispose();encrypt.Dispose();aes.Dispose();auth.Dispose();}
}
