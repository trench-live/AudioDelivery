package local.audiodelivery;

import android.content.Context;
import android.net.*;
import android.os.SystemClock;
import java.net.*;
import java.io.IOException;
import java.nio.*;
import java.nio.charset.StandardCharsets;
import java.security.*;
import java.util.*;
import javax.crypto.*;
import javax.crypto.spec.*;

final class SecureLink {
    static final int PORT=43781;
    static final java.util.Base64.Encoder B64=java.util.Base64.getEncoder();
    static byte[] decode(String s) { return java.util.Base64.getDecoder().decode(s); }
    static byte[] mac(SecretKey key,String s) throws GeneralSecurityException {
        Mac m=Mac.getInstance("HmacSHA256"); m.init(key); return m.doFinal(s.getBytes(StandardCharsets.UTF_8));
    }
    final PlayerChannel player;
    final PlayerChannel.Names names;
    final InetAddress peer;
    volatile String receiverName;
    final LanRoute route;
    private final Cipher ctr=Cipher.getInstance("AES/CTR/NoPadding");
    private final SecretKeySpec aes;
    private final Mac tag=Mac.getInstance("HmacSHA256");
    private final byte[] iv=new byte[16], digest=new byte[32];
    final byte[] packet=new byte[992];
    private int seq;
    private final PacketRepair.Encoder repair=new PacketRepair.Encoder();
    private boolean repairEnabled,interleaved;
    synchronized byte[] repairPacket()throws GeneralSecurityException{
        if(!repairEnabled)return null;
        boolean ready=interleaved?repair.interleave(history,seq-1):repair.add(packet,seq-1);
        if(!ready)return null;
        tag.update(repair.parity,0,PacketRepair.SIGNED_BYTES);tag.doFinal(digest,0);
        System.arraycopy(digest,0,repair.parity,PacketRepair.SIGNED_BYTES,16);
        return repair.parity;
    }
    // Keep the original encrypted datagrams so a repeat uses the same bytes and tag.
    private final byte[][] history=new byte[PacketRepair.HISTORY][];
    private final byte[] repeats=new byte[PacketRepair.HISTORY];
    synchronized byte[][] requestedAudio(byte[] request,int length)throws GeneralSecurityException{
        if(!repairEnabled || length!=25 || request[0]!=78)return null;
        tag.update(request,0,9);tag.doFinal(digest,0);
        int diff=0;
        for(int i=0;i<16;i++)diff|=digest[i]^request[9+i];
        if(diff!=0)return null;
        ByteBuffer fields=ByteBuffer.wrap(request);
        int first=fields.getInt(1),mask=fields.getInt(5);
        if(first<0 || first>=seq || Integer.bitCount(mask)>PacketRepair.REQUEST_LIMIT)return null;
        List<byte[]> result=new ArrayList<>();
        for(int bit=0;bit<32 && (long)first+bit<seq;bit++){
            if((mask&(1<<bit))==0)continue;
            int number=first+bit,index=number%history.length;
            byte[] data=history[index];
            if(data==null || ByteBuffer.wrap(data).getInt(12)!=number || repeats[index]>=PacketRepair.MAX_REPEATS)continue;
            repeats[index]++;
            result.add(data.clone());
        }
        return result.toArray(new byte[result.size()][]);
    }
    volatile long expires;
    SecureLink(SecretKey key,String transcript,InetAddress peer,LanRoute route) throws GeneralSecurityException {
        this(key,transcript,peer,route,null,null);
    }
    private SecureLink(SecretKey key,String transcript,InetAddress peer,LanRoute route,String receiverName,String ownName) throws GeneralSecurityException {
        this.peer=peer;this.route=route;this.receiverName=receiverName;
        player=new PlayerChannel(key,transcript,true);
        names=ownName==null?null:new PlayerChannel.Names(key,transcript,true,ownName);
        aes=new SecretKeySpec(mac(key,"enc|"+transcript),"AES");
        tag.init(new SecretKeySpec(mac(key,"mac|"+transcript),"HmacSHA256"));
        ByteBuffer.wrap(packet).putInt(0x41443250);
        expires=SystemClock.elapsedRealtime()+10000;
    }
    synchronized void seal(byte[] frame) throws GeneralSecurityException {
        if(seq==Integer.MAX_VALUE) throw new GeneralSecurityException("Сеанс исчерпан");
        iv[0]=(byte)(seq>>>24); iv[1]=(byte)(seq>>>16);
        iv[2]=(byte)(seq>>>8); iv[3]=(byte)seq;
        System.arraycopy(iv,0,packet,12,4); seq++;
        ByteBuffer.wrap(packet,4,8).putLong(SystemClock.elapsedRealtime());
        ctr.init(Cipher.ENCRYPT_MODE,aes,new IvParameterSpec(iv));
        ctr.doFinal(frame,16,960,packet,16);
        tag.update(packet,0,976); tag.doFinal(digest,0);
        System.arraycopy(digest,0,packet,976,16);
        if(repairEnabled){
            int index=(seq-1)%history.length;
            if(history[index]==null)history[index]=new byte[packet.length];
            System.arraycopy(packet,0,history[index],0,packet.length);
            repeats[index]=0;
        }
    }
    private int lastAck=-1, probe, lastProbe=-1;
    volatile boolean confirmed;
    volatile long audioConfirmed;
    volatile long lastResponse=SystemClock.elapsedRealtime();
    synchronized byte[] ping() throws GeneralSecurityException {
        byte[] b=new byte[21];b[0]=80;ByteBuffer.wrap(b,1,4).putInt(probe++);
        tag.update(b,0,5);tag.doFinal(digest,0);System.arraycopy(digest,0,b,5,16);return b;
    }
    synchronized void acceptAck(byte[] ack,int length) throws GeneralSecurityException {
        if(length==21 && (ack[0]==PacketRepair.LEGACY_CAPABILITY || ack[0]==PacketRepair.INTERLEAVED_CAPABILITY)){
            int challenge=ByteBuffer.wrap(ack,1,4).getInt();
            if(challenge<0 || challenge>=probe)return;
            tag.update(ack,0,5);tag.doFinal(digest,0);
            int mismatch=0;
            for(int i=0;i<16;i++)mismatch|=digest[i]^ack[5+i];
            if(mismatch==0){
                repairEnabled=true;
                if(ack[0]==PacketRepair.INTERLEAVED_CAPABILITY)interleaved=true;
            }
            return;
        }
        if(length!=21 || (ack[0]!=75 && ack[0]!=81)) return;
        int n=ByteBuffer.wrap(ack,1,4).getInt();
        boolean pong=ack[0]==81;
        if(n<0 || (pong?(n<=lastProbe || n>=probe):(n<=lastAck || n>=seq))) return;
        tag.update(ack,0,5); tag.doFinal(digest,0);
        int diff=0;
        for(int i=0;i<16;i++) diff|=digest[i]^ack[i+5];
        if(diff==0) { confirmed=true; if(pong)lastProbe=n;else {lastAck=n;audioConfirmed=SystemClock.elapsedRealtime();} lastResponse=SystemClock.elapsedRealtime();expires=lastResponse+10000; }
    }
    static void send(DatagramSocket s,String body,InetAddress ip) throws IOException {
        byte[] b=body.getBytes(StandardCharsets.US_ASCII);s.send(new DatagramPacket(b,b.length,ip,PORT));
    }
    static SecureLink connect(Context ctx,String link,String hints,SecretKey key,String mode) throws Exception {
        return connect(ctx,link,hints,key,mode,null);
    }
    static SecureLink connect(Context ctx,String link,String hints,SecretKey key,String mode,String receiverId) throws Exception {
        LanRoute route=new LanRoute(ctx.getSystemService(ConnectivityManager.class));
        byte[] nonce=new byte[16]; new SecureRandom().nextBytes(nonce);
        String ownName=Devices.ownName(ctx);
        String name=DeviceNames.VERSION+DeviceNames.encode(ownName);
        String prefix=link+"|"+B64.encodeToString(nonce)+"|"+mode+"|"+name;
        String hello="H|"+prefix;
        hello+="|"+B64.encodeToString(mac(key,hello));
        try(DatagramSocket s=route.open(receiverId!=null);
            Bonjour.Search search=receiverId==null?null:new Bonjour.Search(ctx,route,receiverId)) {
            s.setBroadcast(true);
            Set<InetAddress> hosts=route.targets(hints);
            byte[] b=new byte[search==null?600:9001]; long start=SystemClock.elapsedRealtime(),until=start+2400,resend=0; String finishMessage=null;
            String challenge=null,expected=null; InetAddress server=null;
            while(SystemClock.elapsedRealtime()<until) {
                if(SystemClock.elapsedRealtime()>=resend) {
                    if(finishMessage!=null)send(s,finishMessage,server);
                    else {
                        if(search!=null && SystemClock.elapsedRealtime()-start>=250)search.poll(s,hosts);
                        for(InetAddress ip:hosts)try{send(s,hello,ip);}catch(IOException ignored){}
                    }
                    resend=SystemClock.elapsedRealtime()+350;
                }
                s.setSoTimeout(250);
                DatagramPacket reply=new DatagramPacket(b,b.length);
                try{s.receive(reply);}catch(SocketTimeoutException timeout){continue;}
                if(server==null && search!=null && search.accept(reply)){
                    try{send(s,hello,reply.getAddress());}catch(IOException ignored){}
                    continue;
                }
                if(reply.getPort()!=PORT || reply.getLength()>600 || !route.contains(reply.getAddress())) continue;
                String msg=new String(b,0,reply.getLength(),StandardCharsets.US_ASCII);
                if(server!=null && reply.getAddress().equals(server)){
                    String verified=DeviceNames.verifiedName(key,challenge,msg);
                    if(verified!=null || msg.equals(expected))return new SecureLink(key,challenge,server,route,verified,
                        verified!=null && "play".equals(mode)?ownName:null);
                }
                if(!msg.startsWith("C|"+prefix+"|")) continue;
                String[] f=msg.split("\\|",-1);
                if(f.length!=7 || f[5].length()!=24) continue;
                String body=msg.substring(0,msg.lastIndexOf('|'));
                if(!B64.encodeToString(mac(key,body)).equals(f[6])) continue;
                challenge=body.substring(2); server=reply.getAddress();
                String finish="F|"+link+"|"+f[2]+"|"+f[5]+"|"+mode;
                finishMessage=finish+"|"+B64.encodeToString(mac(key,finish));
                send(s,finishMessage,server);
                expected="OK|"+B64.encodeToString(mac(key,"OK|"+challenge));
            }
            throw new SocketTimeoutException("Приёмник не ответил");
        }
    }
}
