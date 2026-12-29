using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Diagnostics;

// Headers and PCM storage must stay at fixed addresses until the device returns them.
sealed class Output : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack=2)]
    struct Format {
        public ushort tag, channels;
        public uint rate, bytesPerSecond;
        public ushort alignment, bits, extra;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Header {
        public IntPtr data;
        public uint length, recorded;
        public UIntPtr user;
        public uint flags, loops;
        public IntPtr next, reserved;
    }
    [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, uint device, ref Format f, IntPtr cb, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h,IntPtr p,int size);
    [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h,IntPtr p,int size);
    [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h,IntPtr p,int size);
    [DllImport("winmm.dll")] static extern int waveOutPause(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveOutRestart(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);
    readonly IntPtr device;
    const int FramesPerBlock = 4, FrameBytes = 960, BlockBytes = FrameBytes * FramesPerBlock;
    readonly IntPtr[] slots = new IntPtr[10];
    readonly Stopwatch playback = Stopwatch.StartNew();
    long playUntil;
    readonly byte[] block = new byte[BlockBytes];
    readonly Dictionary<int,byte[]> pending = new Dictionary<int,byte[]>();
    int next, newest, target = 16;
    public int Missing, Restarts, Late, Discarded, Resets;

    public int QueueMs {get{return Math.Max(0,newest-next+1)*5+(int)Math.Max(0,playUntil-playback.ElapsedMilliseconds);}}
    public int Volume=100;
    public int BufferMs { get { return target * 5; } }
    static readonly int size = Marshal.SizeOf(typeof(Header));
    static readonly int flagOffset = Marshal.OffsetOf(typeof(Header),"flags").ToInt32();
    int cursor, queued;
    bool priming = true;
    static void Check(int result) {
        if (result != 0) throw new InvalidOperationException("Ошибка вывода звука Windows (" + result + ")");
    }
    public Output(int first) {
        next = newest = first;
        var format = new Format { tag=1, channels=2, rate=48000, bytesPerSecond=192000, alignment=4, bits=16 };
        Check(waveOutOpen(out device,uint.MaxValue,ref format,IntPtr.Zero,IntPtr.Zero,0));
        try {
            foreach (int i in System.Linq.Enumerable.Range(0,slots.Length)) {
                slots[i] = Marshal.AllocHGlobal(size+BlockBytes);
                var header = new Header { data=IntPtr.Add(slots[i],size), length=BlockBytes };
                Marshal.StructureToPtr(header,slots[i],false);
                Check(waveOutPrepareHeader(device,slots[i],size));
            }
            Check(waveOutPause(device));
        } catch { Dispose(); throw; }
    }
    public void Add(int seq, byte[] packet) {
        if (seq < next) {Late++;return;}
        newest=Math.Max(newest,seq);
        long deviceMs=Math.Max(0,playUntil-playback.ElapsedMilliseconds);
        if (((long)newest-next+1)*5+deviceMs>240) {
            // Keep the newest contiguous time window and let submitted blocks finish.
            // Resetting waveOut here would turn each Wi-Fi burst into another pause.
            next=newest-target+1;
            var expired=new List<int>();
            foreach(int number in pending.Keys)if(number<next)expired.Add(number);
            foreach(int number in expired)pending.Remove(number);
            Discarded+=expired.Count;Resets++;
            if(seq<next){Late++;return;}
        }
        pending[seq] = packet;
    }
    public void Pump() {
        while (queued > 0) {
            int oldest = (cursor + slots.Length - queued) % slots.Length;
            if ((Marshal.ReadInt32(slots[oldest],flagOffset) & 1) == 0) break;
            queued--;
        }
        long now = playback.ElapsedMilliseconds;
        if (!priming && queued == 0 && now > playUntil + 10) {
            priming = true;
            target = Math.Min(32,target+4);
            Restarts++;
        }
        int span = unchecked(newest-next+1);
        if (priming) {
            if (span < target) return;
            playUntil = now;
        }
        while (queued < slots.Length && span >= FramesPerBlock && (priming || playUntil-now<60)) {
            // Give out-of-order packets another device block to arrive when possible.
            if (!priming && playUntil-now >= 30 && span < FramesPerBlock*2) break;
            for (int i=0; i<FramesPerBlock; i++) {
                byte[] frame;
                if (pending.TryGetValue(next,out frame)) {
                    Buffer.BlockCopy(frame,16,block,i*FrameBytes,FrameBytes);
                    pending.Remove(next);
                } else {
                    Array.Clear(block,i*FrameBytes,FrameBytes);
                    Missing++;
                }
                next = unchecked(next+1);
            }
            for(int i=0;i<BlockBytes;i+=2) {
                int sample=(short)(block[i] | block[i+1]<<8);
                int scaled=sample*Volume/100;
                block[i]=(byte)scaled;block[i+1]=(byte)(scaled>>8);
            }
            var slot = slots[cursor];
            Marshal.Copy(block,0,IntPtr.Add(slot,size),BlockBytes);
            Check(waveOutWrite(device,slot,size));
            cursor = (cursor+1) % slots.Length;
            queued++;
            playUntil = Math.Max(now,playUntil) + FramesPerBlock*5;
            span -= FramesPerBlock;
            if(playUntil-now>=60)break;
        }
        if (priming && queued > 0) { Check(waveOutRestart(device)); priming = false; }
    }
    public void Dispose() {
        waveOutReset(device);
        foreach (var slot in slots) if (slot != IntPtr.Zero) {
            waveOutUnprepareHeader(device,slot,size);
            Marshal.FreeHGlobal(slot);
        }
        waveOutClose(device);
    }
}
