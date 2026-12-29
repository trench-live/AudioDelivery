using System;
using System.Net;
using System.Security.Cryptography;
class FreshnessTest {
    static int assertion;
    static void Check(bool ok){assertion++;if(!ok)throw new Exception("Freshness regression at assertion "+assertion);}
    static byte[] Packet(Device d,int seq,long timestamp){
        var b=new byte[992];b[0]=65;b[1]=68;b[2]=50;b[3]=80;
        Buffer.BlockCopy(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(timestamp)),0,b,4,8);
        Buffer.BlockCopy(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(seq)),0,b,12,4);
        // Encryption of silence under CTR is the encrypted counter block.
        using(var aes=Aes.Create()){
            aes.Key=Receiver.Mac(d.Key,"enc|test");aes.Mode=CipherMode.ECB;aes.Padding=PaddingMode.None;
            using(var enc=aes.CreateEncryptor())for(int i=0;i<60;i++){
                byte[] counter=new byte[16];Buffer.BlockCopy(b,12,counter,0,4);counter[15]=(byte)i;
                enc.TransformBlock(counter,0,16,b,16+i*16);
            }
        }
        using(var mac=new HMACSHA256(Receiver.Mac(d.Key,"mac|test")))Buffer.BlockCopy(mac.ComputeHash(b,0,976),0,b,976,16);
        return b;
    }
    static void Main(){try{
        var d=new Device {Key=new byte[32]};
        using(var session=new AudioSession(d,"test",1000,0)){
            Check(session.Accept(Packet(d,0,100),1000));
            Check(session.Accept(Packet(d,1,105),1400)); // 395 ms later than the established baseline.
            Check(session.LastAudio==1000 && session.LastSeen==1400);
            Check(session.Accept(Packet(d,2,505),1405));Check(session.LastAudio==1405);
            Check(!session.Accept(Packet(d,2,505),1406));
            Check(session.Accept(Packet(d,3,510),1800));Check(session.LastAudio==1405);
            Check(session.Accept(Packet(d,63,810),2100));Check(session.LastAudio==2100);
            var forged=Packet(d,64,510);forged[4]^=1;Check(!session.Accept(forged,1410));
        }
        using(var output=new Output(0)){
            output.Volume=0;
            for(int i=0;i<1000;i++){output.Add(i,new byte[976]);output.Pump();Check(output.QueueMs<=240);}
            Check(output.Resets>0);
        }
        Console.WriteLine("PASS: stale packets skipped, fresh audio resumes, timestamps authenticated, queue bounded under burst");
        }catch(Exception e){Console.WriteLine(e.Message);Environment.ExitCode=1;}
    }
}
