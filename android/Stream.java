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
    private volatile SecureLink session;
    private MediaProjection projection;
    private final Handler main = new Handler(Looper.getMainLooper());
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
            Devices devices = new Devices(this);
            org.json.JSONObject pc = devices.info(devices.selected());
            new Thread(() -> discover(pc),"PC discovery").start();
            new Thread(this::capture,"Audio sender").start();
        } catch (Exception e) { fail(e); }
        return START_NOT_STICKY;
    }

    private void discover(org.json.JSONObject pc) {
        String hints=pc.optString("hosts");
        while (!closed) {
            try {
                if (session==null) {
                    String link=pc.getString("link");
                    SecureLink next=SecureLink.connect(this,link,hints,new Devices(this).key(link),"play");
                    if (closed) return;
                    hints=next.peer.getHostAddress()+","+pc.optString("hosts");
                    session=next;
                    status="Звук на ПК";
                } else if (SystemClock.elapsedRealtime()>session.expires) {
                    session=null;
                    status="ПК недоступен";
                }
            } catch (Exception e) {
                if (!closed) status="ПК недоступен";
            }
            SystemClock.sleep(350);
        }
    }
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
            int previousVolume = volumePercent;
            DatagramPacket packet = new DatagramPacket(frame,frame.length);
            Network bound = null;
            DatagramPacket ack=new DatagramPacket(new byte[64],64);
            while (!closed) {
                int pos = 16;
                while (pos < frame.length && !closed) {
                    int n = record.read(frame,pos,frame.length-pos);
                    if (n <= 0) throw new IOException("AudioRecord " + n);
                    pos += n;
                }
                SecureLink current=session;
                if (closed || current==null) continue;
                try {
                    if (!current.wifi.equals(bound)) {
                        current.wifi.bindSocket(socket); bound=current.wifi;
                        socket.setSoTimeout(1);
                    }
                    int level = volumePercent;
                    PcmGain.apply(frame, previousVolume, level);
                    previousVolume = level;
                    current.seal(frame);
                    packet.setData(current.packet);
                    packet.setAddress(current.peer);
                    packet.setPort(SecureLink.PORT);
                    socket.send(packet);
                    // The receiver acknowledges every 40 packets. Poll off the hot path.
                    if ((current.packet[15] & 31)==1) {
                        ack.setLength(64);
                        try {
                            socket.receive(ack);
                            if (ack.getAddress().equals(current.peer) && ack.getPort()==SecureLink.PORT)
                                current.acceptAck(ack.getData(),ack.getLength());
                        } catch (SocketTimeoutException ignored) { }
                    }
                } catch (IOException e) { if(session==current) session=null; }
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
        session=null;
        if (projection != null) projection.stop();
        super.onDestroy();
    }
}
