package local.audiodelivery;

import local.audiodelivery.PlayerChannel.Command;
import local.audiodelivery.PlayerChannel.Track;

/** Owned by the player thread. Only the last target of a scrub is actionable. */
final class PlayerSeek {
    private Command pending;
    private long due,expires;
    private Command checking;
    private Track before;
    private boolean repeated;
    private long sent;
    private String status="—";
    private static final long CHECK_MS=750, LIMIT_MS=1500;

    String status(){return status;}
    long refreshAfter(long now){
        return checking==null?2000:Math.max(1,sent+CHECK_MS-now);
    }

    long offer(Command cmd,Track published,long now,long nextAction){
        if(cmd.action!='S' || !published.fresh(now) || !published.allows(cmd))return -1;
        clear();
        pending=cmd;
        status="получена";
        due=Math.max(now+60,nextAction);
        expires=now+1000;
        return due-now;
    }

    Command take(Track published,Track current,long now){
        if(pending!=null){
            if(now<due)return null;
            Command cmd=pending;
            pending=null;
            if(now<expires && published.fresh(now) && published.allows(cmd) && current.allows(cmd))return cmd;
            status="устарела";
            return null;
        }
        if(checking==null)return null;
        if(!published.fresh(now) || !published.allows(checking) || !current.allows(checking)){
            clear();
            return null;
        }
        long age=now-sent;
        long fromTarget=(long)current.position-checking.value;
        if(fromTarget>=-700 && fromTarget<=700+(current.has(PlayerChannel.PLAYING)?Math.min(age,LIMIT_MS):0)){
            finish(repeated?"подтверждена после повтора":"подтверждена");
            return null;
        }
        // A local seek, pause or track change must always win. Allow a short
        // reporting lag, but never start an old seek again after buffering.
        if(age>LIMIT_MS || current.has(PlayerChannel.PLAYING)!=before.has(PlayerChannel.PLAYING)
                || Math.abs((long)current.position-before.at(now))>900){
            finish("позиция изменилась");
            return null;
        }
        if(age<CHECK_MS)return null;
        if(repeated || Math.abs((long)before.at(now)-checking.value)<2000){
            finish("нет подтверждения");
            return null;
        }
        // Exactly one local retry, and only on the original timeline. The
        // caller rechecks permissions and the live transport before applying.
        Command retry=checking;
        checking=null;
        repeated=true;
        return retry;
    }

    void applied(Command cmd,Track prior,long now){
        checking=cmd;
        before=prior;
        sent=now;
        status=repeated?"повтор отправлен":"ждём плеер";
    }

    void failed(){finish("ошибка плеера");}

    private void finish(String result){
        pending=checking=null;
        before=null;
        repeated=false;
        status=result;
    }

    void clear(){finish("—");}
}
