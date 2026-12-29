using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.Wave;

// WASAPI produces variable-sized blocks. Keep the latest 80 ms, including the
// newest samples of a block that would otherwise overflow the queue.
sealed class CaptureQueue {
    const int PacketBytes=960, MaxBytes=16*PacketBytes;
    readonly BufferedWaveProvider buffer=new BufferedWaveProvider(new WaveFormat(48000,16,2)){
        BufferLength=MaxBytes,ReadFully=true
    };
    readonly byte[] scratch=new byte[MaxBytes];
    int warmup=2;

    public void Add(IntPtr data,int frames,bool silent){
        int bytes=checked(frames*4);
        int take=Math.Min(bytes,MaxBytes);
        if(take==0)return;
        int excess=buffer.BufferedBytes+take-MaxBytes;
        if(excess>0)buffer.Read(scratch,0,excess);
        if(silent)Array.Clear(scratch,0,take);
        else Marshal.Copy(IntPtr.Add(data,bytes-take),scratch,0,take);
        buffer.AddSamples(scratch,0,take);
    }
    public void Read(byte[] pcm){
        // Leave about one device period to absorb callback jitter. A short
        // isolated sound must also be emitted, even if no more blocks arrive.
        if(buffer.BufferedBytes==0)warmup=2;
        if(warmup>0 && buffer.BufferedBytes<3*PacketBytes){
            if(buffer.BufferedBytes>0)warmup--;
            Array.Clear(pcm,0,pcm.Length);
            return;
        }
        warmup=0;
        buffer.Read(pcm,0,pcm.Length);
    }
    public void Clear(){buffer.ClearBuffer();warmup=2;}
}

sealed class SystemCapture : IDisposable {
    // NAudio 1.10 predates the enum names for AUTOCONVERTPCM and SRC_DEFAULT_QUALITY.
    const AudioClientStreamFlags ConvertToPcm=unchecked((AudioClientStreamFlags)0x88000000);
    ProcessCapture modern;
    MMDevice device;
    AudioClient client;
    AudioCaptureClient capture;
    CaptureQueue buffer;
    bool started;
    public SystemCapture(){
        int build;
        int.TryParse(Convert.ToString(Registry.GetValue(
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion","CurrentBuildNumber","0")),out build);
        if(build>=20348){modern=new ProcessCapture();return;}
        try{
            using(var devices=new MMDeviceEnumerator())
                device=devices.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);
            client=device.AudioClient;
            client.Initialize(AudioClientShareMode.Shared,AudioClientStreamFlags.Loopback|ConvertToPcm,
                TimeSpan.FromMilliseconds(80).Ticks,0,new WaveFormat(48000,16,2),Guid.Empty);
            capture=client.AudioCaptureClient;
            buffer=new CaptureQueue();
            client.Start();
            started=true;
        }catch{Dispose();throw;}
    }
    public void Read(byte[] pcm){
        if(modern!=null){modern.Read(pcm);return;}
        while(capture.GetNextPacketSize()>0){
            int count;
            AudioClientBufferFlags flags;
            IntPtr data=capture.GetBuffer(out count,out flags);
            try{buffer.Add(data,count,(flags&AudioClientBufferFlags.Silent)!=0);}
            finally{capture.ReleaseBuffer(count);}
        }
        buffer.Read(pcm);
    }
    public void Clear(){if(modern!=null)modern.Clear();else buffer.Clear();}
    public void Dispose(){
        if(modern!=null){modern.Dispose();modern=null;}
        try{
            if(client!=null && started)client.Stop();
        }finally{
            if(client!=null){client.Dispose();client=null;capture=null;}
            if(device!=null){device.Dispose();device=null;}
        }
    }
}
