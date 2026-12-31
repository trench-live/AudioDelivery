using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// DNS-SD provides local addresses only. The receiver's name and identity still
// come from NEAR, and only the paired receiver can complete a stream handshake.
static class Bonjour {
    internal const string Service="_audiodelivery._udp.local";
    internal static string Instance(string id){return "AD-"+id+"."+Service;}

    internal sealed class Lan {
        internal int Index;
        internal IPAddress Local;
        internal uint Mask;
        internal static uint Number(IPAddress ip){return BitConverter.ToUInt32(ip.GetAddressBytes(),0);}
        internal bool Peer(IPAddress ip){
            if(ip.AddressFamily!=AddressFamily.InterNetwork || !Private(ip))return false;
            uint value=Number(ip),self=Number(Local);
            return (value&Mask)==(self&Mask) && value!=self && value!=(self&Mask) && value!=(self|~Mask);
        }
        static bool Private(IPAddress ip){
            var b=ip.GetAddressBytes();
            return b[0]==10 || (b[0]==172 && b[1]>=16 && b[1]<=31) ||
                   (b[0]==192 && b[1]==168) || (b[0]==169 && b[1]==254);
        }
        internal static List<Lan> Active(){
            var result=new List<Lan>();
            try{
                foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
                    if(nic.OperationalStatus!=OperationalStatus.Up || !nic.SupportsMulticast ||
                       nic.NetworkInterfaceType==NetworkInterfaceType.Loopback ||
                       nic.NetworkInterfaceType==NetworkInterfaceType.Tunnel ||
                       nic.NetworkInterfaceType==NetworkInterfaceType.Ppp)continue;
                    try{
                        var properties=nic.GetIPProperties();
                        foreach(var a in properties.UnicastAddresses){
                            if(a.Address.AddressFamily!=AddressFamily.InterNetwork || a.IPv4Mask==null ||
                               !Private(a.Address) || Number(a.IPv4Mask)==0)continue;
                            result.Add(new Lan {Index=properties.GetIPv4Properties().Index,
                                Local=a.Address,Mask=Number(a.IPv4Mask)});
                            break;
                        }
                    }catch(NetworkInformationException){}
                }
            }catch(NetworkInformationException){}
            return result;
        }
    }

    // Let Windows own port 5353, handle probes, and send goodbye records.
    // This does not require Bonjour for Windows or a second persistent socket.
    internal sealed class Publisher : IDisposable {
        readonly string id;
        readonly List<Registration> active=new List<Registration>();
        volatile bool changed=true;
        bool enabled;
        DateTime retry;
        internal Publisher(string receiverId){
            id=receiverId;
            try{NetworkChange.NetworkAddressChanged+=AddressChanged;}
            catch(NetworkInformationException){}
        }
        void AddressChanged(object sender,EventArgs e){changed=true;}
        internal void Refresh(bool ready){
            if(!ready){if(enabled)Stop();return;}
            if(!changed && enabled && (DateTime.UtcNow<retry || (active.Count>0 && !active.Exists(r=>r.Failed))))return;
            changed=false;
            enabled=true;
            retry=DateTime.UtcNow.AddSeconds(30);
            var lanes=Lan.Active();
            active.RemoveAll(r=>{
                if(!r.Failed && lanes.Exists(l=>l.Index==r.Lane.Index && l.Local.Equals(r.Lane.Local)))return false;
                r.Dispose();
                return true;
            });
            foreach(var lane in lanes){
                if(active.Exists(r=>r.Lane.Index==lane.Index))continue;
                var item=new Registration(lane);
                active.Add(item);
                item.Start(id);
            }
        }
        void Stop(){
            enabled=false;
            foreach(var r in active)r.Dispose();
            active.Clear();
        }
        public void Dispose(){
            try{NetworkChange.NetworkAddressChanged-=AddressChanged;}
            catch(NetworkInformationException){}
            Stop();
        }
    }

    // WinDNS callbacks are asynchronous. Keep the instance and its context
    // alive until deregistration finishes, even when toggled off during startup.
    sealed class Registration : IDisposable {
        const uint Pending=9506;
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate void Completion(uint status,IntPtr context,IntPtr instance);
        static readonly Completion Completed=OnCompleted;
        [StructLayout(LayoutKind.Sequential)]
        struct Request {
            public int Version,InterfaceIndex;
            public IntPtr Instance,Callback,Context,Credentials;
            public int Unicast;
        }
        [DllImport("dnsapi.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
        static extern IntPtr DnsServiceConstructInstance(string name,string host,ref uint ipv4,IntPtr ipv6,
            ushort port,ushort priority,ushort weight,uint count,
            [MarshalAs(UnmanagedType.LPArray,ArraySubType=UnmanagedType.LPWStr,SizeParamIndex=7)] string[] keys,
            [MarshalAs(UnmanagedType.LPArray,ArraySubType=UnmanagedType.LPWStr,SizeParamIndex=7)] string[] values);
        [DllImport("dnsapi.dll")] static extern void DnsServiceFreeInstance(IntPtr service);
        [DllImport("dnsapi.dll")] static extern uint DnsServiceRegister(ref Request request,IntPtr cancel);
        [DllImport("dnsapi.dll")] static extern uint DnsServiceDeRegister(ref Request request,IntPtr cancel);
        internal readonly Lan Lane;
        internal volatile bool Failed;
        bool stopped,registered;
        Request request;
        GCHandle handle;
        internal Registration(Lan lane){Lane=lane;}
        internal void Start(string id){
            try{
                uint address=Lan.Number(Lane.Local);
                // WinDNS can emit a zero-length TXT record if no properties are
                // provided. Apple's resolver can reject the entire response.
                var instance=DnsServiceConstructInstance(Instance(id),Dns.GetHostName()+".local",ref address,
                    IntPtr.Zero,Receiver.Port,0,0,1,new[]{"v"},new[]{"1"});
                if(instance==IntPtr.Zero){Failed=true;return;}
                handle=GCHandle.Alloc(this);
                request=new Request {Version=1,InterfaceIndex=Lane.Index,Instance=instance,
                    Callback=Marshal.GetFunctionPointerForDelegate(Completed),Context=GCHandle.ToIntPtr(handle)};
                if(DnsServiceRegister(ref request,IntPtr.Zero)!=Pending)Finish(true);
            }catch(EntryPointNotFoundException){Finish(true);}
            catch(DllNotFoundException){Finish(true);}
            catch(SocketException){Finish(true);}
        }
        static void OnCompleted(uint status,IntPtr context,IntPtr copy){
            var registration=(Registration)GCHandle.FromIntPtr(context).Target;
            if(copy!=IntPtr.Zero && copy!=registration.request.Instance)DnsServiceFreeInstance(copy);
            lock(registration){
                if(registration.registered || status!=0){registration.Finish(status!=0);return;}
                registration.registered=true;
                if(registration.stopped)ThreadPool.QueueUserWorkItem(_=>registration.Unregister());
            }
        }
        void Unregister(){
            if(DnsServiceDeRegister(ref request,IntPtr.Zero)!=Pending)Finish(false);
        }
        void Finish(bool failed){
            if(request.Instance!=IntPtr.Zero)DnsServiceFreeInstance(request.Instance);
            if(handle.IsAllocated)handle.Free();
            Failed=failed;
        }
        public void Dispose(){
            lock(this){
                if(stopped)return;
                stopped=true;
                if(!registered)return;
            }
            Unregister();
        }
    }

    // RFC 6762 section 5.1: one-shot queries use an ephemeral port. Bonjour
    // responds directly to it, independently of other mDNS clients on the PC.
    internal sealed class Browser : IDisposable {
        static readonly IPEndPoint Group=new IPEndPoint(IPAddress.Parse("224.0.0.251"),5353);
        readonly Dictionary<UdpClient,Lan> sockets=new Dictionary<UdpClient,Lan>();
        readonly byte[] query=Query();
        readonly string wanted;
        internal Browser(string id=null){
            wanted=id;
            foreach(var lane in Lan.Active()){
                UdpClient socket=null;
                try {
                    socket=new UdpClient(new IPEndPoint(lane.Local,0));
                    socket.Client.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastInterface,lane.Local.GetAddressBytes());
                    socket.Client.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastTimeToLive,255);
                    sockets.Add(socket,lane);
                }catch(SocketException){if(socket!=null)socket.Close();}
            }
        }
        internal static byte[] Query(){
            var header=new byte[12];
            var id=Receiver.RandomBytes(2);
            header[0]=id[0];header[1]=id[1];header[5]=1;
            var data=new List<byte>(header);
            foreach(string label in Service.Split('.')){
                data.Add((byte)label.Length);
                data.AddRange(Encoding.ASCII.GetBytes(label));
            }
            data.AddRange(new byte[]{0,0,12,0,1}); // PTR, IN
            return data.ToArray();
        }
        internal void Ask(){
            foreach(var socket in sockets.Keys)try{socket.Send(query,query.Length,Group);}catch(SocketException){}
        }
        internal void Drain(Action<IPAddress> offer){
            foreach(var entry in sockets){
                var socket=entry.Key;
                try{
                    for(int i=0;i<16 && socket.Available>0;i++){
                        var peer=new IPEndPoint(IPAddress.Any,0);
                        var packet=socket.Receive(ref peer);
                        if(peer.Port!=Group.Port || !entry.Value.Peer(peer.Address))continue;
                        if(Matches(query,packet,wanted))offer(peer.Address);
                    }
                }catch(SocketException){}
            }
        }
        public void Dispose(){foreach(var socket in sockets.Keys)socket.Close();sockets.Clear();}

        static int Word(byte[] b,int at){return b[at]*256+b[at+1];}
        // Only accept DNS names made of complete labels, with bounded backwards
        // compression references. A malformed record cannot escape its packet.
        static string Name(byte[] b,ref int pos){
            int offset=pos,end=-1;
            var text=new StringBuilder();
            for(int count=0;count<64 && offset<b.Length;count++){
                int n=b[offset++];
                if(n==0){pos=end<0?offset:end;return text.ToString();}
                if((n&192)==192 && offset<b.Length){
                    int pointer=(n&63)*256+b[offset];
                    if(pointer<12 || pointer>=offset-1)return null;
                    if(end<0)end=offset+1;
                    offset=pointer;
                    continue;
                }
                if(n>63 || offset+n>b.Length || text.Length+n>253)return null;
                if(text.Length>0)text.Append('.');
                for(int i=0;i<n;i++){
                    byte c=b[offset++];
                    if(c=='.' || c==0)return null;
                    text.Append((char)c);
                }
            }
            return null;
        }
        // Bonjour appends " (2)" and Android can append "-2" to avoid a name
        // collision. Both spellings preserve the receiver's persistent ID.
        static bool Expected(string name,string wanted){
            int dot=name.IndexOf('.');
            if(dot<35 || !name.StartsWith("AD-",StringComparison.OrdinalIgnoreCase) ||
               !name.Substring(dot+1).Equals(Service,StringComparison.OrdinalIgnoreCase))return false;
            if(dot>35){
                string suffix=name.Substring(35,dot-35);
                if(suffix.StartsWith(" (",StringComparison.Ordinal) && suffix.EndsWith(")",StringComparison.Ordinal))
                    suffix=suffix.Substring(2,suffix.Length-3);
                else if(suffix[0]=='-')suffix=suffix.Substring(1);
                else return false;
                if(suffix.Length==0)return false;
                foreach(char ch in suffix)if(ch<'0' || ch>'9')return false;
            }
            Guid id;
            return Guid.TryParseExact(name.Substring(3,32),"N",out id) && (wanted==null || id.ToString("N")==wanted);
        }
        internal static bool Matches(byte[] query,byte[] b,string wanted){
            if(b.Length<12 || b.Length>9000 || Word(b,0)!=Word(query,0) || (Word(b,2)&0xf80f)!=0x8000)return false;
            int pos=12,questions=Word(b,4),answers=Word(b,6);
            if(questions>8 || answers>64)return false;
            for(int i=0;i<questions;i++){
                if(Name(b,ref pos)==null || pos+4>b.Length)return false;
                pos+=4;
            }
            for(int i=0;i<answers;i++){
                string owner=Name(b,ref pos);
                if(owner==null || pos+10>b.Length)return false;
                int start=pos+10,end=start+Word(b,pos+8);
                if(end>b.Length)return false;
                if(Word(b,pos)==12 && (Word(b,pos+2)&32767)==1 && (Word(b,pos+4)|Word(b,pos+6))!=0 &&
                   owner.Equals(Service,StringComparison.OrdinalIgnoreCase)){
                    string name=Name(b,ref start);
                    if(name==null || start!=end)return false;
                    if(Expected(name,wanted))return true;
                }
                pos=end;
            }
            return false;
        }
    }
}
