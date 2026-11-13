using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Diagnostics;
using System.Collections.Generic;

sealed class Device {
    public string Id, Name;
    public byte[] Key;
}

sealed class Receiver : IDisposable {
    internal const int Port = 43781;
    readonly string file;
    readonly UdpClient udp;
    readonly Dictionary<string,Device> devices = new Dictionary<string,Device>();
    readonly Stopwatch clock = Stopwatch.StartNew();
    internal readonly string PcId;
    Device invite, active;
    long expires, lastAudio;
    volatile bool closed;
    Output output;
    string transcript;
    readonly Dictionary<string, Challenge> challenges = new Dictionary<string, Challenge>();
    sealed class Challenge {
        public string Text;
        public long Until;
    }
    Aes aes;
    ICryptoTransform encrypt;
    HMACSHA256 auth;
    readonly byte[] counters = new byte[960], mask = new byte[960];
    int highest = -1;
    ulong seen;
    public volatile string Status = "Ожидание телефона";
    public Receiver(string path, int port) {
        file = path;
        PcId = Guid.NewGuid().ToString("N");
        if (File.Exists(file)) {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(file),null,DataProtectionScope.CurrentUser);
            using (var r = new BinaryReader(new MemoryStream(bytes))) {
                PcId = r.ReadString();
                while (r.BaseStream.Position < r.BaseStream.Length) {
                    var d = new Device { Id=r.ReadString(), Name=r.ReadString(), Key=r.ReadBytes(32) };
                    devices.Add(d.Id,d);
                }
            }
        }
        udp = new UdpClient(AddressFamily.InterNetwork);
        try {
            udp.ExclusiveAddressUse = true;
            udp.Client.ReceiveBufferSize = 512*1024;
            udp.Client.Bind(new IPEndPoint(IPAddress.Any,port));
            udp.Client.ReceiveTimeout = 50;
        } catch { udp.Close(); throw; }
    }
    void Save() {
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        using (var mem = new MemoryStream()) using (var w = new BinaryWriter(mem)) {
            w.Write(PcId);
            foreach (var d in devices.Values) { w.Write(d.Id); w.Write(d.Name); w.Write(d.Key); }
            w.Flush();
            File.WriteAllBytes(file+".new",ProtectedData.Protect(mem.ToArray(),null,DataProtectionScope.CurrentUser));
            if (File.Exists(file)) File.Replace(file+".new",file,null);
            else File.Move(file+".new",file);
        }
    }
    static byte[] RandomBytes(int size) {
        var data=new byte[size];
        using (var rng=RandomNumberGenerator.Create()) rng.GetBytes(data);
        return data;
    }
    internal static string B64(byte[] bytes) { return Convert.ToBase64String(bytes); }
    static byte[] Mac(byte[] key,string text) {
        using (var h=new HMACSHA256(key)) return h.ComputeHash(Encoding.UTF8.GetBytes(text));
    }
    static bool Matches(byte[] expected,byte[] data,int start,int count) {
        if(start<0 || data.Length-start!=count || expected.Length<count) return false;
        int diff=0;
        for(int i=0;i<count;i++) diff |= expected[i]^data[start+i];
        return diff==0;
    }
    // One pending commitment at a time. The phone commits to its random key
    // before seeing our challenge. The displayed digits bind both identities.
    string commitment, phoneLabel, offer, digits;
    RSACryptoServiceProvider rsa;
    public string Digits { get { lock(this) return clock.ElapsedMilliseconds<expires ? digits : null; } }
    public string PendingName { get { lock(this) return phoneLabel; } }
    public void Decide(string displayed,bool allow) {
        lock(this) {
            if(digits==null || digits!=displayed || clock.ElapsedMilliseconds>=expires) return;
            if(allow) {
                devices.Add(invite.Id,invite);
                try { Save(); } catch { devices.Remove(invite.Id); throw; }
            }
            ClearRequest();
        }
    }
    void ClearRequest() {
        if(rsa!=null) rsa.Dispose();
        rsa=null; invite=null; commitment=null; digits=null; offer=null; phoneLabel=null;
    }
    void Pairing(string[] f,IPEndPoint src) {
        if(commitment!=null && clock.ElapsedMilliseconds>=expires) ClearRequest();
        string pcName=B64(Encoding.UTF8.GetBytes(Environment.MachineName));
        if(f.Length==2 && f[0]=="NEAR" && f[1].Length==24) {
            Reply("PC|"+f[1]+"|"+PcId+"|"+pcName,src); return;
        }
        if(f.Length==4 && f[0]=="JOIN" && f[1]==PcId && Convert.FromBase64String(f[2]).Length==32) {
            if(commitment==null) {
                var label=Convert.FromBase64String(f[3]);
                if(label.Length==0 || label.Length>120) return;
                var provider=new CspParameters { Flags=CspProviderFlags.CreateEphemeralKey };
                rsa=new RSACryptoServiceProvider(2048,provider);
                var pub=rsa.ExportParameters(false);
                commitment=f[2]; phoneLabel=Encoding.UTF8.GetString(label);
                invite=new Device { Id=Guid.NewGuid().ToString("N"),Name=phoneLabel };
                offer=String.Join("|","KEY",PcId,pcName,invite.Id,commitment,f[3],
                    B64(RandomBytes(16)),B64(pub.Modulus),B64(pub.Exponent));
                expires=clock.ElapsedMilliseconds+45000;
            }
            if(commitment==f[2]) Reply(offer,src);
            return;
        }
        if(f.Length!=3 || f[0]!="OPEN" || invite==null || invite.Id!=f[1]) return;
        if(digits==null) {
            var cipher=Convert.FromBase64String(f[2]);
            if(cipher.Length!=256) return;
            byte[] key;
            try { key=rsa.Decrypt(cipher,true); } catch(CryptographicException) { return; }
            using(var hash=SHA256.Create())
                if(key.Length!=32 || B64(hash.ComputeHash(key))!=commitment) return;
            invite.Key=key;
            var mac=Mac(key,"compare|"+offer);
            uint n=(uint)(mac[0]<<24 | mac[1]<<16 | mac[2]<<8 | mac[3]);
            digits=(n%1000000).ToString("D6",System.Globalization.CultureInfo.InvariantCulture);
        }
        Reply("WAIT|"+B64(Mac(invite.Key,"wait|"+offer)),src);
    }
    public Device[] Devices() { lock(this) return devices.Values.ToArray(); }
    public void Forget(string id) {
        lock(this) {
            Device old;
            if (!devices.TryGetValue(id,out old)) return;
            devices.Remove(id);
            try { Save(); } catch { devices[id]=old; throw; }
            challenges.Remove(id);
            if(active==old) Reset();
        }
    }
    void Reset() {
        if(output!=null) output.Dispose();
        if(encrypt!=null) encrypt.Dispose();
        if(aes!=null) aes.Dispose();
        if(auth!=null) auth.Dispose();
        output=null; encrypt=null; aes=null; auth=null; active=null; transcript=null;
        highest=-1; seen=0; Status="Ожидание телефона"; udp.Client.ReceiveTimeout=50;
    }
    void Reply(string text,IPEndPoint dest) {
        var bytes=Encoding.ASCII.GetBytes(text); udp.Send(bytes,bytes.Length,dest);
    }
    void Control(byte[] data,IPEndPoint src) {
        string[] f=Encoding.ASCII.GetString(data).Split('|');
        if(f[0]=="NEAR" || f[0]=="JOIN" || f[0]=="OPEN") { Pairing(f,src); return; }
        if(f.Length!=6 || (f[0]!="H" && f[0]!="F")) return;
        Device d;
        if(!devices.TryGetValue(f[1],out d)) return;
        string body=String.Join("|",f,0,5);
        if(!Matches(Mac(d.Key,body),Convert.FromBase64String(f[5]),0,32)) return;
        if(f[0]=="H") {
            if(Convert.FromBase64String(f[2]).Length!=16 || (f[3]!="pair" && f[3]!="play")) return;
            if(f[3]=="play" && d==invite) return;
            string prefix=body.Substring(2)+"|";
            Challenge c;
            if(!challenges.TryGetValue(d.Id,out c) || c.Until<clock.ElapsedMilliseconds || !c.Text.StartsWith(prefix,StringComparison.Ordinal)) {
                c=new Challenge {Text=prefix+B64(RandomBytes(16)),Until=clock.ElapsedMilliseconds+5000};
                challenges[d.Id]=c;
            }
            Reply("C|"+c.Text+"|"+B64(Mac(d.Key,"C|"+c.Text)),src);
            return;
        }
        Challenge pending;
        if(!challenges.TryGetValue(d.Id,out pending) || pending.Until<clock.ElapsedMilliseconds) return;
        var parts=pending.Text.Split('|');
        if(f[2]!=parts[1] || f[3]!=parts[4] || f[4]!=parts[2]) return;
        if(f[4]=="play" && transcript!=pending.Text) {
            if(active!=null && active!=d && clock.ElapsedMilliseconds-lastAudio<2000) return;
            Reset(); active=d; transcript=pending.Text; lastAudio=clock.ElapsedMilliseconds;
            aes=Aes.Create(); aes.Mode=CipherMode.ECB; aes.Padding=PaddingMode.None;
            aes.Key=Mac(d.Key,"enc|"+transcript); encrypt=aes.CreateEncryptor();
            auth=new HMACSHA256(Mac(d.Key,"mac|"+transcript));
            udp.Client.ReceiveTimeout=10;
        }
        // A finished challenge cannot reopen an expired audio session.
        if(f[4]=="play") challenges.Remove(d.Id);
        Reply("OK|"+B64(Mac(d.Key,"OK|"+pending.Text)),src);
    }
    void Audio(byte[] data,IPEndPoint src) {
        if(active==null || data.Length!=992 || data[0]!=65 || data[1]!=68 || data[2]!=50 || data[3]!=80) return;
        int seq=IPAddress.NetworkToHostOrder(BitConverter.ToInt32(data,12));
        if(seq<0 || (highest>=seq && (highest-seq>=64 || (seen & (1UL<<(highest-seq)))!=0))) return;
        if(!Matches(auth.ComputeHash(data,0,976),data,976,16)) return;
        if(seq>highest) { long gap=(long)seq-highest; seen=gap>=64?1:(seen<<(int)gap)|1; highest=seq; }
        else seen |= 1UL<<(highest-seq);
        for(int i=0;i<60;i++) {
            Buffer.BlockCopy(data,12,counters,i*16,4);
            counters[i*16+15]=(byte)i;
        }
        encrypt.TransformBlock(counters,0,960,mask,0);
        for(int i=0;i<960;i++) data[16+i]^=mask[i];
        if(seq%40==0) {
            var ack=new byte[21]; ack[0]=75; Buffer.BlockCopy(data,12,ack,1,4);
            Buffer.BlockCopy(auth.ComputeHash(ack,0,5),0,ack,5,16);
            udp.Send(ack,ack.Length,src);
        }
        if(output==null) {
            output=new Output(seq);
            Status="Трансляция · "+active.Name;
        }
        output.Add(seq,data); output.Pump();
        lastAudio=clock.ElapsedMilliseconds;
        if(seq%200==0) Status="Трансляция · "+active.Name+" · буфер "+output.BufferMs+" мс";
    }
    public void Run() {
        try {
            while(!closed) {
                IPEndPoint src=new IPEndPoint(IPAddress.Any,0);
                byte[] data=null;
                try { data=udp.Receive(ref src); }
                catch(SocketException e) {
                    if(e.SocketErrorCode!=SocketError.TimedOut && e.SocketErrorCode!=SocketError.ConnectionReset) throw;
                }
                lock(this) {
                    if(closed) return;
                    if(active!=null && clock.ElapsedMilliseconds-lastAudio>2200) Reset();
                    if(data==null) { if(output!=null) output.Pump(); continue; }
                    if(data.Length==992) Audio(data,src);
                    else if(data.Length<=768) {
                        try { Control(data,src); } catch(FormatException) { }
                    }
                }
            }
        } catch(Exception e) { if(!closed) Status="Ошибка приёмника: "+e.Message; }
    }
    public void Dispose() { lock(this) { closed=true; ClearRequest(); Reset(); udp.Close(); } }
}
