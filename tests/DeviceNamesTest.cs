using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

// No network activity. Run with a dedicated temporary directory and the
// mock Windows APIs in MediaPlayerBridgeTest.cs (see test_connection.py).
static class DeviceNamesTest {
    static void Check(bool success,string item){
        if(!success)throw new Exception(item);
    }

    static void Live(string folder,Destinations store,Destination target){
        var fixtureKey=Enumerable.Range(0,32).Select(x=>(byte)x).ToArray();
        var sourcePacket=Convert.FromBase64String("QUROMQAAAAEAAQIDBAUGBwgJCgsMDQ4PKpueC7Jy0H/q+5Qbf4ksmX7UapxpfdMvHgOeAhd9zgjjROr6kEgRijDSQWr7M+jK");
        var receiverPacket=Convert.FromBase64String("QUROMgAAAAEAAQIDBAUGBwgJCgsMDQ4PKpueC7Jy0H/q+5Qbf4ksmX7UapxpfdMvHgOeAhd9zgh3nfDpZO1gVGFMPh4QBSec");
        Check(new LiveDeviceNames(fixtureKey,"media-test",false,"PC").ReadName(sourcePacket)=="Phone | 🎧","ADN1 fixture");
        Check(new LiveDeviceNames(fixtureKey,"media-test",true,"PC").ReadName(receiverPacket)=="Phone | 🎧","ADN2 fixture");
        const string transcript="play-session";
        const string first="Дом | Receiver",latest="Машина 🚗";
        var sender=new LiveDeviceNames(target.Key,transcript,true,"PC");
        var receiver=new LiveDeviceNames(target.Key,transcript,false,first);
        Check(sender.TakePacket("PC",0)==null,"no idle announcement");
        var stale=sender.TakePacket("old",10);
        var current=sender.TakePacket("new",20);
        Check(Encoding.ASCII.GetString(current,0,4)=="ADN1","sender header");
        Check(sender.TakePacket("new",369)==null,"supersedes old retry");
        Check(sender.TakePacket("new",370)==current && sender.TakePacket("new",1020)==current &&
              sender.TakePacket("new",3020)==current && sender.TakePacket("new",10000)==null,"bounded retries");
        var bad=(byte[])current.Clone();bad[24]^=1;
        Check(receiver.ReadName(bad)==null && sender.ReadName(current)==null,"invalid update");
        Check(new LiveDeviceNames(target.Key,"next",false,first).ReadName(current)==null,"wrong session");
        Check(receiver.ReadName(current)=="new" && receiver.ReadName(stale)==null &&
              receiver.ReadName(current)==null,"latest name wins");
        var rename=receiver.TakePacket(latest,0);
        Check(Encoding.ASCII.GetString(rename,0,4)=="ADN2" && sender.ReadName(rename)==latest,"receiver update");

        store.SetAccess(target,false,false);
        int writes=0;
        using(var local=new Receiver(Path.Combine(folder,"pc.dat"),0)){
            local.SetLocalName("Computer");
            // The public name was changed while waiting for the handshake to finish.
            using(var control=new PcPlayer(target,transcript,local,"PC",()=>{
                store.SaveAddress();
                Interlocked.Increment(ref writes);
            })){
                var remote=new LiveDeviceNames(target.Key,transcript,false,first);
                control.Receive(rename);
                control.Receive(rename);
                byte[] outbound=null;
                Check(SpinWait.SpinUntil(()=>(outbound=control.TakePacket())!=null,2000) &&
                      remote.ReadName(outbound)=="Computer","public name during connect");
                Check(SpinWait.SpinUntil(()=>Volatile.Read(ref writes)==1,2000),"name update while sharing disabled");
            }
        }
        var restored=new Destinations(folder).Items[0];
        Check(writes==1 && restored.Name==latest && restored.Label=="Local","saved once behind alias");
        store.SetAlias(target,null);
        Check(target.Label==latest,"reset reveals current name");
        Console.WriteLine("PASS: live PC sender, retry bounds, reordering, local alias and persistence without music access");
    }

    static void Main(string[] args){
        string folder=args[0];
        var saved=new Destinations(folder);
        var d=new Destination {Id=Guid.NewGuid().ToString("N"),Link=Guid.NewGuid().ToString("N"),
            Key=Receiver.RandomBytes(32),Name="Original",Host="192.0.2.1",GainDb=12};
        saved.Add(d);
        saved.SaveGain(d);
        saved.SetAccess(d,true,true);
        saved.SetAlias(d," Карманный 🎧 ");
        const string transcript="test-session";
        const string peer="Дом | Receiver";
        string name=Receiver.B64(Encoding.UTF8.GetBytes(peer));
        string tag=Receiver.B64(Receiver.Mac(d.Key,"OKN|"+transcript+"|"+name));
        string reply="OKN|"+name+"|"+tag;
        Check(PcLink.AcceptFinish(d,transcript,"OK|"+Receiver.B64(Receiver.Mac(d.Key,"OK|"+transcript))),"legacy");
        Check(!PcLink.AcceptFinish(d,"different",reply),"wrong session");
        Check(!PcLink.AcceptFinish(d,transcript,"OKN|SGk=|"+tag),"changed name");
        Check(d.Name=="Original" && !d.VerifiedName,"no rename on legacy or invalid response");
        Check(PcLink.AcceptFinish(d,transcript,reply) && d.VerifiedName && d.Name==peer,"verified receiver");
        saved.SaveAddress();
        saved=new Destinations(folder);
        var restored=saved.Items[0];
        saved.ReadAccess(restored);
        Check(restored.AllowControls && saved.ReadGain(restored)==12,"retained permissions and gain");
        Check(restored.Label=="Карманный 🎧" && restored.Name==peer,"alias takes priority");
        saved.SetAlias(restored,null);
        Check(new Destinations(folder).Items[0].Label==peer,"reset uses latest name");
        saved.SetAlias(restored,"Local");
        Live(folder,saved,restored);
        saved.SetAlias(restored,"Local");
        saved.Forget(restored);
        Check(!File.Exists(DeviceNames.AliasPath(Path.Combine(folder,"destinations.dat"),d.Id,false)),"alias removed");
        Check(!DeviceNames.Valid("x\u202ey") && !DeviceNames.Valid("a\nb") && !DeviceNames.Valid(" "),"unsafe label");
        Check(DeviceNames.Valid(new string('x',31)+"🎧") && !DeviceNames.Valid(new string('x',32)+"🎧"),"code points");
        Check(DeviceNames.Valid(new string('Я',60),true) && !DeviceNames.Valid(new string('Я',61),true),"legacy bytes");
        Console.WriteLine("PASS: verified receiver name, persisted alias, reset, permissions, gain and name limits");
    }
}
