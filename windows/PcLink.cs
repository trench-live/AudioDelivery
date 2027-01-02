using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Collections.Generic;
using System.Diagnostics;

sealed class Destination {
    public string Id,Host,Link;
    public volatile string Name,Alias;
    public bool VerifiedName;
    public volatile bool Duplicate;
    public string Label {get{return Alias??Name;}}
    public byte[] Key;
    public volatile int GainDb;
    // Both switches are opt-in and bound to this pairing, not just the host.
    volatile int playerPolicy;
    public int PlayerAccess {
        get {return playerPolicy&3;}
        set {if(value!=PlayerAccess)playerPolicy=unchecked((playerPolicy&~3)+4)|(value&3);}
    }
    public int PlayerGeneration {get{return playerPolicy;}}
    public bool SharePlayer { get {return (PlayerAccess&1)!=0;} }
    public bool AllowControls { get {return PlayerAccess==3;} }
    public override string ToString(){return Duplicate?Label+" · "+Id.Substring(0,6):Label;}
    public static void MarkDuplicates(IEnumerable<Destination> items){
        foreach(var item in items)item.Duplicate=items.Any(d=>d!=item && d.Label==item.Label);
    }
}
sealed class Destinations {
    readonly string path;
    public string Selected;
    readonly string selection;
    public readonly List<Destination> Items=new List<Destination>();
    public Destinations(string folder) {
        path=Path.Combine(folder,"destinations.dat");
        selection=Path.Combine(folder,"destination-selected.txt");
        Selected=File.Exists(selection)?File.ReadAllText(selection):"";
        if(!File.Exists(path))return;
        var data=ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
        using(var r=new BinaryReader(new MemoryStream(data)))
            while(r.BaseStream.Position<r.BaseStream.Length){
                var d=new Destination {Id=r.ReadString(),Name=r.ReadString(),Host=r.ReadString(),Link=r.ReadString(),Key=r.ReadBytes(32)};
                d.Alias=DeviceNames.Read(AliasPath(d));
                Items.Add(d);
            }
        Destination.MarkDuplicates(Items);
    }
    string AliasPath(Destination d){return DeviceNames.AliasPath(path,d.Id,false);}
    public void SetAlias(Destination d,string value){
        if(!Items.Contains(d))return;
        d.Alias=DeviceNames.Save(AliasPath(d),value);
        Destination.MarkDuplicates(Items);
    }
    public void Select(string id){Directory.CreateDirectory(Path.GetDirectoryName(selection));File.WriteAllText(selection,id);Selected=id;}
    public void SaveAddress(){
        Destination.MarkDuplicates(Items);
        // The user cannot edit the destination list while its sender is running.
        // A failed preference write must not interrupt a verified audio session.
        try{Save();}
        catch(IOException){Diagnostics.Add("Не удалось сохранить новый адрес приёмника");}
        catch(UnauthorizedAccessException){Diagnostics.Add("Нет доступа к настройкам приёмника");}
        catch(CryptographicException){Diagnostics.Add("Не удалось сохранить сопряжения");}
    }
    // Keep preferences separate so older versions can still read destinations.dat.
    string GainFile(Destination d){
        Guid id;
        if(!Guid.TryParseExact(d.Id,"N",out id))return null;
        return Path.Combine(Path.GetDirectoryName(path),"gain-"+id.ToString("N")+".txt");
    }
    public int ReadGain(Destination d){
        string file=GainFile(d);
        int value;
        if(!File.Exists(file) || !int.TryParse(File.ReadAllText(file),out value))return 0;
        return value>=0 && value<=OutputGain.MaximumDb?value:0;
    }
    public void SaveGain(Destination d){
        string file=GainFile(d);
        if(file==null)return;
        if(d.GainDb==0)File.Delete(file);
        else File.WriteAllText(file,d.GainDb.ToString());
    }
    string AccessFile(Destination d){
        // A remote receiver selects its own link id. Bind the preference to
        // the pairing key as well so re-pairing never inherits consent.
        if(d.Key==null || d.Key.Length!=32)return null;
        var binding=Receiver.Mac(d.Key,"player-access|"+d.Id+"|"+d.Link);
        return Path.Combine(Path.GetDirectoryName(path),"player-"+BitConverter.ToString(binding,0,16).Replace("-","")+".txt");
    }
    public void ReadAccess(Destination d){
        d.PlayerAccess=0;
        var file=AccessFile(d);
        if(!File.Exists(file))return;
        var access=File.ReadAllText(file);
        d.PlayerAccess=access=="3"?3:access=="1"?1:0;
    }
    public void SetAccess(Destination d,bool share,bool control){
        int next=share?(control?3:1):0;
        string file=AccessFile(d);
        if(file==null)throw new IOException("Сопрягите устройство заново.");
        // A revocation applies to this stream even if saving the preference fails.
        d.PlayerAccess&=next;
        if(next==0)File.Delete(file);
        else File.WriteAllText(file,next.ToString());
        d.PlayerAccess=next;
    }
    void ClearAccess(Destination d){
        try{SetAccess(d,false,false);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
    void Save() {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using(var data=new MemoryStream())using(var w=new BinaryWriter(data)){
            foreach(var d in Items){w.Write(d.Id);w.Write(d.Name);w.Write(d.Host);w.Write(d.Link);w.Write(d.Key);}
            w.Flush();File.WriteAllBytes(path+".new",ProtectedData.Protect(data.ToArray(),null,DataProtectionScope.CurrentUser));
            if(File.Exists(path))File.Replace(path+".new",path,null);else File.Move(path+".new",path);
        }
    }
    public void Add(Destination d){
        var prior=Items.ToArray();
        int index=Items.FindIndex(x=>x.Id==d.Id);
        if(index<0)Items.Add(d);
        else{
            d.Alias=Items[index].Alias;
            Items[index]=d;
        }
        try{Save();}catch{Items.Clear();Items.AddRange(prior);throw;}
        Destination.MarkDuplicates(Items);
        foreach(var old in prior)if(old.Id==d.Id && old.Link!=d.Link)ClearAccess(old);
    }
    public void Forget(Destination d){
        Items.Remove(d);
        try{Save();}catch{Items.Add(d);throw;}
        DeviceNames.Forget(AliasPath(d));
        Destination.MarkDuplicates(Items);
        ClearAccess(d);
        d.GainDb=0;
        try{SaveGain(d);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
}
sealed class PcLink : IDisposable {
    readonly UdpClient udp;
    readonly Func<bool> cancelled;
    readonly string encodedName;
    public PcLink(Func<bool> cancel=null,string name=null){
        encodedName=B(Encoding.UTF8.GetBytes(name??Environment.MachineName));
        cancelled=cancel ?? (()=>false);udp=new UdpClient(AddressFamily.InterNetwork);udp.EnableBroadcast=true;udp.Client.ReceiveTimeout=500;
    }
    public void Dispose(){udp.Close();}
    static string B(byte[] data){return Convert.ToBase64String(data);}
    static string Decode(string text){return Encoding.UTF8.GetString(Convert.FromBase64String(text));}
    public static IEnumerable<IPAddress> Broadcasts(){
        var result=new HashSet<IPAddress>();
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
            if(nic.OperationalStatus!=OperationalStatus.Up || nic.NetworkInterfaceType==NetworkInterfaceType.Loopback)continue;
            foreach(var local in nic.GetIPProperties().UnicastAddresses){
                if(local.Address.AddressFamily!=AddressFamily.InterNetwork || local.IPv4Mask==null)continue;
                var ip=local.Address.GetAddressBytes();var mask=local.IPv4Mask.GetAddressBytes();
                for(int i=0;i<4;i++)ip[i]|=(byte)~mask[i];
                result.Add(new IPAddress(ip));
            }
        }
        return result;
    }
    // Use only canonical dotted decimal on a directly attached LAN. IPAddress.TryParse
    // alone also accepts shorthand, hexadecimal and octal forms.
    static IPAddress DirectPeer(string host) {
        IPAddress peer;
        if(!IPAddress.TryParse(host,out peer) || peer.AddressFamily!=AddressFamily.InterNetwork || peer.ToString()!=host)
            throw new IOException("Введите IPv4-адрес приёмника.");
        var ip=peer.GetAddressBytes();
        if(ip[0]!=10 && !(ip[0]==172 && ip[1]>=16 && ip[1]<=31) &&
            !(ip[0]==192 && ip[1]==168) && !(ip[0]==169 && ip[1]==254))
            throw new IOException("Укажите локальный IP-адрес приёмника.");
        bool onLink=false;
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
            if(nic.OperationalStatus!=OperationalStatus.Up || nic.NetworkInterfaceType==NetworkInterfaceType.Loopback ||
                    nic.NetworkInterfaceType==NetworkInterfaceType.Tunnel || nic.NetworkInterfaceType==NetworkInterfaceType.Ppp)continue;
            foreach(var local in nic.GetIPProperties().UnicastAddresses){
                if(local.Address.AddressFamily!=AddressFamily.InterNetwork || local.IPv4Mask==null)continue;
                var mask=local.IPv4Mask.GetAddressBytes();
                if(mask[0]==0)continue;
                var own=local.Address.GetAddressBytes();
                bool sameNetwork=true,network=true,broadcast=true;
                for(int i=0;i<4;i++){
                    if((own[i]&mask[i])!=(ip[i]&mask[i]))sameNetwork=false;
                    if((ip[i]&~mask[i])!=0)network=false;
                    if((ip[i]|mask[i])!=255)broadcast=false;
                }
                if(!sameNetwork)continue;
                if(local.Address.Equals(peer) || (mask[3]<254 && (network || broadcast)))
                    throw new IOException("Укажите IP-адрес другого устройства.");
                onLink=true;
            }
        }
        if(!onLink)throw new IOException("Подключите оба устройства к одной сети и проверьте IP-адрес.");
        return peer;
    }
    void Send(string message,IPAddress ip){if(cancelled())throw new OperationCanceledException();var b=Encoding.ASCII.GetBytes(message);udp.Send(b,b.Length,new IPEndPoint(ip,Receiver.Port));}
    string Read(out IPEndPoint source){if(cancelled())throw new OperationCanceledException();source=new IPEndPoint(IPAddress.Any,0);return Encoding.ASCII.GetString(udp.Receive(ref source));}
    // Interleave discovery with the existing protocol instead of waiting for
    // a separate DNS scan. Direct pairing never probes a second destination.
    void Query(string text,IPAddress direct,string wanted,IPAddress hint,Func<IPEndPoint,string,bool> accept) {
        var targets=direct==null?Broadcasts().ToList():new List<IPAddress>{direct};
        if(hint!=null)targets.Insert(0,hint);
        Action<IPAddress> send=ip=>{try{Send(text,ip);}catch(SocketException){}};
        Bonjour.Browser browser=null;
        try {
            for(int attempt=0;attempt<3;attempt++){
                if(attempt==0 && hint!=null)send(hint);
                else foreach(var ip in targets)send(ip);
                // Give a known address a head start. On a working network an
                // ordinary connection needs no DNS query or additional socket.
                if(browser==null && direct==null && (hint==null || attempt>0))
                    browser=new Bonjour.Browser(wanted);
                if(browser!=null && (attempt==0 || attempt==2 || hint!=null))browser.Ask();
                var watch=Stopwatch.StartNew();
                while(watch.ElapsedMilliseconds<600){
                    if(cancelled())throw new OperationCanceledException();
                    if(browser!=null)browser.Drain(ip=>{
                        if(targets.Count<64 && !targets.Contains(ip)){targets.Add(ip);send(ip);}
                    });
                    IPEndPoint peer;
                    string answer;
                    try{
                        if(!udp.Client.Poll(60000,SelectMode.SelectRead))continue;
                        answer=Read(out peer);
                    }catch(SocketException e){
                        if(e.SocketErrorCode==SocketError.TimedOut || e.SocketErrorCode==SocketError.ConnectionReset)continue;
                        throw;
                    }
                    if(peer.Port!=Receiver.Port || (direct!=null && !peer.Address.Equals(direct)))continue;
                    if(accept(peer,answer))return;
                }
            }
        }finally{if(browser!=null)browser.Dispose();}
    }
    public Destination[] Discover(string self,string host=null) {
        var direct=host==null?null:DirectPeer(host);
        var found=new Dictionary<string,Destination>();
        string nonce=B(Receiver.RandomBytes(16));
        Query("NEAR|"+nonce,direct,null,null,(source,reply)=>{
            var f=reply.Split('|');
            Guid id;
            if(f.Length!=4 || f[0]!="PC" || f[1]!=nonce || f[2]==self ||
                !Guid.TryParseExact(f[2],"N",out id) || f[3].Length==0 || f[3].Length>160)return false;
            var name=DeviceNames.Decode(f[3],true);
            if(name==null)return false;
            found[f[2]]=new Destination {Id=f[2],Name=name,Host=source.Address.ToString()};
            return direct!=null;
        });
        Destination.MarkDuplicates(found.Values);
        return found.Values.ToArray();
    }
    string Exchange(IPAddress ip,string message,string prefix,Func<string,bool> valid=null) {
        for(int i=0;i<4;i++){
            Send(message,ip);var watch=Stopwatch.StartNew();
            while(watch.ElapsedMilliseconds<700){
                try{IPEndPoint src;var reply=Read(out src);if(src.Address.Equals(ip)&&src.Port==Receiver.Port&&reply.StartsWith(prefix,StringComparison.Ordinal) && (valid==null || valid(reply)))return reply;}
                catch(SocketException e){if(e.SocketErrorCode!=SocketError.TimedOut)throw;break;}
            }
        }
        throw new IOException("Приёмник не ответил.");
    }
    public string BeginPair(Destination d){
        d.Key=Receiver.RandomBytes(32);
        string commitment;
        using(var h=SHA256.Create())commitment=B(h.ComputeHash(d.Key));
        string name=encodedName;
        var peer=IPAddress.Parse(d.Host);
        string offer=Exchange(peer,"JOIN|"+d.Id+"|"+commitment+"|"+name,"KEY|"+d.Id+"|");
        var f=offer.Split('|');
        if(f.Length!=9||Decode(f[2])!=d.Name||f[4]!=commitment||f[5]!=name||Convert.FromBase64String(f[6]).Length!=16)
            throw new IOException("Ответ приёмника изменился.");
        d.Link=f[3];
        byte[] encrypted;
        using(var rsa=new RSACryptoServiceProvider()){
            rsa.PersistKeyInCsp=false;
            var modulus=Convert.FromBase64String(f[7]);var exponent=Convert.FromBase64String(f[8]);
            if(modulus.Length!=256||!exponent.SequenceEqual(new byte[]{1,0,1}))throw new IOException("Некорректный ключ.");
            rsa.ImportParameters(new RSAParameters {Modulus=modulus,Exponent=exponent});
            encrypted=rsa.Encrypt(d.Key,true);
        }
        string ack=Exchange(peer,"OPEN|"+d.Link+"|"+B(encrypted),"WAIT|");
        if(ack!="WAIT|"+B(Receiver.Mac(d.Key,"wait|"+offer)))throw new IOException("Проверка приёмника не прошла.");
        var mac=Receiver.Mac(d.Key,"compare|"+offer);
        uint number=(uint)(mac[0]<<24|mac[1]<<16|mac[2]<<8|mac[3]);
        return (number%1000000).ToString("D6");
    }
    internal static bool AcceptFinish(Destination d,string transcript,string reply){
        if(reply.Length>210)return false;
        var fields=reply.Split('|');
        if(fields.Length==2 && fields[0]=="OK")
            return fields[1]==B(Receiver.Mac(d.Key,"OK|"+transcript));
        if(fields.Length!=3 || fields[0]!="OKN" ||
            fields[2]!=B(Receiver.Mac(d.Key,"OKN|"+transcript+"|"+fields[1])))return false;
        var peer=DeviceNames.Decode(fields[1],true);
        if(peer==null)return false;
        d.Name=peer;
        d.VerifiedName=true;
        return true;
    }
    public string Connect(Destination d,string mode){
        string prefix=d.Link+"|"+B(Receiver.RandomBytes(16))+"|"+mode+"|"+DeviceNames.Capability+encodedName;
        string hello="H|"+prefix;
        hello+="|"+B(Receiver.Mac(d.Key,hello));
        IPAddress direct=mode=="pair"?IPAddress.Parse(d.Host):null;
        IPAddress hint=null;
        if(direct==null)try{hint=DirectPeer(d.Host);}catch(IOException){}
        string connected=null;
        Query(hello,direct,d.Id,hint,(source,reply)=>{
            if(!reply.StartsWith("C|"+prefix+"|",StringComparison.Ordinal))return false;
            var f=reply.Split('|');
            if(f.Length!=7)return false;
            string body=reply.Substring(0,reply.LastIndexOf('|'));
            if(f[6]!=B(Receiver.Mac(d.Key,body)))return false;
            string transcript=body.Substring(2);
            string finish="F|"+d.Link+"|"+f[2]+"|"+f[5]+"|"+mode;
            finish+="|"+B(Receiver.Mac(d.Key,finish));
            Exchange(source.Address,finish,"OK",answer=>AcceptFinish(d,transcript,answer));
            d.Host=source.Address.ToString();
            connected=transcript;
            return true;
        });
        if(connected==null)throw new IOException("Приёмник недоступен или доступ отозван.");
        return connected;
    }
}
