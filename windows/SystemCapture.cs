using System;
using Microsoft.Win32;
using NAudio.Wave;

// Keep the existing capture path on Windows 10. Windows 11 uses process loopback.
sealed class SystemCapture : IDisposable {
    ProcessCapture modern;
    WasapiLoopbackCapture legacy;
    BufferedWaveProvider buffer;
    MediaFoundationResampler converter;
    volatile Exception error;
    public SystemCapture(){
        int build;
        int.TryParse(Convert.ToString(Registry.GetValue(
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion","CurrentBuildNumber","0")),out build);
        if(build>=20348){modern=new ProcessCapture();return;}
        try{
            legacy=new WasapiLoopbackCapture();
            buffer=new BufferedWaveProvider(legacy.WaveFormat){
                BufferDuration=TimeSpan.FromMilliseconds(200),DiscardOnBufferOverflow=true,ReadFully=true};
            legacy.DataAvailable+=(s,e)=>buffer.AddSamples(e.Buffer,0,e.BytesRecorded);
            legacy.RecordingStopped+=(s,e)=>error=e.Exception ?? new InvalidOperationException("Захват звука остановлен.");
            converter=new MediaFoundationResampler(buffer,new WaveFormat(48000,16,2)){ResamplerQuality=20};
            legacy.StartRecording();
        }catch{Dispose();throw;}
    }
    public void Read(byte[] pcm){
        if(modern!=null){modern.Read(pcm);return;}
        if(error!=null)throw error;
        int count=converter.Read(pcm,0,pcm.Length);Array.Clear(pcm,count,pcm.Length-count);
    }
    public void Clear(){if(modern!=null)modern.Clear();else buffer.ClearBuffer();}
    public void Dispose(){
        if(modern!=null){modern.Dispose();modern=null;}
        if(legacy!=null){legacy.StopRecording();legacy.Dispose();legacy=null;}
        if(converter!=null){converter.Dispose();converter=null;}
    }
}
