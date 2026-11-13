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
    public int Missing, Restarts;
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
        int ahead = unchecked(seq-next);
        if (ahead < 0) return;
        if (ahead > 48) {
            // Bound latency after a long interruption, retaining the most recent packets.
            int first = unchecked(seq-target+1);
            foreach (int key in new List<int>(pending.Keys))
                if (unchecked(key-first) < 0) pending.Remove(key);
            next = first;
        }
        if (unchecked(seq-newest) > 0) newest = seq;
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
        while (queued < slots.Length && span >= FramesPerBlock) {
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
            var slot = slots[cursor];
            Marshal.Copy(block,0,IntPtr.Add(slot,size),BlockBytes);
            Check(waveOutWrite(device,slot,size));
            cursor = (cursor+1) % slots.Length;
            queued++;
            playUntil = Math.Max(now,playUntil) + FramesPerBlock*5;
            span -= FramesPerBlock;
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

class Receiver {
    static readonly byte[] reply = Encoding.ASCII.GetBytes("AD1!"+Pair.Key);
    static int ReadInt(byte[] bytes,int offset) {
        return IPAddress.NetworkToHostOrder(BitConverter.ToInt32(bytes,offset));
    }
    static void Listen() {
        using (var udp = new UdpClient(AddressFamily.InterNetwork)) {
            udp.ExclusiveAddressUse = true;
            udp.Client.ReceiveBufferSize = 512 * 1024;
            udp.Client.Bind(new IPEndPoint(IPAddress.Any,43781));
            udp.Client.ReceiveTimeout = 500;
            IPAddress phone = null;
            long session = 0, lastAudio = 0, lastHello = 0;
            long lastReport = 0;
            Output output = null;
            var clock = Stopwatch.StartNew();
            Console.WriteLine("Ожидание телефона… Для выхода закройте окно.");
            try {
                while (true) {
                    IPEndPoint source = new IPEndPoint(IPAddress.Any,0);
                    byte[] data = null;
                    try { data = udp.Receive(ref source); }
                    catch (SocketException e) {
                        if (e.SocketErrorCode != SocketError.TimedOut && e.SocketErrorCode != SocketError.ConnectionReset) throw;
                    }
                    long now = clock.ElapsedMilliseconds;
                    if (output != null && now-lastAudio > 1000) {
                        output.Dispose(); output = null;
                        udp.Client.ReceiveTimeout = 500;
                        Console.WriteLine("Ожидание звука…");
                    }
                    if (data == null) {
                        if (output != null) output.Pump();
                        continue;
                    }
                    if (data.Length == reply.Length && Encoding.ASCII.GetString(data) == "AD1?"+Pair.Key) {
                        if (phone == null || phone.Equals(source.Address) || now-lastHello > 4000) {
                            phone = source.Address; lastHello = now;
                            udp.Send(reply,reply.Length,source);
                        }
                        continue;
                    }
                    if (!source.Address.Equals(phone) || now-lastHello > 6000 || data.Length != 976 || ReadInt(data,0) != 0x41443150) continue;
                    long id = BitConverter.ToInt64(data,4);
                    int seq = ReadInt(data,12);
                    if (output == null || session != id) {
                        if (output != null) output.Dispose();
                        output = new Output(seq); session = id; lastReport = now;
                        udp.Client.ReceiveTimeout = 10;
                        Console.WriteLine("Трансляция с " + phone);
                    }
                    output.Add(seq,data);
                    output.Pump();
                    lastAudio = now;
                    if (now-lastReport >= 10000) {
                        Console.WriteLine("Буфер {0} мс | Пропущено пакетов: {1} | Опустошений буфера: {2}",
                            output.BufferMs,output.Missing,output.Restarts);
                        lastReport = now;
                    }
                }
            } finally { if (output != null) output.Dispose(); }
        }
    }
    static int Main() {
        Console.OutputEncoding = Encoding.UTF8;
        try { Listen(); return 0; }
        catch (Exception e) {
            Console.Error.WriteLine(e.Message);
            if (!Console.IsInputRedirected) { Console.WriteLine("Нажмите Enter для выхода."); Console.ReadLine(); }
            return 1;
        }
    }
}
