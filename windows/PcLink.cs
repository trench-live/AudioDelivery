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
    public string Id,Name,Host,Link;
    public byte[] Key;
    public volatile int GainDb;
    public override string ToString(){return Name;}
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
            while(r.BaseStream.Position<r.BaseStream.Length)
                Items.Add(new Destination {Id=r.ReadString(),Name=r.ReadString(),Host=r.ReadString(),Link=r.ReadString(),Key=r.ReadBytes(32)});
    }
    public void Select(string id){Directory.CreateDirectory(Path.GetDirectoryName(selection));File.WriteAllText(selection,id);Selected=id;}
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
        Items.RemoveAll(x=>x.Id==d.Id);Items.Add(d);
        try{Save();}catch{Items.Clear();Items.AddRange(prior);throw;}
    }
    public void Forget(Destination d){
        Items.Remove(d);
        try{Save();}catch{Items.Add(d);throw;}
        d.GainDb=0;
        try{SaveGain(d);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
}
sealed class PcLink : IDisposable {
    readonly UdpClient udp;
    readonly Func<bool> cancelled;
    public PcLink(Func<bool> cancel=null){cancelled=cancel ?? (()=>false);udp=new UdpClient(AddressFamily.InterNetwork);udp.EnableBroadcast=true;udp.Client.ReceiveTimeout=500;}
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
    public Destination[] Discover(string self,string host=null) {
        var direct=host==null?null:DirectPeer(host);
        var targets=direct==null?Broadcasts():new[]{direct};
        var found=new Dictionary<string,Destination>();
        string nonce=B(Receiver.RandomBytes(16));
        for(int attempt=0;attempt<3;attempt++){
            foreach(var ip in targets)try{Send("NEAR|"+nonce,ip);}catch(SocketException){}
            var watch=Stopwatch.StartNew();
            while(watch.ElapsedMilliseconds<600){
                try{
                    IPEndPoint source;var f=Read(out source).Split('|');
                    if(direct!=null && !source.Address.Equals(direct))continue;
                    Guid id;
                    if(source.Port==Receiver.Port && f.Length==4 && f[0]=="PC" && f[1]==nonce && f[2]!=self &&
                            Guid.TryParseExact(f[2],"N",out id) && f[3].Length>0 && f[3].Length<=160){
                        found[f[2]]=new Destination {Id=f[2],Name=Decode(f[3]),Host=source.Address.ToString()};
                        if(direct!=null)return found.Values.ToArray();
                    }
                }catch(SocketException e){if(e.SocketErrorCode!=SocketError.TimedOut)throw;break;}
                catch(FormatException){}
            }
        }
        return found.Values.ToArray();
    }
    string Exchange(Destination d,string message,string prefix) {
        var ip=IPAddress.Parse(d.Host);
        for(int i=0;i<4;i++){
            Send(message,ip);var watch=Stopwatch.StartNew();
            while(watch.ElapsedMilliseconds<700){
                try{IPEndPoint src;var reply=Read(out src);if(src.Address.Equals(ip)&&src.Port==Receiver.Port&&reply.StartsWith(prefix,StringComparison.Ordinal))return reply;}
                catch(SocketException e){if(e.SocketErrorCode!=SocketError.TimedOut)throw;break;}
            }
        }
        throw new IOException("Приёмник не ответил.");
    }
    public string BeginPair(Destination d){
        d.Key=Receiver.RandomBytes(32);
        string commitment;
        using(var h=SHA256.Create())commitment=B(h.ComputeHash(d.Key));
        string name=B(Encoding.UTF8.GetBytes(Environment.MachineName));
        string offer=Exchange(d,"JOIN|"+d.Id+"|"+commitment+"|"+name,"KEY|"+d.Id+"|");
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
        string ack=Exchange(d,"OPEN|"+d.Link+"|"+B(encrypted),"WAIT|");
        if(ack!="WAIT|"+B(Receiver.Mac(d.Key,"wait|"+offer)))throw new IOException("Проверка приёмника не прошла.");
        var mac=Receiver.Mac(d.Key,"compare|"+offer);
        uint number=(uint)(mac[0]<<24|mac[1]<<16|mac[2]<<8|mac[3]);
        return (number%1000000).ToString("D6");
    }
    public string Connect(Destination d,string mode){
        string prefix=d.Link+"|"+B(Receiver.RandomBytes(16))+"|"+mode+"|"+B(Encoding.UTF8.GetBytes(Environment.MachineName));
        string hello="H|"+prefix;
        hello+="|"+B(Receiver.Mac(d.Key,hello));
        var targets=mode=="pair"?new List<IPAddress>():Broadcasts().ToList();
        IPAddress hint;if(IPAddress.TryParse(d.Host,out hint))targets.Insert(0,hint);
        for(int attempt=0;attempt<3;attempt++){
            foreach(var ip in targets)try{Send(hello,ip);}catch(SocketException){}
            var watch=Stopwatch.StartNew();
            while(watch.ElapsedMilliseconds<700){
                IPEndPoint source;string reply;
                try{reply=Read(out source);}catch(SocketException e){if(e.SocketErrorCode!=SocketError.TimedOut)throw;break;}
                if(source.Port!=Receiver.Port || (mode=="pair" && !source.Address.Equals(hint)) ||
                        !reply.StartsWith("C|"+prefix+"|",StringComparison.Ordinal))continue;
                var f=reply.Split('|');
                if(f.Length!=7)continue;
                string body=reply.Substring(0,reply.LastIndexOf('|'));
                if(f[6]!=B(Receiver.Mac(d.Key,body)))continue;
                d.Host=source.Address.ToString();
                string transcript=body.Substring(2);
                string finish="F|"+d.Link+"|"+f[2]+"|"+f[5]+"|"+mode;
                finish+="|"+B(Receiver.Mac(d.Key,finish));
                string expected="OK|"+B(Receiver.Mac(d.Key,"OK|"+transcript));
                if(Exchange(d,finish,expected)==expected)return transcript;
            }
        }
        throw new IOException("Приёмник недоступен или доступ отозван.");
    }
}
