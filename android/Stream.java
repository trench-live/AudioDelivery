package local.audiodelivery;

import android.app.*;
import android.content.*;
import android.media.*;
import android.media.projection.*;
import android.net.*;
import android.os.*;
import android.widget.Toast;
import java.net.*;
import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.util.*;

public class Stream extends Service {
    static volatile boolean active;
    static volatile int volumePercent = 100;
    static volatile String status = "Поиск ПК…";
    private volatile boolean closed;
    private volatile InetAddress peer;
    private volatile DatagramSocket searchSocket;
    private MediaProjection projection;
    private final Handler main = new Handler(Looper.getMainLooper());
    private static final int PORT = 43781;
    private final byte[] hello = ("AD1?"+Pair.KEY).getBytes(StandardCharsets.US_ASCII);
    private final byte[] reply = ("AD1!"+Pair.KEY).getBytes(StandardCharsets.US_ASCII);

    public IBinder onBind(Intent i) { return null; }
    public int onStartCommand(Intent intent, int flags, int id) {
        if (active) return START_NOT_STICKY;
        volumePercent = getSharedPreferences("audio", MODE_PRIVATE).getInt("volume", 100);
        NotificationManager nm = getSystemService(NotificationManager.class);
        nm.createNotificationChannel(new NotificationChannel("audio","Трансляция", NotificationManager.IMPORTANCE_LOW));
        PendingIntent open = PendingIntent.getActivity(this,0,new Intent(this, Main.class),PendingIntent.FLAG_IMMUTABLE);
        startForeground(1,new Notification.Builder(this,"audio").setSmallIcon(android.R.drawable.ic_media_play)
                .setContentTitle("Звук на ПК").setContentIntent(open).setOngoing(true).build());
        try {
            projection = getSystemService(MediaProjectionManager.class).getMediaProjection(Activity.RESULT_OK, intent.getParcelableExtra("grant"));
            projection.registerCallback(new MediaProjection.Callback() {
                public void onStop() { if (!closed) stopSelf(); }
            }, main);
            status = "Поиск ПК…";
            active = true;
            new Thread(this::discover,"PC discovery").start();
            new Thread(this::capture,"Audio sender").start();
        } catch (Exception e) { fail(e); }
        return START_NOT_STICKY;
    }

    private void discover() {
        ConnectivityManager cm = getSystemService(ConnectivityManager.class);
        while (!closed) {
            try (DatagramSocket socket = new DatagramSocket()) {
                searchSocket = socket;
                socket.setBroadcast(true);
                socket.setSoTimeout(850);
                Network wifi = null;
                for (Network n : cm.getAllNetworks()) {
                    NetworkCapabilities caps = cm.getNetworkCapabilities(n);
                    if (caps != null && caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)) { wifi = n; break; }
                }
                if (wifi == null) throw new IOException("Wi-Fi");
                wifi.bindSocket(socket);
                LinkProperties link = cm.getLinkProperties(wifi);
                Set<InetAddress> targets = new LinkedHashSet<>();
                for (LinkAddress addr : link.getLinkAddresses()) {
                    if (!(addr.getAddress() instanceof Inet4Address)) continue;
                    int ip = ByteBuffer.wrap(addr.getAddress().getAddress()).getInt();
                    int prefix = addr.getPrefixLength();
                    int mask = prefix == 0 ? 0 : -1 << (32-prefix);
                    for (String hint : Pair.HOSTS) {
                        InetAddress host = InetAddress.getByName(hint);
                        int candidate = ByteBuffer.wrap(host.getAddress()).getInt();
                        if ((candidate & mask) == (ip & mask)) targets.add(host);
                    }
                    if (prefix < 31) targets.add(InetAddress.getByAddress(
                            ByteBuffer.allocate(4).putInt(ip | ~mask).array()));
                }
                for (InetAddress host : targets) {
                    try { socket.send(new DatagramPacket(hello,hello.length,host,PORT)); }
                    catch (IOException ignored) { /* Other addresses may still be reachable. */ }
                }
                DatagramPacket answer = new DatagramPacket(new byte[128],128);
                socket.receive(answer);
                if (answer.getPort() == PORT && Arrays.equals(reply, Arrays.copyOf(answer.getData(), answer.getLength()))) {
                    audioNetwork = wifi;
                    peer = answer.getAddress();
                    if (!closed) status = "Звук на ПК";
                }
            } catch (Exception e) {
                peer = null;
                if (!closed) status = "Поиск ПК…";
            }
            SystemClock.sleep(750);
        }
    }
    private volatile Network audioNetwork;
    private void capture() {
        AudioRecord record = null;
        try (DatagramSocket socket = new DatagramSocket()) {
            android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_AUDIO);
            AudioPlaybackCaptureConfiguration config = new AudioPlaybackCaptureConfiguration.Builder(projection)
                    .addMatchingUsage(AudioAttributes.USAGE_MEDIA).addMatchingUsage(AudioAttributes.USAGE_GAME)
                    .addMatchingUsage(AudioAttributes.USAGE_UNKNOWN).build();
            AudioFormat format = new AudioFormat.Builder().setSampleRate(48000).setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                    .setChannelMask(AudioFormat.CHANNEL_IN_STEREO).build();
            int min = AudioRecord.getMinBufferSize(48000,AudioFormat.CHANNEL_IN_STEREO,AudioFormat.ENCODING_PCM_16BIT);
            record = new AudioRecord.Builder().setAudioFormat(format).setAudioPlaybackCaptureConfig(config)
                    .setBufferSizeInBytes(Math.max(min,3840)).build();
            record.startRecording();
            byte[] frame = new byte[976]; // 16-byte header and 5 ms of stereo PCM
            ByteBuffer header = ByteBuffer.wrap(frame);
            header.putInt(0x41443150).putLong(new Random().nextLong());
            int seq = 0;
            int previousVolume = volumePercent;
            DatagramPacket packet = new DatagramPacket(frame,frame.length);
            Network bound = null;
            while (!closed) {
                int pos = 16;
                while (pos < frame.length && !closed) {
                    int n = record.read(frame,pos,frame.length-pos);
                    if (n <= 0) throw new IOException("AudioRecord " + n);
                    pos += n;
                }
                InetAddress dest = peer;
                Network network = audioNetwork;
                if (closed || dest == null || network == null) continue;
                try {
                    if (!network.equals(bound)) { network.bindSocket(socket); bound = network; }
                    header.putInt(12,seq++);
                    int level = volumePercent;
                    PcmGain.apply(frame, previousVolume, level);
                    previousVolume = level;
                    packet.setAddress(dest);
                    packet.setPort(PORT);
                    socket.send(packet);
                } catch (IOException e) { peer = null; }
            }
        } catch (Exception e) { if (!closed) fail(e); }
        finally { if (record != null) record.release(); }
    }
    private void fail(Exception e) {
        main.post(() -> {
            if (closed) return;
            Toast.makeText(this,"Ошибка трансляции: " + e.getMessage(),Toast.LENGTH_LONG).show();
            stopSelf();
        });
    }
    public void onDestroy() {
        closed = true;
        active = false;
        if (searchSocket != null) searchSocket.close();
        if (projection != null) projection.stop();
        super.onDestroy();
    }
}
