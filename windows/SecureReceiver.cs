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
    public override string ToString(){return Id.Substring(0,6)+" · "+Name;}
}

sealed class PairRequest {
    public readonly string Name,Digits;
    internal PairRequest(string name,string digits){Name=name;Digits=digits;}
}

sealed class Receiver : IDisposable {
    internal const int Port = 43781;
    readonly string file;
    UdpClient udp;
    readonly int port;
    readonly Dictionary<string,Device> devices = new Dictionary<string,Device>();
    readonly Stopwatch clock = Stopwatch.StartNew();
    internal readonly string PcId;
    Device invite,replacement;
    PairRequest request;
    bool approved;
    string pairingError;
    readonly Dictionary<string,AudioSession> sessions=new Dictionary<string,AudioSession>();
    readonly Dictionary<string,int> levels=new Dictionary<string,int>();
    bool sending;
    readonly string disabledFile;
    bool receiving;
    public bool Receiving {get {lock(this)return receiving;}}
    public bool Discoverable {get {lock(this)return receiving && !sending && !closed && udp!=null;}}
    string IdleStatus {get {return sending?"Передача системного звука":receiving?"Ожидание телефона":"Приём выключен";}}
    long expires;
    volatile bool closed;
    readonly Dictionary<string, Challenge> challenges = new Dictionary<string, Challenge>();
    sealed class Challenge {
        public string Text;
        public long Until;
        public bool Finished;
    }
    public volatile string Status = "Ожидание телефона";
    public Receiver(string path, int port) {
        file = path;
        this.port = port;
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
        } else Save(); // DNS-SD must keep the same public ID even before the first pairing.
        disabledFile=Path.Combine(Path.GetDirectoryName(file),"receive.disabled");
        receiving=!File.Exists(disabledFile);
        Status=IdleStatus;
    }
    UdpClient OpenSocket() {
        var socket = new UdpClient(AddressFamily.InterNetwork);
        try {
            socket.ExclusiveAddressUse = true;
            socket.Client.ReceiveBufferSize = 512*1024;
            socket.Client.Bind(new IPEndPoint(IPAddress.Any,port));
            socket.Client.ReceiveTimeout = 50;
            return socket;
        } catch { socket.Close(); throw; }
    }
    internal static bool RetryOnSameSocket(SocketError error) {
        return error==SocketError.TimedOut || error==SocketError.ConnectionReset ||
            error==SocketError.NoBufferSpaceAvailable || error==SocketError.WouldBlock ||
            error==SocketError.TryAgain || error==SocketError.MessageSize;
    }
    void WaitForNetwork() {
        for(int i=0;i<10 && !closed;i++) System.Threading.Thread.Sleep(50);
    }
    // Called with the receiver lock held.
    void DropSocket() {
        if(udp!=null)udp.Close();
        udp=null;
        ClearRequest();challenges.Clear();Reset();
    }
    public void SetReceiving(bool enabled) {
        lock(this) {
            if(receiving==enabled)return;
            if(enabled)File.Delete(disabledFile);
            else {
                Directory.CreateDirectory(Path.GetDirectoryName(disabledFile));
                File.WriteAllBytes(disabledFile,new byte[0]);
            }
            receiving=enabled;
            if(!enabled)DropSocket();
            Status=IdleStatus;
            System.Threading.Monitor.PulseAll(this);
        }
    }
    void Save(Device add=null,Device remove=null) {
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        using (var mem = new MemoryStream()) using (var w = new BinaryWriter(mem)) {
            w.Write(PcId);
            var snapshot=devices.Values.Where(d=>d!=remove);
            if(add!=null)snapshot=snapshot.Concat(new[]{add});
            foreach (var d in snapshot) { w.Write(d.Id); w.Write(d.Name); w.Write(d.Key); }
            w.Flush();
            File.WriteAllBytes(file+".new",ProtectedData.Protect(mem.ToArray(),null,DataProtectionScope.CurrentUser));
            if (File.Exists(file)) File.Replace(file+".new",file,null);
            else File.Move(file+".new",file);
        }
    }
    internal static byte[] RandomBytes(int size) {
        var data=new byte[size];
        using (var rng=RandomNumberGenerator.Create()) rng.GetBytes(data);
        return data;
    }
    internal static string B64(byte[] bytes) { return Convert.ToBase64String(bytes); }
    internal static byte[] Mac(byte[] key,string text) {
        using (var h=new HMACSHA256(key)) return h.ComputeHash(Encoding.UTF8.GetBytes(text));
    }
    internal static bool Matches(byte[] expected,byte[] data,int start,int count) {
        if(start<0 || data.Length-start!=count || expected.Length<count) return false;
        int diff=0;
        for(int i=0;i<count;i++) diff |= expected[i]^data[start+i];
        return diff==0;
    }
    // One pending commitment at a time. The phone commits to its random key
    // before seeing our challenge. The displayed digits bind both identities.
    string commitment, offer;
    RSACryptoServiceProvider rsa;
    public PairRequest Pending { get { lock(this) return clock.ElapsedMilliseconds<expires && !approved ? request : null; } }
    public string Digits { get { var current=Pending;return current==null?null:current.Digits; } }
    public string TakePairingError(){lock(this){var error=pairingError;pairingError=null;return error;}}
    bool CanReplace(Device old) {
        Device saved;
        return old!=null && invite!=null && old.Name==invite.Name &&
            devices.TryGetValue(old.Id,out saved) && old==saved && !sessions.ContainsKey(old.Id);
    }
    public Device[] Replacements(PairRequest displayed){
        lock(this)return displayed!=null && displayed==Pending
            ? devices.Values.Where(CanReplace).ToArray() : new Device[0];
    }
    public void Decide(string displayed,bool allow) {
        var current=Pending;
        if(current!=null && current.Digits==displayed)Decide(current,allow,null);
    }
    public bool Decide(PairRequest displayed,bool allow,Device replace) {
        lock(this) {
            if(displayed==null || displayed!=Pending)return false;
            if(!allow){ClearRequest();return true;}
            if(replace!=null && !CanReplace(replace))return false;
            // Approval only permits an authenticated pairing handshake. Keep
            // the old device until the sender proves it is still participating.
            approved=true;
            replacement=replace;
            expires=Math.Min(expires,clock.ElapsedMilliseconds+10000);
            return true;
        }
    }
    bool FailPairing(string reason) {
        pairingError=reason;
        ClearRequest();
        return false;
    }
    // Called with the receiver lock held, before the first OK. An old device
    // can start streaming while the user is comparing the codes.
    bool CommitPairing(){
        if(replacement!=null && !CanReplace(replacement))
            return FailPairing("Устройство уже подключилось или было удалено. Повторите сопряжение.");
        const string failed="Не удалось сохранить сопряжение. Проверьте доступ к папке приложения.";
        try{Save(invite,replacement);}
        catch(IOException){return FailPairing(failed);}
        catch(UnauthorizedAccessException){return FailPairing(failed);}
        catch(CryptographicException){return FailPairing(failed);}
        devices.Add(invite.Id,invite);
        if(replacement!=null){
            levels[invite.Id]=Volume(replacement.Id);
            RemoveDevice(replacement.Id);
        }
        ClearRequest();
        return true;
    }
    void ClearRequest() {
        if(rsa!=null) rsa.Dispose();
        if(invite!=null && !devices.ContainsKey(invite.Id))challenges.Remove(invite.Id);
        rsa=null; invite=null; commitment=null; request=null; offer=null; replacement=null;approved=false;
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
                commitment=f[2];
                invite=new Device { Id=Guid.NewGuid().ToString("N"),Name=Encoding.UTF8.GetString(label) };
                offer=String.Join("|","KEY",PcId,pcName,invite.Id,commitment,f[3],
                    B64(RandomBytes(16)),B64(pub.Modulus),B64(pub.Exponent));
                expires=clock.ElapsedMilliseconds+45000;
            }
            if(commitment==f[2]) Reply(offer,src);
            return;
        }
        if(f.Length!=3 || f[0]!="OPEN" || invite==null || invite.Id!=f[1]) return;
        if(request==null) {
            var cipher=Convert.FromBase64String(f[2]);
            if(cipher.Length!=256) return;
            byte[] key;
            try { key=rsa.Decrypt(cipher,true); } catch(CryptographicException) { return; }
            using(var hash=SHA256.Create())
                if(key.Length!=32 || B64(hash.ComputeHash(key))!=commitment) return;
            invite.Key=key;
            var mac=Mac(key,"compare|"+offer);
            uint n=(uint)(mac[0]<<24 | mac[1]<<16 | mac[2]<<8 | mac[3]);
            request=new PairRequest(invite.Name,(n%1000000).ToString("D6",System.Globalization.CultureInfo.InvariantCulture));
        }
        Reply("WAIT|"+B64(Mac(invite.Key,"wait|"+offer)),src);
    }
    public Device[] Devices() { lock(this) return devices.Values.ToArray(); }
    public void Forget(string id) {
        lock(this) {
            Device old;
            if (!devices.TryGetValue(id,out old)) return;
            Save(null,old);
            RemoveDevice(id);
        }
    }
    void RemoveDevice(string id){
        devices.Remove(id);
        levels.Remove(id);
        challenges.Remove(id);
        RemoveSession(id);
    }
    void RemoveSession(string id) {
        AudioSession session;
        if(sessions.TryGetValue(id,out session)){sessions.Remove(id);session.Dispose();}
    }
    void Reset() {
        foreach(var session in sessions.Values)session.Dispose();
        sessions.Clear();
    }
    public void SetSending(bool value) {
        lock(this) {
            sending=value;
            if(value) Reset();
            Status=IdleStatus;
        }
    }
    public bool IsActive(string id){lock(this){AudioSession s;return sessions.TryGetValue(id,out s) && clock.ElapsedMilliseconds-s.LastAudio<2000;}}
    public int Volume(string id){lock(this){int value;return levels.TryGetValue(id,out value)?value:100;}}
    public void SetVolume(string id,int value){
        lock(this){
            if(!devices.ContainsKey(id))return;
            levels[id]=Math.Max(0,Math.Min(100,value));
            AudioSession session;
            if(sessions.TryGetValue(id,out session))session.Volume=levels[id];
        }
    }
    void Reply(string text,IPEndPoint dest) {
        var bytes=Encoding.ASCII.GetBytes(text); udp.Send(bytes,bytes.Length,dest);
    }
    void Control(byte[] data,IPEndPoint src) {
        string[] f=Encoding.ASCII.GetString(data).Split('|');
        if(f[0]=="NEAR" || f[0]=="JOIN" || f[0]=="OPEN") { Pairing(f,src); return; }
        if(f.Length!=6 || (f[0]!="H" && f[0]!="F")) return;
        Device d;
        if(!devices.TryGetValue(f[1],out d)){
            int modeIndex=f[0]=="H"?3:4;
            if(!approved || invite==null || f[1]!=invite.Id || f[modeIndex]!="pair" || clock.ElapsedMilliseconds>=expires)return;
            d=invite;
        }
        string body=String.Join("|",f,0,5);
        if(!Matches(Mac(d.Key,body),Convert.FromBase64String(f[5]),0,32)) return;
        if(f[0]=="H") {
            if(Convert.FromBase64String(f[2]).Length!=16 || (f[3]!="pair" && f[3]!="play")) return;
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
        if(pending.Finished) {
            AudioSession current;
            if(f[4]=="play" && (!sessions.TryGetValue(d.Id,out current) || current.Transcript!=pending.Text))return;
            Reply("OK|"+B64(Mac(d.Key,"OK|"+pending.Text)),src);return;
        }
        if(d==invite && !CommitPairing())return;
        if(f[4]=="play") {
            if(sending)return;
            AudioSession existing;
            if(!sessions.TryGetValue(d.Id,out existing) || existing.Transcript!=pending.Text) {
                RemoveSession(d.Id);
                Diagnostics.Add("Защищённый аудиосеанс установлен");
                sessions[d.Id]=new AudioSession(d,pending.Text,clock.ElapsedMilliseconds,Volume(d.Id));
            }
            udp.Client.ReceiveTimeout=10;
        }
        // Retransmit a lost final response, but never recreate a finished session.
        pending.Finished=true;
        Reply("OK|"+B64(Mac(d.Key,"OK|"+pending.Text)),src);
    }
    void Audio(byte[] data,IPEndPoint src) {
        if(data.Length!=992 || data[0]!=65 || data[1]!=68 || data[2]!=50 || data[3]!=80)return;
        foreach(var id in sessions.Keys.ToArray()) {
            var session=sessions[id];
            try {if(!session.Accept(data,clock.ElapsedMilliseconds))continue;}
            catch(InvalidOperationException) {Diagnostics.Add("Ошибка вывода аудио; сеанс сброшен");RemoveSession(id);return;}
            int seq=IPAddress.NetworkToHostOrder(BitConverter.ToInt32(data,12));
            if(seq%40==0) {
                var ack=session.Acknowledge(data);
                udp.Send(ack,ack.Length,src);
            }
            return;
        }
    }
    void PumpSessions() {
        foreach(var id in sessions.Keys.ToArray()) {
            var session=sessions[id];
            if(clock.ElapsedMilliseconds-session.LastSeen>10000) {Diagnostics.Add("Истёк срок ожидания источника");RemoveSession(id);continue;}
            try {session.Pump();session.Report(clock.ElapsedMilliseconds,Array.IndexOf(sessions.Keys.ToArray(),id)+1);}
            catch(InvalidOperationException) {Diagnostics.Add("Ошибка вывода аудио; сеанс сброшен");RemoveSession(id);}
        }
    }
    public string PlaybackOverview(){
        lock(this){
            if(sessions.Count==0)return Status;
            return string.Join("\n\n",sessions.Select(entry=>devices[entry.Key].Name+"\n"+entry.Value.PlaybackInfo(clock.ElapsedMilliseconds)).ToArray());
        }
    }
    public string DiagnosticSnapshot(){lock(this){return "Приёмник: "+Status+"\nАктивных сеансов: "+sessions.Count+"\n"+string.Join("\n",sessions.Values.Select((s,i)=>"Источник "+(i+1)+": "+s.Summary).ToArray());}}
    public void Run() {
        while(!closed) {
            UdpClient reading=null;
            try {
                lock(this) {
                    while(!closed && !receiving)System.Threading.Monitor.Wait(this);
                    if(closed)return;
                    if(udp==null)udp=OpenSocket();
                    reading=udp;
                }
                IPEndPoint src=new IPEndPoint(IPAddress.Any,0);
                byte[] data=null;
                try {data=reading.Receive(ref src);}
                catch(SocketException e) {
                    if(e.SocketErrorCode!=SocketError.TimedOut && e.SocketErrorCode!=SocketError.ConnectionReset)throw;
                }
                lock(this) {
                    if(closed)return;
                    if(udp!=reading)continue;
                    if(invite!=null && clock.ElapsedMilliseconds>=expires)ClearRequest();
                    PumpSessions();
                    udp.Client.ReceiveTimeout=sessions.Count==0?500:10;
                    if(!sending)Status=sessions.Count==0?"Ожидание телефона":"Трансляция · источников: "+sessions.Count;
                    if(data==null)continue;
                    if(data.Length==21 && data[0]==80) {
                        foreach(var session in sessions.Values){var pong=session.Probe(data,clock.ElapsedMilliseconds);if(pong!=null){udp.Send(pong,pong.Length,src);break;}}
                    }
                    else if(data.Length==992)Audio(data,src);
                    else if(data.Length<=768) {
                        try {Control(data,src);}
                        catch(FormatException) { }
                        catch(CryptographicException) { }
                    }
                }
            } catch(SocketException e) {
                lock(this){
                    if(closed)return;
                    if(!receiving || udp!=reading)continue;
                    Diagnostics.Add("Сеть: "+e.SocketErrorCode);
                    if(!RetryOnSameSocket(e.SocketErrorCode))DropSocket();
                    Status="Восстанавливаем соединение…";
                }
                WaitForNetwork();
            } catch(ObjectDisposedException) {
                lock(this){
                    if(closed)return;
                    if(!receiving || udp!=reading)continue;
                    DropSocket();
                }
                WaitForNetwork();
            }
        }
    }
    public void Resume(){lock(this){if(!closed && receiving){Diagnostics.Add("Пробуждение ПК: пересоздание соединения");DropSocket();}}}
    public void Dispose() { lock(this) { closed=true; DropSocket(); System.Threading.Monitor.PulseAll(this); } }
}
