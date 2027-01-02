package local.audiodelivery;

import local.audiodelivery.PlayerChannel.Command;
import local.audiodelivery.PlayerChannel.Track;

/** Run with PlayerChannel.java and PlayerSeek.java on a JVM. */
public final class PlayerSeekTest {
    private static void check(boolean ok){if(!ok)throw new AssertionError();}
    private static Track sample(int flags,int position,long now){
        return new Track(7,flags,position,180000,"Song","Artist","Player",now);
    }
    public static void main(String[] args){
        Track track=new Track(7,33,9000,180000,"Song","Artist","Player",1000);
        Track another=new Track(8,33,9000,180000,"Other","Artist","Player",1000);
        Track revoked=new Track(7,1,9000,180000,"Song","Artist","Player",1000);
        Command initial=new Command(7,'S',10000), release=new Command(7,'S',77000);
        PlayerSeek seek=new PlayerSeek();

        // A setter fires just before the slider finishes editing. A periodic
        // player update during that gesture must not commit the first value.
        check(seek.offer(initial,track,1000,0)==60);
        check(seek.offer(release,track,1030,0)==60);
        check(seek.take(track,track,1060)==null);
        check(seek.take(track,track,1090)==release);
        check(seek.take(track,track,1091)==null);

        // A second drag ends while the first command is still rate-limited.
        check(seek.offer(initial,track,1100,1210)==110);
        check(seek.take(track,track,1209)==null);
        check(seek.take(track,track,1210)==initial);

        check(seek.offer(release,track,1300,0)==60);
        check(seek.offer(new Command(7,'S',180001),track,1310,0)<0);
        check(seek.take(track,track,1650)==release); // Brief buffering.
        check(seek.offer(release,track,1700,0)==60);
        check(seek.take(track,track,2700)==null); // Long stall.
        check(seek.offer(release,track,2800,0)==60);
        check(seek.take(track,another,2860)==null);
        check(seek.offer(release,track,2900,0)==60);
        check(seek.take(track,revoked,2960)==null);
        check(seek.offer(release,track,3000,0)==60);
        seek.clear();
        check(seek.take(track,track,3060)==null);
        check(seek.offer(release,track,7000,0)<0);
        // A delayed player confirmation wins, even before the verification timer.
        seek.applied(release,track,1000);
        check(seek.take(track,sample(33,9180,1180),1180)==null);
        check(seek.refreshAfter(1180)==570);
        check(seek.take(track,sample(33,77100,1540),1540)==null);
        check(seek.refreshAfter(1540)==2000);
        check(seek.take(track,track,1750)==null);

        // A player which stayed on the original timeline gets just one retry.
        seek.applied(release,track,1000);
        Track unchanged=sample(33,9750,1750);
        check(seek.take(track,unchanged,1750)==release);
        seek.applied(release,unchanged,1750);
        check(seek.take(unchanged,sample(33,10500,2500),2500)==null);
        check(seek.refreshAfter(2500)==2000);

        // A new command, local scrub, pause, revoked permission, changed track,
        // or a long buffering stall must all cancel a stale retry.
        for(Track changed:new Track[]{sample(33,33000,1500),sample(32,9400,1500),revoked,another}){
            seek.applied(release,track,1000);
            check(seek.take(track,changed,1500)==null);
            check(seek.take(track,unchanged,1750)==null);
        }
        seek.applied(release,track,1000);
        check(seek.take(track,sample(33,11000,3000),3000)==null);
        seek.applied(release,track,1000);
        check(seek.offer(initial,track,1700,0)==60);
        check(seek.take(track,unchanged,1750)==null);
        check(seek.take(track,unchanged,1760)==initial);
        Track paused=sample(32,9000,1000);
        seek.applied(release,paused,1000);
        check(seek.take(paused,paused,1750)==release);
        seek.applied(release,paused,1750);
        check(seek.take(paused,sample(32,77000,2100),2100)==null);
        check(seek.refreshAfter(2100)==2000);
        System.out.println("PASS: latest seek, confirmation, bounded retry, buffering, track and permission changes.");
    }
}
