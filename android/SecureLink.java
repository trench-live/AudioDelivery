package local.audiodelivery;

import android.content.Context;
import android.net.*;
import android.os.Build;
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
    final InetAddress peer;
    final Network wifi;
    private final Cipher ctr=Cipher.getInstance("AES/CTR/NoPadding");
    private final SecretKeySpec aes;
    private final Mac tag=Mac.getInstance("HmacSHA256");
    private final byte[] iv=new byte[16], digest=new byte[32];
    final byte[] packet=new byte[992];
    private int seq;
    volatile long expires;
    SecureLink(SecretKey key,String transcript,InetAddress peer,Network wifi) throws GeneralSecurityException {
        this.peer=peer;this.wifi=wifi;
        aes=new SecretKeySpec(mac(key,"enc|"+transcript),"AES");
        tag.init(new SecretKeySpec(mac(key,"mac|"+transcript),"HmacSHA256"));
        ByteBuffer.wrap(packet).putInt(0x41443250);
        expires=SystemClock.elapsedRealtime()+2000;
    }
    void seal(byte[] frame) throws GeneralSecurityException {
        if(seq==Integer.MAX_VALUE) throw new GeneralSecurityException("Сеанс исчерпан");
        iv[0]=(byte)(seq>>>24); iv[1]=(byte)(seq>>>16);
        iv[2]=(byte)(seq>>>8); iv[3]=(byte)seq;
        System.arraycopy(iv,0,packet,12,4); seq++;
        ctr.init(Cipher.ENCRYPT_MODE,aes,new IvParameterSpec(iv));
        ctr.doFinal(frame,16,960,packet,16);
        tag.update(packet,0,976); tag.doFinal(digest,0);
        System.arraycopy(digest,0,packet,976,16);
    }
    private int lastAck=-1;
    void acceptAck(byte[] ack,int length) throws GeneralSecurityException {
        if(length!=21 || ack[0]!=75) return;
        int n=ByteBuffer.wrap(ack,1,4).getInt();
        if(n<=lastAck || n>=seq) return;
        tag.update(ack,0,5); tag.doFinal(digest,0);
        int diff=0;
        for(int i=0;i<16;i++) diff|=digest[i]^ack[i+5];
        if(diff==0) { lastAck=n; expires=SystemClock.elapsedRealtime()+2000; }
    }
    static Network wifi(ConnectivityManager cm) throws IOException {
        for(Network n:cm.getAllNetworks()) {
            NetworkCapabilities c=cm.getNetworkCapabilities(n);
            if(c!=null && c.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) && c.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)) return n;
        }
        throw new IOException("Wi-Fi недоступен");
    }
    static Set<InetAddress> targets(LinkProperties props,String hosts) throws IOException {
        Set<InetAddress> addresses=new LinkedHashSet<>();
        if(props==null) throw new IOException("Нет адреса Wi-Fi");
        for(LinkAddress local:props.getLinkAddresses()) {
            if(!(local.getAddress() instanceof Inet4Address)) continue;
            int prefix=local.getPrefixLength(), mask=prefix==0?0:-1<<(32-prefix);
            int ip=ByteBuffer.wrap(local.getAddress().getAddress()).getInt();
            for(String host:hosts.split(",")) {
                if(!host.matches("[0-9]{1,3}(\\.[0-9]{1,3}){3}")) continue;
                InetAddress a=android.net.InetAddresses.parseNumericAddress(host);
                if((ip&mask)==(ByteBuffer.wrap(a.getAddress()).getInt()&mask)) addresses.add(a);
            }
            if(prefix<31) addresses.add(InetAddress.getByAddress(ByteBuffer.allocate(4).putInt(ip|~mask).array()));
        }
        return addresses;
    }
    static void send(DatagramSocket s,String body,InetAddress ip) throws IOException {
        byte[] b=body.getBytes(StandardCharsets.US_ASCII);s.send(new DatagramPacket(b,b.length,ip,PORT));
    }
    static SecureLink connect(Context ctx,String link,String hints,SecretKey key,String mode) throws Exception {
        ConnectivityManager cm=ctx.getSystemService(ConnectivityManager.class);
        Network wifi=wifi(cm);
        byte[] nonce=new byte[16]; new SecureRandom().nextBytes(nonce);
        String name=Build.MODEL.substring(0,Math.min(40,Build.MODEL.length()));
        String prefix=link+"|"+B64.encodeToString(nonce)+"|"+mode+"|"+B64.encodeToString(name.getBytes(StandardCharsets.UTF_8));
        String hello="H|"+prefix;
        hello+="|"+B64.encodeToString(mac(key,hello));
        try(DatagramSocket s=new DatagramSocket()) {
            wifi.bindSocket(s); s.setBroadcast(true);
            Set<InetAddress> hosts=targets(cm.getLinkProperties(wifi),hints);
            for(InetAddress ip:hosts) try { send(s,hello,ip); } catch(IOException ignored) { }
            byte[] b=new byte[600]; long until=SystemClock.elapsedRealtime()+1200;
            String challenge=null,expected=null; InetAddress server=null;
            while(SystemClock.elapsedRealtime()<until) {
                s.setSoTimeout((int)Math.max(1,until-SystemClock.elapsedRealtime()));
                DatagramPacket reply=new DatagramPacket(b,b.length);s.receive(reply);
                if(reply.getPort()!=PORT) continue;
                String msg=new String(b,0,reply.getLength(),StandardCharsets.US_ASCII);
                if(server!=null && reply.getAddress().equals(server) && msg.equals(expected))
                    return new SecureLink(key,challenge,server,wifi);
                if(!msg.startsWith("C|"+prefix+"|")) continue;
                String[] f=msg.split("\\|",-1);
                if(f.length!=7 || f[5].length()!=24) continue;
                String body=msg.substring(0,msg.lastIndexOf('|'));
                if(!B64.encodeToString(mac(key,body)).equals(f[6])) continue;
                challenge=body.substring(2); server=reply.getAddress();
                String finish="F|"+link+"|"+f[2]+"|"+f[5]+"|"+mode;
                send(s,finish+"|"+B64.encodeToString(mac(key,finish)),server);
                expected="OK|"+B64.encodeToString(mac(key,"OK|"+challenge));
            }
            throw new IOException("ПК не ответил");
        }
    }
}
