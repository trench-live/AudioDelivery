using System;
using System.Collections.Generic;
using System.Net;
using System.Text;

// Compile with the Windows sources using /main:BonjourTest. No live network,
// microphone, audio endpoint or real pairing data are used.
static class BonjourTest {
    const string Id="00112233445566778899aabbccddeeff";
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);}
    static byte[] Answer(byte[] question,string label,bool compressed,bool goodbye){
        var packet=new List<byte>(question);
        packet[2]=0x84;
        packet[7]=1;
        packet.AddRange(new byte[]{192,12,0,12,0,1,0,0,0,(byte)(goodbye?0:10),0,0});
        int length=packet.Count-1;
        packet.Add((byte)label.Length);
        packet.AddRange(Encoding.ASCII.GetBytes(label));
        if(compressed)packet.AddRange(new byte[]{192,12});
        else for(int i=12;i<question.Length-4;i++)packet.Add(question[i]);
        packet[length]=(byte)(packet.Count-length-1);
        return packet.ToArray();
    }
    public static void Main(){
        var request=Bonjour.Browser.Query();
        Check(Encoding.ASCII.GetString(request,12,request.Length-16)=="\u000e_audiodelivery\u0004_udp\u0005local\0","PTR query");
        Check(Bonjour.Instance(Id)=="AD-"+Id+"._audiodelivery._udp.local","instance");
        var answer=Answer(request,"AD-"+Id,true,false);
        Check(Bonjour.Browser.Matches(request,answer,null),"browse");
        Check(Bonjour.Browser.Matches(request,answer,Id),"reconnect");
        Check(!Bonjour.Browser.Matches(request,answer,new string('0',32)),"other receiver");
        Check(!Bonjour.Browser.Matches(request,Answer(request,"AD-"+Id,true,true),null),"goodbye");
        foreach(string suffix in new[]{"","-2"," (3)"})
            Check(Bonjour.Browser.Matches(request,Answer(request,"AD-"+Id+suffix,false,false),Id),"renamed");
        foreach(string label in new[]{"other","AD-"+Id+"blah","AD-"+Id+"-","AD-"+Id+" ()"})
            Check(!Bonjour.Browser.Matches(request,Answer(request,label,true,false),null),"foreign service");
        for(int n=0;n<answer.Length;n++){
            var part=new byte[n];Array.Copy(answer,part,n);
            Check(!Bonjour.Browser.Matches(request,part,Id),"partial answer");
        }
        answer[0]^=1;
        Check(!Bonjour.Browser.Matches(request,answer,Id),"different query");
        var lane=new Bonjour.Lan{Index=1,Local=IPAddress.Parse("172.20.10.2"),
            Mask=Bonjour.Lan.Number(IPAddress.Parse("255.255.255.240"))};
        Check(lane.Peer(IPAddress.Parse("172.20.10.1")),"iPhone hotspot");
        foreach(string ip in new[]{"172.20.10.2","172.20.10.0","172.20.10.15","172.20.10.16","127.0.0.1","::1"})
            Check(!lane.Peer(IPAddress.Parse(ip)),"not a LAN peer");
        Console.WriteLine("PASS: DNS-SD discovery, address changes, compressed replies and LAN scope");
    }
}
