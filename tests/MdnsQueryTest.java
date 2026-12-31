package local.audiodelivery;

import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.util.Arrays;
import java.util.Locale;

/** Synthetic DNS-SD packets only. Runs on the JVM without Android or Wi-Fi. */
public final class MdnsQueryTest {
    private static final String ID="00112233445566778899aabbccddeeff";
    private static final String LABEL="AD-"+ID;
    private static final byte[] QUERY=MdnsQuery.query();
    private static void check(boolean ok,String name){if(!ok)throw new AssertionError(name);}

    private static byte[] answer(String label,boolean compressed,int ttl){
        ByteBuffer b=ByteBuffer.allocate(512);
        b.put(QUERY).put(2,(byte)0x84).put(7,(byte)1);
        b.putShort((short)0xc00c).putShort((short)12).putShort((short)1).putInt(ttl);
        int size=b.position();
        b.putShort((short)0).put((byte)label.length()).put(label.getBytes(StandardCharsets.US_ASCII));
        if(compressed)b.putShort((short)0xc00c);
        else b.put(QUERY,12,QUERY.length-16);
        b.putShort(size,(short)(b.position()-size-2));
        return Arrays.copyOf(b.array(),b.position());
    }

    private static boolean matches(byte[] b,String wanted){return MdnsQuery.matches(QUERY,b,b.length,wanted);}

    public static void main(String[] args){
        check(new String(QUERY,12,QUERY.length-16,StandardCharsets.US_ASCII)
                .equals("\016_audiodelivery\004_udp\005local\0"),"service name");
        check(QUERY[5]==1 && QUERY[QUERY.length-3]==12 && QUERY[QUERY.length-1]==1,"PTR query");
        byte[] response=answer(LABEL,true,10);
        check(matches(response,null) && matches(response,ID),"browse and reconnect");
        check(!matches(response,"00000000000000000000000000000000"),"different receiver");
        check(!matches(answer(LABEL,true,0),null),"goodbye");
        for(String suffix:new String[]{"","-2"," (3)"}){
            String name=LABEL.toUpperCase(Locale.ROOT)+suffix;
            check(MdnsQuery.acceptsName(name,ID) && matches(answer(name,false,10),ID),"renamed");
        }
        for(String name:new String[]{"other",LABEL+"blah",LABEL+"-",LABEL+" ()",LABEL+".other"}){
            check(!MdnsQuery.acceptsName(name,null) && !matches(answer(name,true,10),null),"foreign service");
        }
        for(int n=0;n<response.length;n++)
            check(!MdnsQuery.matches(QUERY,response,n,ID),"truncated datagram, even in a reused buffer");
        check(!MdnsQuery.matches(QUERY,response,response.length+1,ID),"invalid length");
        byte[] bad=response.clone();
        bad[0]^=1;
        check(!matches(bad,null),"different query");
        bad=response.clone();
        bad[QUERY.length+1]=(byte)QUERY.length;
        check(!matches(bad,null),"self pointer");
        bad=response.clone();
        bad[bad.length-1]=(byte)255;
        check(!matches(bad,null),"forward pointer");
        bad=response.clone();
        bad[QUERY.length+11]++;
        check(!matches(bad,null),"oversized PTR");
        System.out.println("PASS: Android DNS-SD query, names, compressed replies and datagram bounds");
    }
}
