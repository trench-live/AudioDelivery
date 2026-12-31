package local.audiodelivery;

import android.content.Context;
import android.net.*;
import android.os.Build;
import android.os.SystemClock;
import java.io.IOException;
import java.net.*;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.math.BigInteger;
import java.security.*;
import java.security.spec.RSAPublicKeySpec;
import java.util.*;
import javax.crypto.Cipher;
import javax.crypto.spec.SecretKeySpec;

final class Nearby implements AutoCloseable {
    final DatagramSocket socket;
    final Set<InetAddress> broadcasts;
    final LanRoute route;
    private final ConnectivityManager manager;
    private final Context app;
    Nearby(Context context) throws Exception {
        app=context.getApplicationContext();
        manager=context.getSystemService(ConnectivityManager.class);
        route=new LanRoute(manager);
        broadcasts=route.targets("");
        socket=route.open();
        try {socket.setBroadcast(true);} catch(Exception e){socket.close();throw e;}
    }
    public void close(){socket.close();}
    static byte[] random(int n){byte[] b=new byte[n];new SecureRandom().nextBytes(b);return b;}
    static String text(String b){return new String(SecureLink.decode(b),StandardCharsets.UTF_8);}
    static class Pc {
        String id,name,host;
        InetAddress ip;
        Pc(String[] f,InetAddress address){id=f[2];name=text(f[3]);ip=address;host=ip.getHostAddress();}
    }
    DatagramPacket receive(long until) throws IOException {
        socket.setSoTimeout((int)Math.max(1,until-SystemClock.elapsedRealtime()));
        DatagramPacket p=new DatagramPacket(new byte[1024],1024);
        try {socket.receive(p);}catch(SocketTimeoutException timeout){return null;}
        return p;
    }
    String message(DatagramPacket p){return new String(p.getData(),0,p.getLength(),StandardCharsets.US_ASCII);}
    List<Pc> discover(String host,java.util.function.BooleanSupplier cancelled) throws Exception {
        InetAddress direct=host==null?null:route.directPeer(host);
        Map<String,Pc> pcs=new LinkedHashMap<>();
        String nonce=SecureLink.B64.encodeToString(random(16));
        try(Bonjour.Search search=direct==null?new Bonjour.Search(app,route,null):null){
            if(search!=null)search.start();
            // A fast broadcast reply must not hide a second receiver still resolving via DNS-SD.
            for(int i=0;i<8 && (i<6 || pcs.isEmpty()) && !cancelled.getAsBoolean();i++){
                Set<InetAddress> targets=new LinkedHashSet<>();
                if(search!=null){
                    if(i%2==0)targets.addAll(broadcasts);
                    search.addTo(targets);
                }else if(i%2==0)targets.add(direct);
                for(InetAddress ip:targets) try {SecureLink.send(socket,"NEAR|"+nonce,ip);}catch(IOException ignored){}
                long until=SystemClock.elapsedRealtime()+350;
                while(SystemClock.elapsedRealtime()<until){
                    DatagramPacket p=receive(until);if(p==null)break;
                    if(p.getPort()!=SecureLink.PORT || !route.contains(p.getAddress()) ||
                            (direct!=null && !direct.equals(p.getAddress())))continue;
                    String[] f=message(p).split("\\|",-1);
                    if(f.length==4 && f[0].equals("PC") && f[1].equals(nonce) && f[2].matches("[a-f0-9]{32}"))
                        try {
                            pcs.put(f[2],new Pc(f,p.getAddress()));
                            if(direct!=null)return new ArrayList<>(pcs.values());
                        } catch(IllegalArgumentException ignored){}
                }
            }
        }
        if(pcs.isEmpty())throw new IOException((direct==null?"Включите приём звука и подключите оба устройства к одной сети.":
            "Приёмник не ответил. Проверьте IP-адрес и включите приём звука.")+
            (LanRoute.vpnActive(manager)?" В настройках VPN проверьте доступ к локальной сети (Allow LAN).":""));
        return new ArrayList<>(pcs.values());
    }
    String exchange(Pc pc,String request,String prefix) throws IOException {
        if(!route.contains(pc.ip))throw new IOException("Сеть Wi-Fi изменилась. Повторите поиск.");
        for(int i=0;i<4;i++){
            SecureLink.send(socket,request,pc.ip);
            long until=SystemClock.elapsedRealtime()+750;
            while(SystemClock.elapsedRealtime()<until){
                DatagramPacket p=receive(until);if(p==null)break;
                if(p.getAddress().equals(pc.ip)&&p.getPort()==SecureLink.PORT && message(p).startsWith(prefix))return message(p);
            }
        }
        throw new IOException("Приёмник не ответил. Если на нём уже открыт запрос, закройте его и попробуйте снова.");
    }
    static class Request {
        String link,digits;
        byte[] root;
        SecretKeySpec key;
    }
    Request begin(Pc pc) throws Exception {
        Request r=new Request();r.root=random(32);r.key=new SecretKeySpec(r.root,"HmacSHA256");
        String commitment=SecureLink.B64.encodeToString(MessageDigest.getInstance("SHA-256").digest(r.root));
        String phone=SecureLink.B64.encodeToString(Build.MODEL.getBytes(StandardCharsets.UTF_8));
        String offer=exchange(pc,"JOIN|"+pc.id+"|"+commitment+"|"+phone,"KEY|"+pc.id+"|");
        String[] f=offer.split("\\|",-1);
        if(f.length!=9 || !text(f[2]).equals(pc.name) || !f[3].matches("[a-f0-9]{32}") || !f[4].equals(commitment) ||
            !f[5].equals(phone) || SecureLink.decode(f[6]).length!=16)throw new IOException("Ответ приёмника изменился. Повторите подключение.");
        BigInteger modulus=new BigInteger(1,SecureLink.decode(f[7]));
        BigInteger exponent=new BigInteger(1,SecureLink.decode(f[8]));
        if(modulus.bitLength()!=2048 || !exponent.equals(BigInteger.valueOf(65537)))throw new IOException("Некорректный ключ приёмника");
        Cipher cipher=Cipher.getInstance("RSA/ECB/OAEPWithSHA-1AndMGF1Padding");
        cipher.init(Cipher.ENCRYPT_MODE,KeyFactory.getInstance("RSA").generatePublic(new RSAPublicKeySpec(modulus,exponent)));
        r.link=f[3];
        String ack=exchange(pc,"OPEN|"+r.link+"|"+SecureLink.B64.encodeToString(cipher.doFinal(r.root)),"WAIT|");
        if(!ack.equals("WAIT|"+SecureLink.B64.encodeToString(SecureLink.mac(r.key,"wait|"+offer))))throw new IOException("Проверка приёмника не прошла");
        long n=ByteBuffer.wrap(SecureLink.mac(r.key,"compare|"+offer)).getInt() & 0xffffffffL;
        r.digits=String.format(Locale.ROOT,"%06d",n%1000000);
        return r;
    }
}
