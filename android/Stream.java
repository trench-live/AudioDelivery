package local.audiodelivery;

import android.app.*;
import android.content.*;
import android.media.*;
import android.media.projection.*;
import android.net.*;
import android.os.*;
import java.net.*;

public class Stream extends Service {
    static volatile boolean active;
    static volatile int volumePercent=100;
    static volatile long captureQueueMs=-1;
    static volatile long sentFrames, captureResets, captureErrors, networkErrors, reconnects, lastAckAge;
    static volatile String lastSeek="—";
    static String diagnostic(){return "Состояние: "+status+"\nОчередь захвата ≈ "+(captureQueueMs<0?"нет данных":captureQueueMs+" мс")+"\nОтправлено пакетов: "+sentFrames+"\nСбросы захвата: "+captureResets+" · ошибки захвата: "+captureErrors+"\nОшибки сети: "+networkErrors+" · соединений: "+reconnects+"\nПоследнее подтверждение: "+(active?lastAckAge+" мс назад":"—")+"\nПеремотка: "+lastSeek+"\nОчередь воспроизведения и пропуски — в журнале приёмника.";}
    static volatile String status="Готово к подключению";
    private volatile boolean closed;
    private volatile Transport transport;
    private PlayerSender player;
    private Devices.SharedName sharedName;
    Transport liveTransport(){return closed?null:transport;}
    private volatile AudioRecord recorder;
    private volatile long lastRead;
    private volatile boolean capturing;
    private MediaProjection projection;
    private final Handler main=new Handler(Looper.getMainLooper());
    private ConnectivityManager manager;
    private ConnectivityManager.NetworkCallback networks;
    private PowerManager.WakeLock awake;
    private final Object signal=new Object();
    private volatile int generation;
    static final class Transport {
        final SecureLink link; final DatagramSocket socket;
        Transport(SecureLink link) throws Exception {
            this.link=link;socket=link.route.open();
            try{socket.setSoTimeout(300);}catch(Exception e){socket.close();throw e;}
        }
        void send(byte[] b)throws java.io.IOException{socket.send(new DatagramPacket(b,b.length,link.peer,SecureLink.PORT));}
    }
    public IBinder onBind(Intent i){return null;}
    private void state(String value){
        if(value.equals(status))return;status=value;Events.add(this,value);
        main.post(()->{if(!closed)getSystemService(NotificationManager.class).notify(1,notification());});
    }
    private Notification notification(){
        return QuickAccess.playing(this);
    }
    public int onStartCommand(Intent intent,int flags,int id){
        if(active)return START_NOT_STICKY;
        if(ReceiveService.current!=null || intent==null || !intent.hasExtra("grant")){stopSelf();return START_NOT_STICKY;}
        volumePercent=getSharedPreferences("audio",0).getInt("volume",100);
        sentFrames=captureResets=captureErrors=networkErrors=reconnects=lastAckAge=0;
        lastSeek="—";
        Events.add(this,"Android "+Events.version(this)+" · начало трансляции");
        status="Подключение…";startForeground(1,notification());getSystemService(NotificationManager.class).cancel(2);
        try {
            projection=getSystemService(MediaProjectionManager.class).getMediaProjection(Activity.RESULT_OK,intent.getParcelableExtra("grant"));
            projection.registerCallback(new MediaProjection.Callback(){public void onStop(){
                if(!closed){Events.add(Stream.this,"Android завершил разрешение на захват");stopSelf();}
            }},main);
            awake=getSystemService(PowerManager.class).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK,"AudioDelivery:stream");awake.setReferenceCounted(false);
            manager=getSystemService(ConnectivityManager.class);
            networks=new ConnectivityManager.NetworkCallback(){
                public void onAvailable(Network n){changed();}
                public void onLost(Network n){Transport t=transport;if(t!=null && t.link.route.wifi.equals(n))drop(t);changed();}
                private void changed(){generation++;synchronized(signal){signal.notifyAll();}}
            };
            manager.registerNetworkCallback(new NetworkRequest.Builder().addTransportType(NetworkCapabilities.TRANSPORT_WIFI).addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN).build(),networks);
            active=true;
            Devices devices=new Devices(this);String receiverId=devices.selected();
            org.json.JSONObject pc=devices.info(receiverId);
            String linkId=pc.optString("link");
            player=new PlayerSender(this,linkId);
            sharedName=new Devices.SharedName(this,()->{synchronized(signal){signal.notifyAll();}});
            new Thread(()->connect(receiverId,pc),"Connection").start();
            new Thread(()->receive(receiverId,linkId),"Connection replies").start();
            new Thread(this::capture,"Audio sender").start();
        }catch(Exception e){Events.add(this,"Ошибка запуска: "+e.getClass().getSimpleName());stopSelf();}
        return START_NOT_STICKY;
    }
    private void pause(long ms){synchronized(signal){if(!closed)try{signal.wait(ms);}catch(InterruptedException ignored){}}}
    private synchronized void drop(Transport t){
        if(transport!=t)return;transport=null;t.socket.close();
        player.changed();
        if(awake!=null && awake.isHeld())awake.release();
        synchronized(signal){signal.notifyAll();}
    }
    private void connect(String receiverId,org.json.JSONObject pc){
        String hints=pc.optString("hosts");int failures=0;long report=0;
        while(!closed){
            long tick=SystemClock.elapsedRealtime();
            if(tick-report>=5000){report=tick;Events.add(this,diagnostic().replace("\n"," · "));}
            Transport t=transport;
            if(t==null){
                try{
                    LanRoute.wifi(manager);
                    state(failures==0?"Подключение…":"Восстанавливаем связь…");
                    int epoch=generation;
                    String id=pc.getString("link");
                    SecureLink link=SecureLink.connect(this,id,hints,new Devices(this).key(id),"play",receiverId);
                    Transport next=new Transport(link);
                    synchronized(this){if(closed || epoch!=generation){next.socket.close();continue;}transport=next;reconnects++;awake.acquire(15000);}
                    synchronized(signal){signal.notifyAll();}
                    player.changed();
                    String verifiedHost=link.peer.getHostAddress();
                    hints=verifiedHost+","+pc.optString("hosts");failures=0;
                    remember(next,receiverId,id);
                    state("Проверяем соединение…");
                }catch(Exception e){
                    if(closed)return;
                    try{
                        LanRoute.wifi(manager);
                        state(LanRoute.vpnActive(manager)?"Проверьте приёмник и доступ к локальной сети в VPN":
                            "Приёмник не отвечает · повторяем подключение");
                    }
                    catch(Exception absent){state("Ждём Wi-Fi");}
                    failures++;pause(Math.min(5000,500L*failures));
                }
            }else{
                long now=SystemClock.elapsedRealtime();lastAckAge=now-t.link.lastResponse;
                if(now>t.link.expires){state("Восстанавливаем связь…");drop(t);continue;}
                try{t.send(t.link.ping());}catch(Exception e){networkErrors++;drop(t);continue;}
                if(t.link.names!=null)try{
                    byte[] update=t.link.names.poll(sharedName.value,now);
                    if(update!=null)t.send(update);
                }catch(java.io.IOException|java.security.GeneralSecurityException ignored){}
                if(now-t.link.lastResponse>2000)state("Восстанавливаем связь…");
                else if(t.link.confirmed && t.link.expires>now+8500)state(!capturing?"Восстанавливаем звук…":t.link.audioConfirmed!=0 && now-t.link.audioConfirmed<2000?"Передаём звук":"Ждём подтверждения аудио");
                synchronized(this){if(!closed && transport==t)awake.acquire(15000);}
                AudioRecord r=recorder;
                if(r!=null && now-lastRead>4000)try{r.stop();}catch(IllegalStateException ignored){}
                pause(700);
            }
        }
    }
    private void remember(Transport live,String receiverId,String id){
        main.post(()->{
            if(closed || transport!=live)return;
            // Read the latest value here in case an update overtook the handshake callback.
            new Devices(this).rememberVerified(receiverId,id,live.link.peer.getHostAddress(),live.link.receiverName);
        });
    }
    private void receive(String receiverId,String id){
        byte[] bytes=new byte[1024];
        while(!closed){
            Transport t=transport;if(t==null){pause(5000);continue;}
            try{DatagramPacket p=new DatagramPacket(bytes,bytes.length);t.socket.receive(p);
                if(!p.getAddress().equals(t.link.peer) || p.getPort()!=SecureLink.PORT)continue;
                if(t.link.names!=null && PlayerChannel.matches(bytes,p.getLength(),PlayerChannel.RECEIVER_NAME)){
                    String name=DeviceNames.decode(t.link.names.receiveEncoded(bytes,p.getLength()));
                    if(name!=null && !name.equals(t.link.receiverName)){
                        t.link.receiverName=name;
                        remember(t,receiverId,id);
                    }
                }else if(PlayerChannel.matches(bytes,p.getLength(),PlayerChannel.COMMAND)){
                    player.command(t,t.link.player.receiveCommand(bytes,p.getLength()));
                }else if(p.getLength()==25 && bytes[0]==78){
                    byte[][] repeats=t.link.requestedAudio(bytes,p.getLength());
                    if(repeats!=null)for(byte[] packet:repeats)t.send(packet);
                }else t.link.acceptAck(bytes,p.getLength());
            }catch(SocketTimeoutException ignored){}catch(Exception e){if(!closed)drop(t);}
        }
    }
    private void capture(){
        android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_AUDIO);
        while(!closed){
            Transport t=transport;if(t==null){pause(5000);continue;}
            AudioRecord record=null;
            try{
                AudioPlaybackCaptureConfiguration config=new AudioPlaybackCaptureConfiguration.Builder(projection)
                    .addMatchingUsage(AudioAttributes.USAGE_MEDIA).addMatchingUsage(AudioAttributes.USAGE_GAME).addMatchingUsage(AudioAttributes.USAGE_UNKNOWN).build();
                AudioFormat format=new AudioFormat.Builder().setSampleRate(48000).setEncoding(AudioFormat.ENCODING_PCM_16BIT).setChannelMask(AudioFormat.CHANNEL_IN_STEREO).build();
                int min=AudioRecord.getMinBufferSize(48000,AudioFormat.CHANNEL_IN_STEREO,AudioFormat.ENCODING_PCM_16BIT);
                record=new AudioRecord.Builder().setAudioFormat(format).setAudioPlaybackCaptureConfig(config).setBufferSizeInBytes(Math.max(min,3840)).build();
                lastRead=SystemClock.elapsedRealtime();recorder=record;record.startRecording();lastRead=SystemClock.elapsedRealtime();
                byte[] frame=new byte[976];int previous=volumePercent;
                long readFrames=0;
                AudioTimestamp timestamp=new AudioTimestamp();
                captureQueueMs=-1;
                while(!closed && transport==t){
                    int pos=16;
                    while(pos<frame.length && !closed && transport==t){
                        int n=record.read(frame,pos,frame.length-pos,AudioRecord.READ_BLOCKING);
                        if(n<=0)throw new java.io.IOException("AudioRecord "+n);
                        pos+=n;
                        readFrames+=n/4;
                        lastRead=SystemClock.elapsedRealtime();
                    }
                    if(closed || transport!=t)break;
                    capturing=true;
                    // The capture device sets the pace. Its timestamp is diagnostic only.
                    if(sentFrames%200==0 && record.getTimestamp(timestamp,AudioTimestamp.TIMEBASE_MONOTONIC)==AudioRecord.SUCCESS)
                        captureQueueMs=Math.max(0,(timestamp.framePosition-readFrames)/48);
                    int level=volumePercent;PcmGain.apply(frame,previous,level);previous=level;
                    t.link.seal(frame);
                    byte[] parity=t.link.repairPacket();
                    try{
                        t.send(t.link.packet);sentFrames++;
                        if(parity!=null)t.send(parity);
                    }catch(Exception network){networkErrors++;drop(t);throw network;}
                }
            }catch(SecurityException denied){Events.add(this,"Нужно новое разрешение на захват");main.post(this::stopSelf);return;}
            catch(Exception e){if(!closed && transport==t){captureResets++;captureErrors++;Events.add(this,"Восстановление захвата: "+e.getClass().getSimpleName());state("Восстанавливаем звук…");pause(1000);}}
            finally{capturing=false;recorder=null;if(record!=null){try{record.stop();}catch(Exception ignored){}record.release();}}
        }
    }
    public void onDestroy(){
        closed=true;active=false;
        if(sharedName!=null)sharedName.close();
        if(player!=null)player.close();
        AudioRecord current=recorder;
        if(current!=null)try{current.stop();}catch(IllegalStateException ignored){}
        synchronized(this){Transport t=transport;if(t!=null)drop(t);if(awake!=null&&awake.isHeld())awake.release();}
        synchronized(signal){signal.notifyAll();}
        if(networks!=null)try{manager.unregisterNetworkCallback(networks);}catch(Exception ignored){}
        if(projection!=null)projection.stop();
        stopForeground(STOP_FOREGROUND_REMOVE);QuickAccess.idle(this);Events.add(this,"Трансляция остановлена · "+diagnostic().replace("\n"," · "));super.onDestroy();
    }
}
