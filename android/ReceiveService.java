package local.audiodelivery;

import android.app.*;
import android.content.*;
import android.net.wifi.WifiManager;
import android.os.*;
import java.net.*;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.security.*;
import java.security.interfaces.RSAPublicKey;
import java.util.*;
import java.util.concurrent.*;
import javax.crypto.*;
import javax.crypto.spec.SecretKeySpec;

public class ReceiveService extends Service {
    static volatile ReceiveService current;
    final Map<String,IncomingAudio> sessions=new ConcurrentHashMap<>();
    private final Map<String,SecretKey> keys=new HashMap<>();
    private final Map<String,Challenge> challenges=new HashMap<>();
    private final ConcurrentLinkedQueue<Runnable> commands=new ConcurrentLinkedQueue<>();
    private volatile DatagramSocket socket;
    private WifiManager.WifiLock wifiLock;
    private boolean streaming;
    volatile boolean closed;
    volatile String status="Включаем приём…";
    volatile Request request;
    Devices sources;
    private Devices.SharedName sharedName;
    private String receiverId;
    private Invite invite;
    private static class Invite {
        String id,commitment,name,offer,digits;
        byte[] raw;
        KeyPair rsa;
        long expires;
    }
    // The UI only sees a snapshot. Decisions from a stale dialog cannot apply
    // to the next invitation or change an already approved replacement.
    static final class Request {
        final String id,name,digits,replace;
        final boolean approved;
        Request(Invite invite,boolean approved,String replace){
            id=invite.id;name=invite.name;digits=invite.digits;
            this.approved=approved;this.replace=replace;
        }
    }
    private static class Challenge {
        String prefix,nonce,text,senderName,approval;
        long expires;
        boolean finished;
    }
    static String id(){return UUID.randomUUID().toString().replace("-","");}
    static String b64(byte[] b){return SecureLink.B64.encodeToString(b);}
    static String signed(SecretKey key,String text)throws GeneralSecurityException{return b64(SecureLink.mac(key,text));}
    static byte[] unsigned(java.math.BigInteger n){
        byte[] bytes=n.toByteArray();return bytes[0]==0?Arrays.copyOfRange(bytes,1,bytes.length):bytes;
    }
    public IBinder onBind(Intent intent){return null;}
    private Notification notice(){
        Intent stop=new Intent(this,ReceiveService.class).setAction("stop");
        Request pending=request;
        return QuickAccess.builder(this,pending==null?status:pending.approved?"Подтверждаем сопряжение…":"Сверьте код в AudioDelivery")
            .setContentIntent(QuickAccess.main(this,Intent.ACTION_MAIN))
            .addAction(new Notification.Action.Builder(null,"Выключить приём",
                PendingIntent.getService(this,3,stop,PendingIntent.FLAG_IMMUTABLE)).build()).build();
    }
    void updateNotice(){if(!closed)getSystemService(NotificationManager.class).notify(3,notice());}
    public int onStartCommand(Intent intent,int flags,int startId){
        if(intent!=null && "stop".equals(intent.getAction())){stopSelf();return START_NOT_STICKY;}
        if(current==this)return START_NOT_STICKY;
        startForeground(3,notice());
        if(Stream.active){stopSelf();return START_NOT_STICKY;}
        sources=new Devices(this,"incoming-devices");
        sharedName=new Devices.SharedName(this,null);
        receiverId=sources.prefs.getString("receiverId","");
        if(receiverId.isEmpty()){receiverId=id();sources.prefs.edit().putString("receiverId",receiverId).apply();}
        current=this;
        getSystemService(NotificationManager.class).cancel(2);
        new Thread(this::run,"Audio receiver").start();
        return START_NOT_STICKY;
    }
    public void onDestroy(){
        closed=true;if(current==this)current=null;
        if(sharedName!=null)sharedName.close();
        DatagramSocket s=socket;if(s!=null)s.close();
        stopForeground(STOP_FOREGROUND_REMOVE);
        if(!Stream.active)QuickAccess.idle(this);
        super.onDestroy();
    }
    void decide(Request shown,boolean allow,String replace){
        commands.add(()->{
            if(request!=shown || invite==null || now()>=invite.expires)return;
            if(!allow){clearInvite();return;}
            if(shown.approved || !canReplace(replace))return;
            request=new Request(invite,true,replace);
            updateNotice();
        });
    }
    private boolean canReplace(String id){
        return id==null || (!sessions.containsKey(id) && sources.prefs.contains("pc."+id)
            && invite.name.equals(sources.info(id).optString("name")));
    }
    private boolean finishPair(){
        if(closed || now()>=invite.expires)return false;
        String old=request.replace;
        if(!canReplace(old)){
            // The chosen sender may have started playing while the dialog was open.
            challenges.remove(invite.id);
            request=new Request(invite,false,null);
            updateNotice();
            return false;
        }
        try{
            SecretKey saved=sources.saveSource(invite.id,invite.name,invite.raw,old);
            keys.put(invite.id,saved);
            if(old!=null){keys.remove(old);challenges.remove(old);}
        }catch(Exception e){
            Events.add(this,"Не удалось сохранить источник");
            clearInvite();
            return false;
        }
        Events.add(this,(old==null?"Источник подключён: ":"Сопряжение обновлено: ")+invite.name);
        clearInvite();
        return true;
    }
    boolean mediaMuted(){
        android.media.AudioManager audio=getSystemService(android.media.AudioManager.class);
        int music=android.media.AudioManager.STREAM_MUSIC;
        return audio.isStreamMute(music) || audio.getStreamVolume(music)==0;
    }
    String diagnostic(){
        StringBuilder text=new StringBuilder(status);
        boolean muted=mediaMuted();
        List<String> ids=sources.ids();
        for(Map.Entry<String,IncomingAudio> entry:sessions.entrySet()){
            IncomingAudio source=entry.getValue();
            text.append("\n").append(sources.label(entry.getKey(),ids)).append(" · ")
                .append(source.playbackStatus(now(),muted)).append("\n").append(source.inputDiagnostic(now())).append("\nВыход: ").append(source.output)
                .append(" · перезапусков вывода: ").append(source.restarts)
                .append(" · громкость источника: ").append(source.volume).append("%");
        }
        return text.toString();
    }
    int level(String id){return sources.prefs.getInt("volume."+id,100);}
    void volume(String id,int level){
        if(!sources.prefs.contains("pc."+id))return;
        sources.prefs.edit().putInt("volume."+id,level).apply();
        IncomingAudio audio=sessions.get(id);if(audio!=null)audio.volume=level;
    }
    void control(String id,IncomingAudio expected,PlayerChannel.Command command){
        commands.add(()->{
            IncomingAudio live=sessions.get(id);
            if(closed || live==null || live!=expected || live.controlAddress==null ||
                    !live.track.fresh(now()) || !live.track.allows(command))return;
            try{
                byte[] packet=live.player.command(command);
                socket.send(new DatagramPacket(packet,packet.length,live.controlAddress));
            }catch(GeneralSecurityException|java.io.IOException ignored){}
        });
    }
    void forget(String id){commands.add(()->{
        try{
            sources.forget(id);keys.remove(id);challenges.remove(id);remove(id);
            sources.prefs.edit().remove("volume."+id).apply();
        }catch(Exception e){Events.add(this,"Не удалось забыть источник");}
    });}
    private void remove(String id){
        IncomingAudio stream=sessions.remove(id);if(stream!=null){
            stream.close();
            if(!stream.playbackError.isEmpty())Events.add(this,"Ошибка вывода: "+stream.playbackError);
        }
    }
    private void clearInvite(){
        // Keep a successful challenge for retransmitted F packets if OK was lost.
        if(!keys.containsKey(invite.id))challenges.remove(invite.id);
        if(invite.raw!=null)Arrays.fill(invite.raw,(byte)0);
        invite=null;request=null;updateNotice();
    }
    private static long now(){return SystemClock.elapsedRealtime();}
    // Called only by the receiver thread. A single lock covers all playing sources.
    private void updateWifi(boolean active){
        if(streaming==active)return;
        streaming=active;
        try{
            if(active){
                WifiManager wifi=getApplicationContext().getSystemService(WifiManager.class);
                if(wifi==null)return;
                wifiLock=wifi.createWifiLock(WifiManager.WIFI_MODE_FULL_LOW_LATENCY,"AudioDelivery:receive");
                wifiLock.acquire();
            }else if(wifiLock!=null && wifiLock.isHeld()){
                wifiLock.release();
                wifiLock=null;
            }
        }catch(RuntimeException unavailable){
            android.util.Log.w("AudioDelivery","Wi-Fi latency preference unavailable",unavailable);
        }
    }
    private void run(){
        try{
            try{android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_MORE_FAVORABLE);}
            catch(SecurityException ignored){}
            for(String id:sources.ids()){SecretKey key=sources.key(id);if(key!=null)keys.put(id,key);}
            while(!closed){
                try{listen();}
                catch(java.io.IOException e){
                    if(closed)break;
                    status="Восстанавливаем приём…";updateNotice();
                    Events.add(this,status+" "+e.getClass().getSimpleName());
                    for(String id:sessions.keySet())remove(id);
                    challenges.clear();
                    Thread.sleep(1500);
                }
            }
        }catch(Exception e){
            if(!closed){status="Приём недоступен: "+e.getClass().getSimpleName();Events.add(this,status);
                new Handler(Looper.getMainLooper()).post(()->android.widget.Toast.makeText(this,status,android.widget.Toast.LENGTH_LONG).show());}
        }finally{
            for(String id:sessions.keySet())remove(id);
            if(!closed)stopSelf();
        }
    }
    private void listen()throws Exception{
        try(DatagramSocket udp=new DatagramSocket(null);Bonjour.Advertisement ad=new Bonjour.Advertisement(this)){
            socket=udp;if(closed)return;
            udp.setReceiveBufferSize(512*1024);udp.bind(new InetSocketAddress("0.0.0.0",SecureLink.PORT));udp.setSoTimeout(250);
            ad.start(receiverId);
            status="Приём включён";updateNotice();Events.add(this,status);
            DatagramPacket p=new DatagramPacket(new byte[1500],1500);
            long maintenance=0;
            while(!closed){
                long time=now();
                if(time>=maintenance){
                    maintenance=time+200;
                    if(invite!=null && time>=invite.expires)clearInvite();
                    boolean active=false;
                    for(Map.Entry<String,IncomingAudio> entry:sessions.entrySet()){
                        IncomingAudio audio=entry.getValue();
                        if(time-audio.lastSeen>10000 || audio.failed()){remove(entry.getKey());continue;}
                        if(audio.lastAudio!=0 && time-audio.lastAudio<2000)active=true;
                        if(audio.names!=null && audio.controlAddress!=null)try{
                            byte[] update=audio.names.poll(sharedName.value,time);
                            if(update!=null)udp.send(new DatagramPacket(update,update.length,audio.controlAddress));
                        }catch(GeneralSecurityException|java.io.IOException ignored){}
                    }
                    updateWifi(active);
                }
                p.setLength(1500);
                boolean received=true;
                try{udp.receive(p);}catch(SocketTimeoutException timeout){received=false;}
                // In particular, apply a queued cancellation before processing F.
                Runnable command;while((command=commands.poll())!=null)command.run();
                if(!received || closed)continue;
                try{handle(p);}catch(GeneralSecurityException|IllegalArgumentException ignored){}
                catch(java.io.IOException e){if(closed)break;} // A client's route can vanish as the hotspot restarts.
            }
        }finally{updateWifi(false);}
    }
    private void send(DatagramPacket p,byte[] data)throws java.io.IOException{
        socket.send(new DatagramPacket(data,data.length,p.getSocketAddress()));
    }
    private void reply(DatagramPacket p,String text)throws java.io.IOException{send(p,text.getBytes(StandardCharsets.US_ASCII));}
    private void handle(DatagramPacket p)throws Exception{
        byte[] data=p.getData();int len=p.getLength();
        boolean audio=len==992 && data[0]==65 && data[1]==68 && data[2]==50 && data[3]==80;
        if(len==PacketRepair.SIZE){
            int base=ByteBuffer.wrap(data).getInt(4);
            for(IncomingAudio s:sessions.values()){
                if(p.getAddress().equals(s.host) && s.acceptParity(data,base))break;
            }
            return;
        }
        if(audio || (len==21 && data[0]==80)){
            int seq=ByteBuffer.wrap(data).getInt(audio?12:1);
            for(IncomingAudio s:sessions.values()){
                if(!p.getAddress().equals(s.host))continue;
                if(audio && s.accept(data,seq)){
                    // The handshake socket can differ from the live audio endpoint.
                    if(s.controlAddress==null)s.controlAddress=p.getSocketAddress();
                    if(seq%40==0)send(p,s.reply((byte)75,seq));
                    byte[] request=s.requestMissing();
                    if(request!=null)send(p,request);
                    break;
                }
                if(!audio && s.acceptProbe(data,seq)){
                    s.controlAddress=p.getSocketAddress();
                    send(p,s.reply((byte)81,seq));
                    if(s.needsCapability()){
                        send(p,s.reply(PacketRepair.INTERLEAVED_CAPABILITY,seq));
                        send(p,s.reply(PacketRepair.LEGACY_CAPABILITY,seq));
                    }
                    break;
                }
            }
            return;
        }
        if(PlayerChannel.matches(data,len,PlayerChannel.SOURCE_NAME)){
            for(Map.Entry<String,IncomingAudio> entry:sessions.entrySet()){
                IncomingAudio s=entry.getValue();
                if(s.names==null || !p.getAddress().equals(s.host))continue;
                String name=DeviceNames.decode(s.names.receiveEncoded(data,len));
                if(name==null)continue;
                s.controlAddress=p.getSocketAddress();
                sources.rememberVerified(entry.getKey(),entry.getKey(),null,name);
                break;
            }
            return;
        }
        if(PlayerChannel.matches(data,len,PlayerChannel.MEDIA)){
            for(IncomingAudio s:sessions.values()){
                if(!p.getAddress().equals(s.host))continue;
                PlayerChannel.Track track=s.player.receiveTrack(data,len,now());
                if(track!=null){
                    s.controlAddress=p.getSocketAddress();
                    s.track=track;
                    break;
                }
            }
            return;
        }
        if(len==0 || len>768)return;
        if(invite!=null && now()>=invite.expires)clearInvite();
        String body=new String(data,0,len,StandardCharsets.US_ASCII);
        String[] f=body.split("\\|",-1);
        if(f.length==2 && f[0].equals("NEAR") && f[1].length()==24){
            reply(p,"PC|"+f[1]+"|"+receiverId+"|"+DeviceNames.encode(Devices.ownName(this)));return;
        }
        if(f.length==4 && f[0].equals("JOIN") && f[1].equals(receiverId)){
            if(invite==null){
                String label=DeviceNames.decode(f[3]);
                if(label==null || SecureLink.decode(f[2]).length!=32)return;
                Invite i=new Invite();i.id=id();i.name=label;i.commitment=f[2];
                KeyPairGenerator gen=KeyPairGenerator.getInstance("RSA");gen.initialize(2048);i.rsa=gen.generateKeyPair();
                RSAPublicKey pub=(RSAPublicKey)i.rsa.getPublic();
                i.offer=String.join("|","KEY",receiverId,DeviceNames.encode(Devices.ownName(this)),i.id,f[2],f[3],
                    b64(Nearby.random(16)),b64(unsigned(pub.getModulus())),b64(unsigned(pub.getPublicExponent())));
                i.expires=now()+45000;invite=i;
            }
            if(invite.commitment.equals(f[2]))reply(p,invite.offer);
            return;
        }
        if(f.length==3 && f[0].equals("OPEN") && invite!=null && invite.id.equals(f[1])){
            if(invite.raw==null){
                byte[] enc=SecureLink.decode(f[2]);if(enc.length!=256)return;
                Cipher cipher=Cipher.getInstance("RSA/ECB/OAEPWithSHA-1AndMGF1Padding");cipher.init(Cipher.DECRYPT_MODE,invite.rsa.getPrivate());
                byte[] raw=cipher.doFinal(enc);
                if(raw.length!=32 || !invite.commitment.equals(b64(MessageDigest.getInstance("SHA-256").digest(raw))))return;
                invite.raw=raw;
                long n=Integer.toUnsignedLong(ByteBuffer.wrap(SecureLink.mac(new SecretKeySpec(raw,"HmacSHA256"),"compare|"+invite.offer)).getInt());
                invite.digits=String.format(Locale.ROOT,"%06d",n%1000000);
                request=new Request(invite,false,null);updateNotice();
            }
            reply(p,"WAIT|"+signed(new SecretKeySpec(invite.raw,"HmacSHA256"),"wait|"+invite.offer));return;
        }
        if(f.length!=6 || !(f[0].equals("H") || f[0].equals("F")))return;
        boolean pending=request!=null && request.id.equals(f[1]);
        SecretKey key;
        if(pending){
            // Approval is temporary and authorizes only the pair handshake.
            if(!request.approved || !f[f[0].equals("H")?3:4].equals("pair"))return;
            key=new SecretKeySpec(invite.raw,"HmacSHA256");
        }else{
            key=keys.get(f[1]);if(key==null)return;
        }
        if(!MessageDigest.isEqual(SecureLink.mac(key,body.substring(0,body.lastIndexOf('|'))),SecureLink.decode(f[5])))return;
        Challenge ch=challenges.get(f[1]);
        if(f[0].equals("H")){
            if(SecureLink.decode(f[2]).length!=16 || !(f[3].equals("play") || f[3].equals("pair")))return;
            String prefix=String.join("|",f[1],f[2],f[3],f[4]);
            if(ch==null || ch.expires<=now() || !ch.prefix.equals(prefix)){
                ch=new Challenge();ch.prefix=prefix;ch.nonce=b64(Nearby.random(16));ch.text=prefix+"|"+ch.nonce;
                if(f[4].startsWith(DeviceNames.VERSION)){
                    ch.senderName=DeviceNames.decode(f[4].substring(DeviceNames.VERSION.length()));
                    if(ch.senderName==null)return;
                }
                ch.expires=now()+5000;challenges.put(f[1],ch);
            }
            reply(p,"C|"+ch.text+"|"+signed(key,"C|"+ch.text));return;
        }
        if(ch==null || ch.expires<=now() || !ch.nonce.equals(f[3]) || !ch.prefix.startsWith(f[1]+"|"+f[2]+"|"+f[4]+"|"))return;
        if(pending && !finishPair())return;
        String ownName=sharedName.value;
        if(f[4].equals("play")){
            if(!ch.finished){
                IncomingAudio next=new IncomingAudio(key,ch.text,p.getAddress(),level(f[1]),ch.senderName==null?null:ownName);
                remove(f[1]);sessions.put(f[1],next);
            }else if(!sessions.containsKey(f[1]) || !sessions.get(f[1]).transcript.equals(ch.text))return;
        }
        if(!ch.finished){
            // Only a completed handshake updates the name. Never trust a discovery label.
            ch.approval=DeviceNames.approval(key,ch.text,ownName,ch.senderName!=null);
            if(ch.senderName!=null)sources.rememberVerified(f[1],f[1],null,ch.senderName);
            ch.finished=true;
        }
        reply(p,ch.approval);
    }
}
