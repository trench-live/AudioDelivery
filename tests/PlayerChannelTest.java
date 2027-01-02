package local.audiodelivery;

import java.util.Base64;
import javax.crypto.spec.SecretKeySpec;
import local.audiodelivery.PlayerChannel.Command;
import local.audiodelivery.PlayerChannel.Track;

/** Run on a JVM, including the shared Windows / Swift interoperability fixtures. */
public final class PlayerChannelTest {
    private static void check(boolean test){if(!test)throw new AssertionError();}
    public static void main(String[] args) throws Exception {
        byte[] raw=new byte[32];for(int i=0;i<32;i++)raw[i]=(byte)i;
        SecretKeySpec key=new SecretKeySpec(raw,"HmacSHA256");
        PlayerChannel sender=new PlayerChannel(key,"media-test",true);
        PlayerChannel receiver=new PlayerChannel(key,"media-test",false);
        byte[] metadata=Base64.getDecoder().decode("QURNNQAAAAEAAQIDBAUGBwgJCgsMDQ4PvwRmprEjwUZducgsJtzQkaPSQjod/TeZ2tnQjaHtUqcYueJ43A5VL6QtHqDGheDLw5F+Z8+DLJZhhiDHM+wqTsIXJWSf5rhi+vbzZM3Yd74=");
        byte[] command=Base64.getDecoder().decode("QURDNQAAAAEAAQIDBAUGBwgJCgsMDQ4PBGreEmvKBDI2XhmstCPX6/lk5iJ85RpHflxjli/ewLI=");
        check(sender.receiveTrack(metadata,metadata.length,0)==null);
        check(new PlayerChannel(key,"other session",false).receiveTrack(metadata,metadata.length,0)==null);
        for(int i=0;i<metadata.length;i++){
            byte[] bad=metadata.clone();bad[i]^=1;check(receiver.receiveTrack(bad,bad.length,0)==null);
        }
        check(receiver.receiveTrack(metadata,metadata.length-1,0)==null);
        Track track=receiver.receiveTrack(metadata,metadata.length,10);
        check(track.id==7 && track.flags==61 && track.title.equals("Тест | 🎧") && track.artist.equals("Artist") && track.app.equals("Player"));
        check(track.duration==180000 && track.position==12000 && track.at(2010)==14000 && track.at(999999)==180000);
        check(track.fresh(6009) && !track.fresh(6010));
        check(receiver.receiveTrack(metadata,metadata.length,11)==null);
        for(int i=0;i<command.length;i++){
            byte[] bad=command.clone();bad[i]^=1;check(sender.receiveCommand(bad,bad.length)==null);
        }
        Command seek=sender.receiveCommand(command,command.length);
        check(seek.id==7 && seek.action=='S' && seek.value==34000 && track.allows(seek));
        check(sender.receiveCommand(command,command.length)==null);
        check(!track.allows(new Command(7,'S',180001)) && !track.allows(new Command(8,'A',0)));
        check(!track.allows(new Command(7,'P',0)) && !track.allows(new Command(7,'A',1)));
        check(track.allows(new Command(7,'A',0)) && track.allows(new Command(7,'B',0)) && track.allows(new Command(7,'N',0)));
        Track paused=new Track(1,2,900,9000,"  Песня\n2","🧑‍🎤","Player",30);
        check(paused.at(900)==900 && paused.title.equals("Песня 2") && paused.allows(new Command(1,'P',0)));
        check(!paused.allows(new Command(1,'A',0)) && !paused.allows(new Command(1,'S',10)));
        check(PlayerChannel.clean("/sdcard/Music/a.mp3",320).isEmpty());
        check(PlayerChannel.clean("a🎧!",4).equals("a") && PlayerChannel.clean("a🎧!",5).equals("a🎧"));
        String filled=new String(new char[500]).replace('\0','d');
        Track large=new Track(2147483647,63,2147483647,2147483647,filled,filled,filled,1);
        sender.metadata(large); // consume counter already used for the fixed fixture
        byte[] packet=sender.metadata(large);
        check(packet.length<=952);
        Track got=receiver.receiveTrack(packet,packet.length,55);
        check(got.id==large.id && got.sameContent(large));
        byte[] old=sender.metadata(paused),latest=sender.metadata(track);
        check(receiver.receiveTrack(latest,latest.length,90).sameContent(track));
        check(receiver.receiveTrack(old,old.length,120)==null);
        byte[] empty=sender.metadata(Track.NONE);
        check(receiver.receiveTrack(empty,empty.length,150)==Track.NONE);
        receiver.command(seek);
        for(char action:"PABNS".toCharArray()){
            byte[] next=receiver.command(new Command(42,action,action=='S'?15000:0));
            Command read=sender.receiveCommand(next,next.length);
            check(read!=null && read.id==42 && read.action==action && read.value==(action=='S'?15000:0));
            check(sender.receiveCommand(next,next.length)==null);
        }
        byte[] invalid=receiver.command(new Command(42,'?',0));
        check(sender.receiveCommand(invalid,invalid.length)==null);
        System.out.println("PASS: cross-platform player metadata, command authorization, timing, tamper, session and replay handling.");
    }
}
