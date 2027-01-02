using System;
using System.Net;
using System.Linq;

// Compile with ReceiverHarness.cs, Receiver.cs, SecureReceiver.cs, DeviceNames.cs,
// AudioSession.cs, MediaChannel.cs, /r:System.Security.dll /main:MediaChannelTest.
static class MediaChannelTest {
    static void Check(bool success,string item){
        if(!success)throw new Exception(item);
    }
    static void Main(){
        var key=Enumerable.Range(0,32).Select(x=>(byte)x).ToArray();
        const string transcript="media-test";
        var sender=new MediaChannel(key,transcript,true);
        var receiver=new MediaChannel(key,transcript,false);
        var metadata=Convert.FromBase64String("QURNNQAAAAEAAQIDBAUGBwgJCgsMDQ4PvwRmprEjwUZducgsJtzQkaPSQjod/TeZ2tnQjaHtUqcYueJ43A5VL6QtHqDGheDLw5F+Z8+DLJZhhiDHM+wqTsIXJWSf5rhi+vbzZM3Yd74=");
        var command=Convert.FromBase64String("QURDNQAAAAEAAQIDBAUGBwgJCgsMDQ4PBGreEmvKBDI2XhmstCPX6/lk5iJ85RpHflxjli/ewLI=");
        var bad=(byte[])metadata.Clone();bad[9]^=1;
        Check(receiver.ReadState(bad,10)==null,"tag");
        var state=receiver.ReadState(metadata,100);
        Check(state!=null && state.Track==7 && state.Title=="Тест | 🎧" && state.App=="Player" &&
            state.Artist=="Artist" && state.PositionAt(1100)==13000 && state.PositionAt(999999)==180000,"fixture");
        Check(receiver.ReadState(metadata,200)==null,"metadata replay");
        Check(new MediaChannel(key,"other",false).ReadState(metadata,200)==null,"wrong session");
        int commands=0;
        Action<int,int,int> seek=(id,action,ms)=>{
            Check(id==7 && action==MediaState.Seek && ms==34000,"seek");
            commands++;
        };
        Check(sender.AcceptCommand(command,state,seek),"command fixture");
        Check(!sender.AcceptCommand(command,state,seek) && commands==1,"command replay");
        Check(receiver.Command(state,MediaState.Play,0)==null,"not allowed");
        Check(receiver.Command(state,MediaState.Seek,180001)==null,"seek bounds");
        Check(receiver.Command(state,MediaState.Next,400)==null,"extra parameter");
        Check(!sender.AcceptCommand(metadata,state,seek),"reflected message");
        sender=new MediaChannel(key,transcript,true);
        receiver=new MediaChannel(key,transcript,false);
        Check(receiver.ReadState(sender.Seal("9|4|0|0|!||"),0)==null,"invalid Base64");
        var russian=new string('Я',159);
        state=receiver.ReadState(sender.Seal(new MediaState(1,63,23,2000,russian+"🎵","Alan","Player").Encode()),0);
        Check(state.Track==1 && state.Title==russian,"UTF8 boundary");
        foreach(int bit in new[]{2,4,8,16,32}){
            var packet=receiver.Command(state,bit,0);
            Check(sender.AcceptCommand(packet,state,(id,action,ms)=>Check(id==1 && action==bit && ms==0,"action")),"roundtrip");
        }
        Check(!sender.AcceptCommand(receiver.Seal("2|A|0"),state,seek),"wrong track");
        Check(!sender.AcceptCommand(receiver.Seal("1|S|2001"),state,seek),"seek too far");
        Check(receiver.ReadState(sender.Seal("0|0|0|0|||"),0).Track==0,"clear");
        var source=new IPEndPoint(IPAddress.Loopback,5000);
        using(var session=new AudioSession(new Device{Key=key},transcript,0,100,source.Address)){
            Check(!session.Metadata(metadata,new IPEndPoint(IPAddress.Parse("127.0.0.2"),5000),0),"wrong address");
            Check(session.Metadata(metadata,source,100),"accepted");
            Check(!session.SendCommand(200,state,MediaState.Next,0,(p,ep)=>{}),"stale control");
            var live=session.Player(200);
            Check(session.SendCommand(200,live,MediaState.Next,0,(p,ep)=>Check(ep.Equals(source),"address")),"fresh control");
            Check(session.Player(6100)==null,"expired");
        }
        Console.WriteLine("PASS: media v1 cross-platform vectors, actions, freshness, consent flags, expiry and bounds.");
    }
}
