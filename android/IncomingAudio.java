package local.audiodelivery;

import android.media.*;
import android.os.Process;
import android.os.SystemClock;
import java.net.InetAddress;
import java.nio.ByteBuffer;
import java.util.TreeMap;
import javax.crypto.*;
import javax.crypto.spec.*;

/** One authenticated stream and one media track. Android mixes the media tracks on the selected output. */
final class IncomingAudio implements AutoCloseable {
    final InetAddress host;
    final PlayerChannel player;
    final PlayerChannel.Names names;
    volatile PlayerChannel.Track track=PlayerChannel.Track.NONE;
    java.net.SocketAddress controlAddress;
    final String transcript;
    long lastSeen=SystemClock.elapsedRealtime();
    volatile long lastAudio;
    private volatile long lastSignal,lastPlayback;
    private long longestPacketGapMs, previousArrival, previousStamp;
    private int previousSequence=-1;
    private volatile String gapDiagnostic="Макс. интервал между пакетами: —";
    private volatile long missingPlaybackFrames,requestedInTime;
    private static final int FRAME_MS=5, START_FRAMES=16, MAX_RESERVE=104;
    private static final int REPAIR_MARGIN_MS=65;
    private static final int OUTPUT_FRAMES=8, SAMPLES_PER_MS=48;
    private volatile int reserveFrames=START_FRAMES;
    private volatile long refills,skippedFrames;
    private volatile int queuedMs;
    private int firstMissing=-1;
    private long nextRequestAt;
    private final long[] lastRequest=new long[PacketRepair.HISTORY];
    private final int[] requested=new int[PacketRepair.HISTORY];
    private final byte[] attempts=new byte[PacketRepair.HISTORY];
    private volatile int outputUnderruns;
    private volatile long recoveredFrames,tooLateFrames;
    volatile String output="Определяется",playbackError="";
    String playbackStatus(long now,boolean mediaMuted){
        if(playbackError.length()>0)return "Ошибка вывода: "+playbackError;
        if(lastAudio==0 || now-lastAudio>2000)return "Ожидаем звук";
        if(volume==0)return "Громкость источника на приёмнике — 0%";
        if(mediaMuted)return "Мультимедиа на приёмнике без звука";
        if(lastPlayback==0 || now-lastPlayback>2000)return "Пакеты поступают · ожидаем вывод Android";
        return "Вывод звука · "+output;
    }
    String inputDiagnostic(long now){
        return gapDiagnostic+
            "\nВ очереди ≈ "+(now-lastAudio>1000?0:queuedMs)+" мс · цель "+reserveFrames*FRAME_MS+" мс"+
            "\nПропуски при выводе: "+missingPlaybackFrames+" · пропущено при синхронизации: "+skippedFrames+
            "\nИз резерва: "+repairedInTime+" · после запроса: "+requestedInTime+
            "\nДождались: "+recoveredFrames+" · опоздали: "+tooLateFrames+
            "\nНехватка данных на выходе: "+outputUnderruns+" · повторных запусков буфера: "+refills+"\n"+signalDiagnostic(now);
    }
    // Compare the same two original packets, using intervals on each phone's own clock.
    private void recordArrival(byte[] packet,int sequence,long arrival){
        if(sequence<=previousSequence)return;
        long stamp=ByteBuffer.wrap(packet).getLong(4);
        long gap=arrival-previousArrival;
        if(previousArrival!=0 && gap>longestPacketGapMs){
            longestPacketGapMs=gap;
            String detail="";
            if(previousStamp>0 && stamp>=previousStamp){
                detail="\nМежду этими пакетами у отправителя: "+(stamp-previousStamp)+" мс"+
                    " · номеров между ними: "+(sequence-previousSequence-1);
            }
            gapDiagnostic="Макс. интервал между пакетами: "+gap+" мс"+detail;
        }
        previousArrival=arrival;previousStamp=stamp;previousSequence=sequence;
    }
    private String signalDiagnostic(long now){
        long signal=lastSignal;
        if(signal==0)return "Ненулевых отсчётов пока нет";
        return "Последний ненулевой отсчёт: "+Math.max(0,now-signal)/1000+" с назад";
    }
    private static String outputName(AudioDeviceInfo device){
        if(device==null)return "Устройство не определено";
        switch(device.getType()){
            case AudioDeviceInfo.TYPE_BUILTIN_SPEAKER:return "Динамик телефона";
            case AudioDeviceInfo.TYPE_BUILTIN_EARPIECE:return "Разговорный динамик";
            case AudioDeviceInfo.TYPE_BLUETOOTH_A2DP:
            case AudioDeviceInfo.TYPE_BLUETOOTH_SCO:
            case AudioDeviceInfo.TYPE_BLE_HEADSET:
            case AudioDeviceInfo.TYPE_BLE_SPEAKER:return "Bluetooth · "+device.getProductName();
            default:return device.getProductName().toString();
        }
    }
    private final Cipher cipher=Cipher.getInstance("AES/CTR/NoPadding");
    private final SecretKeySpec aes;
    private final Mac mac=Mac.getInstance("HmacSHA256");
    private final byte[] digest=new byte[32],iv=new byte[16];
    private int highest=-1,probe=-1;
    // Store sequence + 1 so an unused slot cannot match packet zero.
    private final int[] received=new int[PacketRepair.HISTORY];
    private final TreeMap<Integer,byte[]> frames=new TreeMap<>();
    private int next=-1;
    private volatile boolean closed;
    volatile int volume;
    private Thread renderer;

    IncomingAudio(SecretKey key,String transcript,InetAddress host,int volume,String ownName)throws Exception{
        this.host=host;this.transcript=transcript;this.volume=volume;
        player=new PlayerChannel(key,transcript,false);
        names=ownName==null?null:new PlayerChannel.Names(key,transcript,false,ownName);
        aes=new SecretKeySpec(SecureLink.mac(key,"enc|"+transcript),"AES");
        mac.init(new SecretKeySpec(SecureLink.mac(key,"mac|"+transcript),"HmacSHA256"));
    }
    private boolean verified(byte[] data,int length)throws Exception{
        mac.update(data,0,length);mac.doFinal(digest,0);
        int diff=0;for(int i=0;i<16;i++)diff|=digest[i]^data[length+i];
        return diff==0;
    }
    byte[] reply(byte type,int sequence)throws Exception{
        byte[] response=new byte[21];
        ByteBuffer.wrap(response).put(type).putInt(sequence);
        mac.update(response,0,5);mac.doFinal(digest,0);
        System.arraycopy(digest,0,response,5,16);return response;
    }
    boolean acceptProbe(byte[] packet,int n)throws Exception{
        if(n<=probe || !verified(packet,5))return false;
        probe=n;lastSeen=SystemClock.elapsedRealtime();return true;
    }
    private final PacketRepair.Decoder repair=new PacketRepair.Decoder(1);
    private final PacketRepair.Decoder interleaved=new PacketRepair.Decoder(PacketRepair.STRIDE);
    private volatile long repairedInTime;
    private volatile boolean gotParity;
    private boolean useInterleaving;
    byte[] requestMissing()throws Exception{
        if(!gotParity || firstMissing>=highest)return null;
        long now=SystemClock.elapsedRealtime();
        if(now<nextRequestAt)return null;
        int first;
        synchronized(frames){first=Math.max(next,firstMissing);}
        int retryMs=reserveFrames==START_FRAMES?35:REPAIR_MARGIN_MS;
        int base=-1,mask=0,count=0;
        for(int number=first;number<highest;number++){
            if(base>=0 && number-base>=32)break;
            int index=number%PacketRepair.HISTORY;
            if(received[index]==number+1)continue;
            if(requested[index]!=number+1)attempts[index]=0;
            else if(attempts[index]>=PacketRepair.MAX_REPEATS || now-lastRequest[index]<retryMs)continue;
            if(base<0)base=number;
            requested[index]=number+1;
            attempts[index]++;
            lastRequest[index]=now;
            mask|=1<<(number-base);
            if(++count==PacketRepair.REQUEST_LIMIT)break;
        }
        if(base<0)return null;
        nextRequestAt=now+8;
        byte[] request=new byte[25];
        ByteBuffer.wrap(request).put((byte)78).putInt(base).putInt(mask);
        mac.update(request,0,9);mac.doFinal(digest,0);
        System.arraycopy(digest,0,request,9,16);
        return request;
    }
    boolean needsCapability(){return !gotParity;}
    boolean acceptParity(byte[] packet,int base)throws Exception{
        int magic=ByteBuffer.wrap(packet).getInt();
        boolean striped=magic==PacketRepair.INTERLEAVED_MAGIC;
        if(!striped && magic!=PacketRepair.MAGIC)return false;
        int stride=striped?PacketRepair.STRIDE:1;
        if(base<0 || (base/stride)%PacketRepair.GROUP!=0 || (long)highest-base>=PacketRepair.HISTORY ||
                !verified(packet,PacketRepair.SIGNED_BYTES))return false;
        gotParity=true;
        if(striped)useInterleaving=true;
        recover((striped?interleaved:repair).add(base,packet,true));
        return true;
    }
    private void recover(PacketRepair.Decoder.Slot slot)throws Exception{
        if(slot==null)return;
        int n=slot.missing;
        if(n>=0 && ByteBuffer.wrap(slot.bytes).getInt(12)==n)accept(slot.bytes,n,true);
    }
    boolean accept(byte[] packet,int n)throws Exception{return accept(packet,n,false);}
    private boolean accept(byte[] packet,int n,boolean restored)throws Exception{
        if(closed || n<0 || n==Integer.MAX_VALUE)return false;
        int index=n%PacketRepair.HISTORY;
        if(highest-n>=PacketRepair.HISTORY || received[index]==n+1 || !verified(packet,976))return false;
        if(firstMissing<0)firstMissing=n;
        received[index]=n+1;
        highest=Math.max(highest,n);
        firstMissing=Math.max(firstMissing,highest-PacketRepair.HISTORY+1);
        while(firstMissing<=highest && received[firstMissing%PacketRepair.HISTORY]==firstMissing+1)firstMissing++;
        System.arraycopy(packet,12,iv,0,4);
        cipher.init(Cipher.DECRYPT_MODE,aes,new IvParameterSpec(iv));
        byte[] pcm=cipher.doFinal(packet,16,960);
        long arrival=SystemClock.elapsedRealtime();
        if(!restored)recordArrival(packet,n,arrival);
        lastSeen=lastAudio=arrival;
        for(byte sample:pcm){
            if(sample!=0){lastSignal=lastAudio;break;}
        }
        if(!restored){
            if(!useInterleaving)recover(repair.add(n,packet,false));
            if(!gotParity || useInterleaving)recover(interleaved.add(n,packet,false));
        }
        synchronized(frames){
            if(next>=0 && n<next){if(!restored)tooLateFrames++;return true;}
            if(restored)repairedInTime++;
            else if(requested[index]==n+1)requestedInTime++;
            frames.put(n,pcm);
            int oldest=next<0?frames.firstKey():next;
            // Leave room for a delayed train of packets and its retransmissions.
            if(frames.lastKey()-oldest>=PacketRepair.HISTORY){
                resumeAt(frames.ceilingKey(frames.lastKey()-reserveFrames+1));
            }
            if(renderer==null){renderer=new Thread(this::play,"Incoming audio");renderer.start();}
            frames.notifyAll();
        }
        return true;
    }
    // Called with frames locked. Never synthesize silence for an interval already skipped.
    private void resumeAt(int number){
        int oldest=next<0?frames.firstKey():next;
        skippedFrames+=number-oldest;
        frames.headMap(number).clear();
        next=number;
    }
    private static int pendingMs(AudioTrack track,int submittedSamples){
        // The playback head wraps at 32 bits. Subtraction remains valid for our short queue.
        return Math.max(0,submittedSamples-track.getPlaybackHeadPosition())/SAMPLES_PER_MS;
    }
    // Let a quiet break between songs absorb the extra delay. Never trim playing music.
    private void trimSilence(int deviceMs){
        int keep=Math.max(1,START_FRAMES-deviceMs/FRAME_MS);
        while(frames.size()>keep && frames.firstKey()==next){
            for(byte sample:frames.get(next))if(sample!=0)return;
            frames.remove(next++);
        }
        if(frames.size()<=keep)reserveFrames=START_FRAMES;
    }
    volatile int restarts;
    private void play(){
        while(!closed){
            try{
                render();
            }catch(Exception e){
                if(closed)return;
                playbackError=e.toString();
                android.util.Log.w("AudioDelivery","Restarting incoming playback",e);
                restarts++;
                SystemClock.sleep(350);
                synchronized(frames){frames.clear();next=-1;}
            }
        }
    }
    private void render()throws Exception{
        AudioTrack track=null;
        try{
            Process.setThreadPriority(Process.THREAD_PRIORITY_AUDIO);
            int channels=AudioFormat.CHANNEL_OUT_STEREO, encoding=AudioFormat.ENCODING_PCM_16BIT;
            int min=AudioTrack.getMinBufferSize(48000,channels,encoding);
            track=new AudioTrack.Builder().setAudioAttributes(new AudioAttributes.Builder()
                .setUsage(AudioAttributes.USAGE_MEDIA).setContentType(AudioAttributes.CONTENT_TYPE_MUSIC)
                .setAllowedCapturePolicy(AudioAttributes.ALLOW_CAPTURE_BY_NONE).build())
                .setAudioFormat(new AudioFormat.Builder().setSampleRate(48000).setChannelMask(channels).setEncoding(encoding).build())
                .setBufferSizeInBytes(Math.max(OUTPUT_FRAMES*960,min)).setTransferMode(AudioTrack.MODE_STREAM).build();
            byte[] substitute=new byte[960],previous=null;
            int previousNumber=-1;
            boolean started=false,prime=true;
            int level=-1;
            int priorUnderruns=outputUnderruns;
            long nextReport=0,repairDeadline=0,lastRefill=0;
            int lastHead=0,submittedSamples=0;
            playbackError="";lastPlayback=0;
            while(!closed){
                byte[] frame,following=null;
                int number;
                synchronized(frames){
                    if(!prime && frames.isEmpty()){
                        // Android keeps playing the samples already written while we wait.
                        long lastPacket=lastAudio;
                        long emptyAt=SystemClock.elapsedRealtime()+pendingMs(track,submittedSamples);
                        while(!closed && frames.isEmpty())frames.wait();
                        if(closed)break;
                        long now=SystemClock.elapsedRealtime();
                        if(now>=emptyAt && (pendingMs(track,submittedSamples)==0 || now-emptyAt>=FRAME_MS)){
                            refills++;
                            lastRefill=now;
                            long gap=now-lastPacket;
                            int margin=gotParity && !frames.containsKey(next)?REPAIR_MARGIN_MS:20;
                            int target=(int)Math.min(MAX_RESERVE,(gap+margin+FRAME_MS-1)/FRAME_MS);
                            reserveFrames=gap>1000?START_FRAMES:Math.min(MAX_RESERVE,Math.max(reserveFrames+4,target));
                            prime=true;
                            repairDeadline=now+REPAIR_MARGIN_MS;
                        }
                    }
                    if(prime){
                        // Limit startup time even when some packets never arrive.
                        while(!closed && frames.size()<reserveFrames){
                            if(!frames.isEmpty() && frames.lastKey()-frames.firstKey()>=reserveFrames+3)break;
                            frames.wait();
                        }
                        if(closed)break;
                        // A burst can fill the queue before the first requested packet arrives.
                        while(!closed && next>=0 && !frames.containsKey(next)){
                            long left=repairDeadline-SystemClock.elapsedRealtime();
                            if(left<=0)break;
                            frames.wait(left);
                        }
                        if(closed)break;
                        resumeAt(frames.firstKey());
                        prime=false;
                    }
                    if(!frames.containsKey(next)){
                        // Only wait inside audio already submitted to the device.
                        int expected=next;
                        int spareMs=Math.min(REPAIR_MARGIN_MS,pendingMs(track,submittedSamples)-12);
                        long deadline=SystemClock.elapsedRealtime()+spareMs;
                        while(!closed && next==expected && !frames.containsKey(expected)){
                            long left=deadline-SystemClock.elapsedRealtime();
                            if(left<=0)break;
                            frames.wait(left);
                        }
                        if(closed)break;
                        if(next!=expected)continue;
                        if(frames.containsKey(expected))recoveredFrames++;
                    }
                    number=next++;
                    frame=frames.remove(number);
                    if(frame==null){
                        missingPlaybackFrames++;
                        following=frames.get(next);
                    }
                }
                if(frame==null){
                    conceal(substitute,previousNumber==number-1?previous:null,following);
                    previous=null;
                    frame=substitute;
                }else{
                    previous=frame;
                    previousNumber=number;
                }
                int current=volume;
                if(level!=current){track.setVolume(current/100f);level=current;}
                int offset=0;long lastWrite=SystemClock.elapsedRealtime();
                while(!closed && offset<frame.length){
                    int wrote=track.write(frame,offset,frame.length-offset,AudioTrack.WRITE_NON_BLOCKING);
                    if(wrote==0){
                        if(!started){track.play();started=true;}
                        if(SystemClock.elapsedRealtime()-lastWrite>2000)throw new IllegalStateException("Аудиовыход не принимает данные");
                        SystemClock.sleep(3);continue;
                    }
                    if(wrote<0)throw new IllegalStateException("AudioTrack "+wrote);
                    offset+=wrote;lastWrite=SystemClock.elapsedRealtime();
                }
                submittedSamples+=offset/4;
                if(!started && submittedSamples>=OUTPUT_FRAMES*FRAME_MS*SAMPLES_PER_MS){
                    track.play();
                    started=true;
                }
                long now=SystemClock.elapsedRealtime();
                if(now>=nextReport){
                    outputUnderruns=priorUnderruns+track.getUnderrunCount();
                    int head=track.getPlaybackHeadPosition();
                    synchronized(frames){
                        int deviceMs=Math.max(0,submittedSamples-head)/SAMPLES_PER_MS;
                        if(reserveFrames>START_FRAMES && now-lastRefill>30000 && now-lastSignal>1000)
                            trimSilence(deviceMs);
                        queuedMs=frames.size()*FRAME_MS+deviceMs;
                    }
                    if(head!=lastHead)lastPlayback=now;
                    lastHead=head;nextReport=now+500;
                    output=outputName(track.getRoutedDevice());
                }
            }
        }finally{if(track!=null)track.release();}
    }
    // Mirror adjacent stereo samples into a missing frame and crossfade between them.
    // Missing neighbours contribute silence, so a burst of losses fades out and back in.
    static void conceal(byte[] out,byte[] before,byte[] after){
        if(before==null && after==null){java.util.Arrays.fill(out,(byte)0);return;}
        int last=out.length/4-1;
        for(int i=0;i<=last;i++){
            int src=(last-i)*4;
            for(int channel=0;channel<4;channel+=2){
                int pos=src+channel;
                int a=before==null?0:(before[pos]&255) | (before[pos+1]<<8);
                int b=after==null?0:(after[pos]&255) | (after[pos+1]<<8);
                int sample=(a*(last-i)+b*i)/last;
                int dst=i*4+channel;
                out[dst]=(byte)sample;
                out[dst+1]=(byte)(sample>>8);
            }
        }
    }
    boolean failed(){return closed;}
    public void close(){synchronized(frames){closed=true;frames.clear();frames.notifyAll();}}
}
