package local.audiodelivery;

import javax.crypto.SecretKey;
import javax.crypto.spec.SecretKeySpec;
import java.util.Base64;
import java.util.Collections;
import local.audiodelivery.PlayerChannel.Names;

/** Uses only static protocol helpers. Never accesses a live account, phone or keystore. */
public final class DeviceNamesTest {
    private static void check(boolean value){if(!value)throw new AssertionError();}
    private static String times(String unit,int count){return String.join("",Collections.nCopies(count,unit));}
    private static String read(Names peer,byte[] packet){
        return DeviceNames.decode(peer.receiveEncoded(packet,packet.length));
    }
    private static void liveUpdates()throws Exception {
        byte[] raw=new byte[32];for(int i=0;i<32;i++)raw[i]=(byte)i;
        SecretKey key=new SecretKeySpec(raw,"HmacSHA256");
        Names source=new Names(key,"media-test",true,"Android");
        Names receiver=new Names(key,"media-test",false,"iPhone");
        byte[] first=Base64.getDecoder().decode("QUROMQAAAAEAAQIDBAUGBwgJCgsMDQ4PKpueC7Jy0H/q+5Qbf4ksmX7UapxpfdMvHgOeAhd9zgjjROr6kEgRijDSQWr7M+jK");
        byte[] second=Base64.getDecoder().decode("QUROMgAAAAEAAQIDBAUGBwgJCgsMDQ4PKpueC7Jy0H/q+5Qbf4ksmX7UapxpfdMvHgOeAhd9zgh3nfDpZO1gVGFMPh4QBSec");
        check(read(source,first)==null && read(receiver,second)==null);
        check(read(new Names(key,"other session",false,"Other"),first)==null);
        byte[] damaged=first.clone();damaged[24]^=1;
        check(read(receiver,damaged)==null);
        check("Phone | 🎧".equals(read(receiver,first)));
        check("Phone | 🎧".equals(read(source,second)));
        check(read(receiver,first)==null && read(source,second)==null);

        source=new Names(key,"live",true,"Android");
        receiver=new Names(key,"live",false,"iPhone");
        check(source.poll("Android",0)==null && receiver.poll("iPhone",0)==null);
        String renamed="В машине | 🎶";
        byte[] sent=source.poll(renamed,1);
        check(PlayerChannel.matches(sent,sent.length,PlayerChannel.SOURCE_NAME));
        check(source.poll(renamed,350)==null);
        check(sent==source.poll(renamed,351) && renamed.equals(read(receiver,sent)));
        check(sent==source.poll(renamed,1001) && read(receiver,sent)==null);
        check(sent==source.poll(renamed,3001) && source.poll(renamed,60000)==null);
        byte[] delayed=source.poll("Другое",60001);
        byte[] reset=source.poll("Android",60002);
        check("Android".equals(read(receiver,reset)) && read(receiver,delayed)==null);
        check(reset==source.poll("Android",60702));
        byte[] reverse=receiver.poll("Машина",1);
        check(PlayerChannel.matches(reverse,reverse.length,PlayerChannel.RECEIVER_NAME));
        check("Машина".equals(read(source,reverse)));
        check(read(receiver,reverse)==null);
    }
    public static void main(String[] args)throws Exception {
        String name="Радио | авто 🎶";
        check(name.equals(DeviceNames.edit(" "+name+" ")));
        check("".equals(DeviceNames.edit("   ")));
        check(DeviceNames.edit(times("я",32))!=null);
        check(DeviceNames.edit(times("я",33))==null);
        check(DeviceNames.edit(times("🎶",30))!=null);
        check(DeviceNames.edit(times("🎶",31))==null);
        check(DeviceNames.edit(times("🎶",16)+times("A",16))!=null);
        check(DeviceNames.model(times("🎶",31)).equals("Android"));
        check(DeviceNames.model("Phone 11").equals("Phone 11"));
        for(String invalid:new String[]{"a\n","\t","x\u061c","a\u202e","x\u2066","a\u2028","a\u2029","x\u0000"}){
            check(DeviceNames.edit(invalid)==null);
            check(DeviceNames.decode(DeviceNames.encode(invalid))==null);
        }
        check(DeviceNames.decode("/w==")==null);
        check(DeviceNames.decode("****")==null);
        check(DeviceNames.decode(DeviceNames.encode(name)).equals(name));
        SecretKey key=new SecretKeySpec(new byte[32],"HmacSHA256");
        String transcript="link|nonce|play|N1:"+DeviceNames.encode("Телефон")+"|nonce2";
        String legacy=DeviceNames.approval(key,transcript,name,false);
        check(legacy.equals("OK|"+SecureLink.B64.encodeToString(SecureLink.mac(key,"OK|"+transcript))));
        check(DeviceNames.verifiedName(key,transcript,legacy)==null);
        String reply=DeviceNames.approval(key,transcript,name,true);
        check(name.equals(DeviceNames.verifiedName(key,transcript,reply)));
        check(DeviceNames.verifiedName(key,transcript+"2",reply)==null);
        check(DeviceNames.verifiedName(key,transcript,reply.replace(DeviceNames.encode(name),"QQ=="))==null);
        check(DeviceNames.verifiedName(key,transcript,"OKN|xxx|!")==null);
        liveUpdates();
        System.out.println("PASS: Unicode names, legacy OK, authenticated OKN, live ADN1/ADN2, replay and bounded retries.");
    }
}
