using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.Wave;

// Windows process loopback captures the mix before the endpoint's master mute.
// Excluding this process also excludes audio played by the receiver itself.
public sealed class ProcessCapture : IDisposable {
    [StructLayout(LayoutKind.Sequential)]
    struct BlobVariant {
        public ushort Type,Reserved1,Reserved2,Reserved3;
        public int Length;
        public IntPtr Data;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Activation {public int Type,ProcessId,Mode;}
    [StructLayout(LayoutKind.Sequential,Pack=2)]
    struct Format {
        public ushort Tag,Channels;
        public uint Rate,BytesPerSecond;
        public ushort BlockAlign,Bits,Extra;
    }
    [ComImport,Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Client {
        [PreserveSig]int Initialize(int mode,uint flags,long duration,long periodicity,ref Format format,IntPtr session);
        [PreserveSig]int GetBufferSize(out uint frames);
        [PreserveSig]int GetStreamLatency(out long latency);
        [PreserveSig]int GetCurrentPadding(out uint frames);
        [PreserveSig]int IsFormatSupported(int mode,IntPtr format,IntPtr closest);
        [PreserveSig]int GetMixFormat(out IntPtr format);
        [PreserveSig]int GetDevicePeriod(out long normal,out long minimum);
        [PreserveSig]int Start();
        [PreserveSig]int Stop();
        [PreserveSig]int Reset();
        [PreserveSig]int SetEventHandle(IntPtr handle);
        [PreserveSig]int GetService(ref Guid iid,[MarshalAs(UnmanagedType.IUnknown)]out object service);
    }
    [ComImport,Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Capture {
        [PreserveSig]int GetBuffer(out IntPtr data,out uint frames,out uint flags,out ulong position,out ulong qpc);
        [PreserveSig]int ReleaseBuffer(uint frames);
        [PreserveSig]int GetNextPacketSize(out uint frames);
    }
    [ComImport,Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface Operation {
        [PreserveSig]int GetActivateResult(out int result,[MarshalAs(UnmanagedType.IUnknown)]out object instance);
    }
    [Guid("41D949AB-9862-444A-80F6-C261334DA5EB"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface Completed {[PreserveSig]int ActivateCompleted(Operation operation);}
    [Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface Agile {}
    [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
    public sealed class Completion : Completed,Agile {
        internal readonly ManualResetEvent Done=new ManualResetEvent(false);
        internal object Instance;
        internal int Result;
        internal bool Abandoned;
        internal IntPtr Parameters;
        public int ActivateCompleted(Operation operation){
            lock(this){
                int activation;
                object value;
                Result=operation.GetActivateResult(out activation,out value);
                Instance=value;
                if(Result>=0)Result=activation;
                Marshal.FreeHGlobal(Parameters);Parameters=IntPtr.Zero;
                if(Abandoned && Instance!=null){Marshal.ReleaseComObject(Instance);Instance=null;}
                Done.Set();
                if(Abandoned)Done.Dispose();
            }
            return 0;
        }
    }
    [DllImport("Mmdevapi.dll",CharSet=CharSet.Unicode)]
    static extern int ActivateAudioInterfaceAsync(string path,ref Guid iid,ref BlobVariant parameters,
        [MarshalAs(UnmanagedType.Interface)]Completed handler,out Operation operation);
    readonly BufferedWaveProvider buffer=new BufferedWaveProvider(new WaveFormat(48000,16,2)){
        BufferDuration=TimeSpan.FromMilliseconds(200),DiscardOnBufferOverflow=true,ReadFully=true};
    Client client;
    Capture capture;
    AutoResetEvent ready;
    byte[] scratch=new byte[38400];
    bool started,comInitialized;
    [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr reserved,uint mode);
    [DllImport("ole32.dll")] static extern void CoUninitialize();
    static void Check(int hr,[System.Runtime.CompilerServices.CallerLineNumber]int line=0){if(hr<0)throw new COMException("Захват Windows, шаг "+line+" (0x"+hr.ToString("X8")+")",hr);}
    public ProcessCapture(){
        int init=CoInitializeEx(IntPtr.Zero,0);Check(init);comInitialized=true;
        var handler=new Completion();
        handler.Parameters=Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Activation)));
        Marshal.StructureToPtr(new Activation {Type=1,ProcessId=Process.GetCurrentProcess().Id,Mode=1},handler.Parameters,false);
        var variant=new BlobVariant {Type=65,Length=12,Data=handler.Parameters};
        var iid=typeof(Client).GUID;
        Operation operation=null;
        try{
            int hr=ActivateAudioInterfaceAsync(@"VAD\Process_Loopback",ref iid,ref variant,handler,out operation);
            if(hr<0){
                Marshal.FreeHGlobal(handler.Parameters);handler.Parameters=IntPtr.Zero;handler.Done.Dispose();Check(hr);
            }
            if(!handler.Done.WaitOne(10000)){
                lock(handler){
                    if(!handler.Done.WaitOne(0)){handler.Abandoned=true;throw new InvalidOperationException("Windows не запустила захват звука. Повторите подключение.");}
                }
            }
            handler.Done.Dispose();
            Check(handler.Result);
            client=(Client)handler.Instance;
            var format=new Format {Tag=1,Channels=2,Rate=48000,BytesPerSecond=192000,BlockAlign=4,Bits=16};
            Check(client.Initialize(0,0x80060000,0,0,ref format,IntPtr.Zero));
            ready=new AutoResetEvent(false);
            Check(client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()));
            var captureId=typeof(Capture).GUID;object service;
            Check(client.GetService(ref captureId,out service));capture=(Capture)service;
            Check(client.Start());started=true;
        }catch{Dispose();throw;}
        finally{if(operation!=null)Marshal.ReleaseComObject(operation);GC.KeepAlive(handler);}
    }
    public void Read(byte[] pcm){
        uint frames;
        Check(capture.GetNextPacketSize(out frames));
        while(frames>0){
            IntPtr data;uint count,flags;ulong position,qpc;
            Check(capture.GetBuffer(out data,out count,out flags,out position,out qpc));
            try{
                int bytes=checked((int)count*4);
                if(scratch.Length<bytes)scratch=new byte[bytes];
                if((flags&2)!=0)Array.Clear(scratch,0,bytes);else Marshal.Copy(data,scratch,0,bytes);
                buffer.AddSamples(scratch,0,bytes);
            }finally{Check(capture.ReleaseBuffer(count));}
            Check(capture.GetNextPacketSize(out frames));
        }
        buffer.Read(pcm,0,pcm.Length);
    }
    public void Clear(){buffer.ClearBuffer();}
    public void Dispose(){
        if(client!=null&&started){client.Stop();started=false;}
        if(capture!=null){Marshal.ReleaseComObject(capture);capture=null;}
        if(client!=null){Marshal.ReleaseComObject(client);client=null;}
        if(ready!=null){ready.Dispose();ready=null;}
        if(comInitialized){CoUninitialize();comInitialized=false;}
    }
}
