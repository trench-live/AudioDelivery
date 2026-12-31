package local.audiodelivery;

import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.security.SecureRandom;
import java.util.regex.Pattern;

/** One-shot DNS-SD request from an ephemeral port, like the Windows browser.
 * A matching response supplies a candidate only. The normal protocol verifies it. */
final class MdnsQuery {
    static final int PORT=5353;
    private static final String SERVICE="_audiodelivery._udp.local";
    private static final Pattern INSTANCE=Pattern.compile("(?i)AD-[0-9a-f]{32}(?: \\([0-9]+\\)|-[0-9]+)?");
    private static final SecureRandom RANDOM=new SecureRandom();

    static boolean acceptsName(String instance,String wanted){
        return instance!=null && instance.length()<=63 && INSTANCE.matcher(instance).matches() &&
                (wanted==null || (wanted.length()==32 && instance.regionMatches(true,3,wanted,0,32)));
    }

    static byte[] query(){
        // Header, length-prefixed labels, root label, PTR, IN.
        ByteBuffer b=ByteBuffer.allocate(12+SERVICE.length()+2+4);
        b.putShort((short)RANDOM.nextInt()).putShort((short)0).putShort((short)1);
        b.position(12);
        for(String label:SERVICE.split("\\."))b.put((byte)label.length()).put(label.getBytes(StandardCharsets.US_ASCII));
        return b.put((byte)0).putShort((short)12).putShort((short)1).array();
    }

    private static int word(byte[] b,int at){return ((b[at]&255)<<8)|(b[at+1]&255);}

    static boolean matches(byte[] query,byte[] packet,int length,String wanted){
        if(query==null || query.length<12 || packet==null || length<12 || length>9000 || length>packet.length ||
                word(packet,0)!=word(query,0) || (word(packet,2)&0xf80f)!=0x8000)return false;
        int questions=word(packet,4),answers=word(packet,6);
        if(questions>8 || answers>64)return false;
        MdnsQuery reader=new MdnsQuery(packet,length);
        for(int i=0;i<questions;i++){
            if(reader.name()==null || reader.pos+4>length)return false;
            reader.pos+=4;
        }
        for(int i=0;i<answers;i++){
            String owner=reader.name();
            int at=reader.pos;
            if(owner==null || at+10>length)return false;
            int end=at+10+word(packet,at+8);
            if(end>length)return false;
            if(word(packet,at)==12 && (word(packet,at+2)&0x7fff)==1 &&
                    (word(packet,at+4)|word(packet,at+6))!=0 && SERVICE.equalsIgnoreCase(owner)){
                reader.pos=at+10;
                String name=reader.name();
                if(name==null || reader.pos!=end)return false;
                int dot=name.indexOf('.');
                if(dot>0 && SERVICE.equalsIgnoreCase(name.substring(dot+1)) &&
                        acceptsName(name.substring(0,dot),wanted))return true;
            }
            reader.pos=end;
        }
        return false;
    }

    private final byte[] data;
    private final int limit;
    private int pos=12;

    private MdnsQuery(byte[] packet,int length){data=packet;limit=length;}

    // The logical name can continue at a backwards compression pointer, but
    // the next field always starts immediately after the first such pointer.
    private String name(){
        int offset=pos,end=-1;
        StringBuilder text=new StringBuilder();
        for(int hops=0;hops<64 && offset<limit;hops++){
            int n=data[offset++]&255;
            if(n==0){pos=end<0?offset:end;return text.toString();}
            if((n&0xc0)==0xc0 && offset<limit){
                int pointer=((n&63)<<8)|(data[offset]&255);
                if(pointer<12 || pointer>=offset-1)return null;
                if(end<0)end=offset+1;
                offset=pointer;
                continue;
            }
            if(n>63 || offset+n>limit)return null;
            if(text.length()>0)text.append('.');
            if(text.length()+n>253)return null;
            for(int j=0;j<n;j++){
                int c=data[offset++]&255;
                if(c=='.' || c==0)return null;
                text.append((char)c);
            }
        }
        return null;
    }
}
