package local.audiodelivery;

import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.SecureRandom;
import java.util.Base64;
import javax.crypto.Cipher;
import javax.crypto.Mac;
import javax.crypto.SecretKey;
import javax.crypto.spec.IvParameterSpec;
import javax.crypto.spec.SecretKeySpec;

/**
 * An optional channel bound to one authenticated audio session. Audio packets,
 * acknowledgements and recovery never share counters or cipher state with it.
 */
final class PlayerChannel {
    static final int MEDIA=0x41444d35, COMMAND=0x41444335;
    static final int SOURCE_NAME=0x41444e31, RECEIVER_NAME=0x41444e32; // ADN1, ADN2
    static final int PLAYING=1, PLAY=2, PAUSE=4, PREVIOUS=8, NEXT=16, SEEK=32;
    static final int FRESH_MS=6000;
    private static final SecureRandom rng=new SecureRandom();
    private final SecretKeySpec encryption, signing;
    private final int outgoing;
    private int sent, accepted;

    PlayerChannel(SecretKey key,String transcript,boolean sender) throws GeneralSecurityException {
        this(key,transcript,sender?MEDIA:COMMAND);
    }

    private PlayerChannel(SecretKey key,String transcript,int outgoing) throws GeneralSecurityException {
        Mac mac=Mac.getInstance("HmacSHA256");
        mac.init(key);
        encryption=new SecretKeySpec(mac.doFinal(("media-enc|"+transcript).getBytes(StandardCharsets.UTF_8)),"AES");
        signing=new SecretKeySpec(mac.doFinal(("media-mac|"+transcript).getBytes(StandardCharsets.UTF_8)),"HmacSHA256");
        this.outgoing=outgoing;
    }

    // Independent keys and counters keep updates from displacing media commands.
    // One writer polls on each service's existing maintenance loop, even in Basic.
    static final class Names {
        private static final int[] DELAYS={350,650,2000};
        private final PlayerChannel channel;
        private final int incoming;
        private String advertised;
        private byte[] pending;
        private int retry;
        private long due;

        Names(SecretKey key,String transcript,boolean sender,String handshakeName) throws GeneralSecurityException {
            channel=new PlayerChannel(key,"names-v1|"+transcript,sender?SOURCE_NAME:RECEIVER_NAME);
            incoming=sender?RECEIVER_NAME:SOURCE_NAME;
            advertised=handshakeName;
        }

        byte[] poll(String own,long now) throws GeneralSecurityException {
            if(!own.equals(advertised)){
                pending=channel.seal(encode(own));
                advertised=own;
                retry=0;
            }else if(pending==null || now<due)return null;
            // Repeat identical bytes. A delivered update is accepted only once.
            byte[] packet=pending;
            if(retry==DELAYS.length)pending=null;
            else due=now+DELAYS[retry++];
            return packet;
        }

        String receiveEncoded(byte[] data,int length){
            try{
                String[] fields=channel.open(data,length,incoming);
                return fields!=null && fields.length==1?fields[0]:null;
            }catch(GeneralSecurityException invalid){return null;}
        }
    }

    private byte[] seal(String plain) throws GeneralSecurityException {
        if(sent==Integer.MAX_VALUE)throw new GeneralSecurityException("Player counter exhausted");
        byte[] iv=new byte[16];rng.nextBytes(iv);
        Cipher cipher=Cipher.getInstance("AES/CBC/PKCS5Padding");
        cipher.init(Cipher.ENCRYPT_MODE,encryption,new IvParameterSpec(iv));
        byte[] data=cipher.doFinal(plain.getBytes(StandardCharsets.US_ASCII));
        ByteBuffer packet=ByteBuffer.allocate(40+data.length);
        if(packet.capacity()>952)throw new GeneralSecurityException("Player message too large");
        packet.putInt(outgoing).putInt(++sent).put(iv).put(data);
        Mac tag=Mac.getInstance("HmacSHA256");tag.init(signing);
        tag.update(packet.array(),0,packet.position());
        packet.put(tag.doFinal(),0,16);
        return packet.array();
    }

    static boolean matches(byte[] b,int length,int magic) {
        return length>=56 && length<=952 && length<=b.length && (length-40)%16==0 &&
            ByteBuffer.wrap(b).getInt()==magic;
    }

    private String[] open(byte[] b,int length,int magic) throws GeneralSecurityException {
        if(magic==outgoing || !matches(b,length,magic))return null;
        int n=ByteBuffer.wrap(b).getInt(4);
        if(n<=accepted)return null;
        Mac tag=Mac.getInstance("HmacSHA256");tag.init(signing);
        tag.update(b,0,length-16);
        byte[] expected=tag.doFinal();
        int diff=0;
        for(int i=0;i<16;i++)diff|=expected[i]^b[length-16+i];
        if(diff!=0)return null;
        Cipher cipher=Cipher.getInstance("AES/CBC/PKCS5Padding");
        cipher.init(Cipher.DECRYPT_MODE,encryption,new IvParameterSpec(b,8,16));
        byte[] plain=cipher.doFinal(b,24,length-40);
        accepted=n;
        return new String(plain,StandardCharsets.US_ASCII).split("\\|",-1);
    }

    static final class Track {
        static final Track NONE=new Track(0,0,0,0,"","","",0);
        final int id,flags,position,duration;
        final String title,artist,app;
        final long sampled;
        Track(int id,int flags,int position,int duration,String title,String artist,String app,long sampled){
            this.id=id;this.flags=flags;this.duration=duration;
            this.position=duration>0?Math.min(position,duration):position;
            this.title=clean(title,320);this.artist=clean(artist,180);this.app=clean(app,96);
            this.sampled=sampled;
        }
        boolean fresh(long now){return id!=0 && now-sampled>=0 && now-sampled<FRESH_MS;}
        boolean has(int bit){return (flags&bit)!=0;}
        int at(long now){
            if(!has(PLAYING) || duration<=0)return position;
            return (int)Math.min(duration,position+Math.max(0,now-sampled));
        }
        boolean allows(Command cmd){
            if(cmd.id!=id || id<=0)return false;
            switch(cmd.action){
                case 'P':return has(PLAY) && cmd.value==0;
                case 'A':return has(PAUSE) && cmd.value==0;
                case 'B':return has(PREVIOUS) && cmd.value==0;
                case 'N':return has(NEXT) && cmd.value==0;
                case 'S':return has(SEEK) && duration>0 && cmd.value>=0 && cmd.value<=duration;
                default:return false;
            }
        }
        boolean sameContent(Track other){
            return duration==other.duration && title.equals(other.title) &&
                artist.equals(other.artist) && app.equals(other.app);
        }
    }

    static final class Command {
        final int id,value;
        final char action;
        Command(int id,char action,int value){this.id=id;this.action=action;this.value=value;}
    }

    byte[] metadata(Track track) throws GeneralSecurityException {
        if(outgoing!=MEDIA)throw new IllegalStateException();
        return seal(track.id+"|"+track.flags+"|"+track.position+"|"+track.duration+"|"+
            encode(track.title)+"|"+encode(track.artist)+"|"+encode(track.app));
    }

    byte[] command(Command cmd) throws GeneralSecurityException {
        if(outgoing!=COMMAND)throw new IllegalStateException();
        return seal(cmd.id+"|"+cmd.action+"|"+cmd.value);
    }

    Track receiveTrack(byte[] b,int length,long now){
        try {
            String[] f=open(b,length,MEDIA);
            if(f==null || f.length!=7)return null;
            int id=number(f[0]),flags=number(f[1]),position=number(f[2]),duration=number(f[3]);
            if(flags>63)return null;
            if(id==0)return flags==0 && position==0 && duration==0 && f[4].isEmpty() &&
                f[5].isEmpty() && f[6].isEmpty()?Track.NONE:null;
            return new Track(id,flags,position,duration,decode(f[4],320),decode(f[5],180),decode(f[6],96),now);
        }catch(GeneralSecurityException|IllegalArgumentException ex){return null;}
    }
    Command receiveCommand(byte[] b,int length){
        try{
            String[] f=open(b,length,COMMAND);
            if(f==null || f.length!=3 || f[1].length()!=1 || "PABNS".indexOf(f[1])<0)return null;
            int id=number(f[0]),value=number(f[2]);
            char action=f[1].charAt(0);
            return id==0 || (action!='S' && value!=0)?null:new Command(id,action,value);
        }catch(GeneralSecurityException|IllegalArgumentException ex){return null;}
    }

    private static int number(String value){
        if(value.length()>10 || value.isEmpty())throw new IllegalArgumentException();
        for(int i=0;i<value.length();i++)if(value.charAt(i)<'0'||value.charAt(i)>'9')throw new IllegalArgumentException();
        return Integer.parseInt(value);
    }
    private static String encode(String text){
        return Base64.getEncoder().encodeToString(text.getBytes(StandardCharsets.UTF_8));
    }
    private static String decode(String encoded,int max){
        byte[] bytes=Base64.getDecoder().decode(encoded);
        if(bytes.length>max)throw new IllegalArgumentException();
        String text=new String(bytes,StandardCharsets.UTF_8);
        if(!encode(text).equals(encoded))throw new IllegalArgumentException();
        return text;
    }
    // Preserve whole Unicode scalars, never transmit file paths or URLs.
    static String clean(String raw,int maxBytes){
        if(raw==null)return "";
        String s=raw.trim();
        if(s.startsWith("/") || s.startsWith("\\") || s.contains("://") ||
                (s.length()>2 && s.charAt(1)==':' && (s.charAt(2)=='\\' || s.charAt(2)=='/'))){
            return "";
        }
        StringBuilder text=new StringBuilder();int bytes=0;
        for(int i=0;i<s.length();){
            int c=s.codePointAt(i);i+=Character.charCount(c);
            if(Character.isISOControl(c) || c==0x2028 || c==0x2029)c=' ';
            if((c>=0x202a && c<=0x202e) || (c>=0x2066 && c<=0x2069) || (c>=0xd800 && c<=0xdfff))continue;
            bytes+=c<128?1:c<2048?2:c<65536?3:4;
            if(bytes>maxBytes)break;
            text.appendCodePoint(c);
        }
        return text.toString().trim();
    }
}
