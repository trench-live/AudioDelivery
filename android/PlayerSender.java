package local.audiodelivery;

import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.media.MediaMetadata;
import android.media.session.MediaController;
import android.media.session.MediaSessionManager;
import android.media.session.PlaybackState;
import android.os.Handler;
import android.os.HandlerThread;
import android.os.SystemClock;
import java.util.Objects;
import local.audiodelivery.PlayerChannel.*;

/**
 * All MediaSession calls and metadata sends run on a dedicated looper. The
 * recorder, replies and heartbeat workers never wait for the media player.
 */
final class PlayerSender implements SharedPreferences.OnSharedPreferenceChangeListener {
    private final Stream service;
    private final SharedPreferences preferences;
    private final String share,control;
    private final HandlerThread thread=new HandlerThread("Player information");
    private final Handler worker;
    private volatile boolean closed;
    private Stream.Transport connection;
    private MediaController player;
    private Track published=Track.NONE;
    private String item,app;
    private int version;
    private boolean controls;
    private long nextAction;
    private final PlayerSeek seek=new PlayerSeek();
    private final Runnable seekReady=()->update(null,null);
    private final Runnable refresh=()->update(null,null);
    private final Runnable changedRefresh=()->update(null,null);
    private final MediaController.Callback callback=new MediaController.Callback(){
        @Override public void onMetadataChanged(MediaMetadata ignored){changed();}
        @Override public void onPlaybackStateChanged(PlaybackState ignored){changed();}
        @Override public void onSessionDestroyed(){changed();}
    };

    PlayerSender(Stream service,String link){
        this.service=service;
        preferences=service.getSharedPreferences("audio",0);
        share="share."+link;control="controls."+link;
        thread.start();worker=new Handler(thread.getLooper());
        preferences.registerOnSharedPreferenceChangeListener(this);
    }

    public void onSharedPreferenceChanged(SharedPreferences prefs,String key){
        if(!closed && (share.equals(key) || control.equals(key))){
            worker.post(()->{
                // Invalidate commands captured before any permission change,
                // including a quick off/on while the player stays the same.
                clearSeek();
                item=null;
                update(null,null);
            });
        }
    }

    void changed(){
        if(closed)return;
        if(!worker.hasCallbacks(changedRefresh))worker.postDelayed(changedRefresh,125);
    }

    void command(Stream.Transport from,Command cmd){
        if(!closed && cmd!=null)worker.post(()->{
            if(closed || from!=connection || from!=service.liveTransport())return;
            if(cmd.action=='S'){
                // A slider can deliver two values less than 120 ms apart.
                // Wait out the rate limit without losing the release position.
                long delay=seek.offer(cmd,published,SystemClock.elapsedRealtime(),nextAction);
                if(delay<0)return;
                Stream.lastSeek=seek.status();
                worker.removeCallbacks(seekReady);
                worker.postDelayed(seekReady,delay);
            }else{
                clearSeek();
                update(from,cmd);
            }
        });
    }

    private void clearSeek(){
        worker.removeCallbacks(seekReady);
        seek.clear();
        Stream.lastSeek=seek.status();
    }

    void close(){
        closed=true;
        preferences.unregisterOnSharedPreferenceChangeListener(this);
        worker.removeCallbacksAndMessages(null);
        worker.post(()->{watch(null);thread.quitSafely();});
    }

    private boolean same(MediaController a,MediaController b){
        return a!=null && b!=null && a.getSessionToken().equals(b.getSessionToken());
    }

    private void watch(MediaController controller){
        if(same(player,controller))return;
        if(player!=null)try{player.unregisterCallback(callback);}catch(RuntimeException ignored){}
        player=controller;
        if(player!=null){
            app=appName(player.getPackageName());
            player.registerCallback(callback,worker);
        }
    }

    // Never choose between two mixed players. A paused session is eligible
    // only if we actually observed it playing on this connection.
    private MediaController choose(){
        MediaController active=null,paused=null;
        MediaSessionManager manager=service.getSystemService(MediaSessionManager.class);
        for(MediaController c:manager.getActiveSessions(PlayerAccess.component(service))){
            MediaController.PlaybackInfo info=c.getPlaybackInfo();
            if(info==null || info.getPlaybackType()!=MediaController.PlaybackInfo.PLAYBACK_TYPE_LOCAL)continue;
            PlaybackState state=c.getPlaybackState();if(state==null)continue;
            if(state.getState()==PlaybackState.STATE_PLAYING){
                if(active!=null)return null;
                active=c;
            }else if((state.getState()==PlaybackState.STATE_PAUSED ||
                state.getState()==PlaybackState.STATE_BUFFERING) && same(player,c))paused=c;
        }
        return active==null?paused:active;
    }

    private String appName(String name){
        if(name==null)return "";
        switch(name){
            case "ru.yandex.music":return "Яндекс Музыка";
            case "com.google.android.youtube":return "YouTube";
            case "com.google.android.apps.youtube.music":return "YouTube Music";
            case "com.spotify.music":return "Spotify";
            case "com.soundcloud.android":return "SoundCloud";
        }
        try{
            PackageManager pm=service.getPackageManager();
            CharSequence label=pm.getApplicationLabel(pm.getApplicationInfo(name,0));
            if(label!=null && !name.contentEquals(label))return label.toString();
        }catch(PackageManager.NameNotFoundException|RuntimeException ignored){}
        return "";
    }

    private static String text(MediaMetadata data,String name,String fallback){
        if(data==null)return "";
        String value=data.getString(name);
        if(value==null || value.trim().isEmpty())value=data.getString(fallback);
        return value==null?"":value;
    }

    private static int bounded(long n){return (int)Math.max(0,Math.min(n,Integer.MAX_VALUE));}

    private Track sample(boolean allow){
        MediaController current=choose();
        if(current==null){watch(null);return Track.NONE;}
        boolean switched=!same(player,current);
        watch(current);
        PlaybackState state=current.getPlaybackState();
        // Keep watching the same player while a seek briefly buffers. Never
        // authorize a command during that transition or expose another item.
        if(!switched && state!=null && state.getState()==PlaybackState.STATE_BUFFERING)return null;
        if(state==null || (state.getState()!=PlaybackState.STATE_PLAYING &&
                state.getState()!=PlaybackState.STATE_PAUSED))return Track.NONE;
        MediaMetadata data=current.getMetadata();
        String title=text(data,MediaMetadata.METADATA_KEY_TITLE,MediaMetadata.METADATA_KEY_DISPLAY_TITLE);
        String artist=text(data,MediaMetadata.METADATA_KEY_ARTIST,MediaMetadata.METADATA_KEY_ALBUM_ARTIST);
        int duration=data==null?0:bounded(data.getLong(MediaMetadata.METADATA_KEY_DURATION));
        String mediaId=state.getActiveQueueItemId()+"|"+(data==null?"":data.getString(MediaMetadata.METADATA_KEY_MEDIA_ID));
        boolean playing=state.getState()==PlaybackState.STATE_PLAYING;
        int flags=playing?PlayerChannel.PLAYING:0;
        long actions=state.getActions();
        if(allow){
            if(!playing && (actions&(PlaybackState.ACTION_PLAY|PlaybackState.ACTION_PLAY_PAUSE))!=0)flags|=PlayerChannel.PLAY;
            if(playing && (actions&(PlaybackState.ACTION_PAUSE|PlaybackState.ACTION_PLAY_PAUSE))!=0)flags|=PlayerChannel.PAUSE;
            if((actions&PlaybackState.ACTION_SKIP_TO_PREVIOUS)!=0)flags|=PlayerChannel.PREVIOUS;
            if((actions&PlaybackState.ACTION_SKIP_TO_NEXT)!=0)flags|=PlayerChannel.NEXT;
            if((actions&PlaybackState.ACTION_SEEK_TO)!=0 && duration>0 && state.getPosition()>=0)flags|=PlayerChannel.SEEK;
        }
        long now=SystemClock.elapsedRealtime();
        long position=bounded(state.getPosition());
        if(playing && state.getLastPositionUpdateTime()>0 && state.getPosition()>=0){
            float speed=state.getPlaybackSpeed();
            if(speed>0 && speed<=16)position+=(long)(Math.max(0,now-state.getLastPositionUpdateTime())*speed);
        }
        Track result=new Track(version,flags,bounded(position),duration,title,artist,app,now);
        if(switched || published.id==0 || !result.sameContent(published) || !Objects.equals(mediaId,item) || allow!=controls){
            version=version==Integer.MAX_VALUE?1:version+1;
            item=mediaId;controls=allow;
            result=new Track(version,flags,result.position,duration,title,artist,app,now);
        }
        return result;
    }

    private void apply(Command cmd){
        MediaController.TransportControls remote=player.getTransportControls();
        switch(cmd.action){
            case 'P':remote.play();break;
            case 'A':remote.pause();break;
            case 'B':remote.skipToPrevious();break;
            case 'N':remote.skipToNext();break;
            case 'S':remote.seekTo(cmd.value);break;
        }
    }

    private void update(Stream.Transport from,Command cmd){
        if(closed)return;
        Stream.Transport live=service.liveTransport();
        if(from!=null && from!=live)return;
        worker.removeCallbacks(refresh);
        if(connection!=live){
            clearSeek();
            watch(null);published=Track.NONE;connection=live;
        }
        if(live==null)return;
        boolean shareNow=preferences.getBoolean(share,false);
        boolean allow=shareNow && preferences.getBoolean(control,false);
        Track next=Track.NONE;
        try{
            if(shareNow && PlayerAccess.allowed(service))next=sample(allow);
            else watch(null);
        }catch(RuntimeException unavailable){watch(null);}
        long now=SystemClock.elapsedRealtime();
        if(closed || live!=service.liveTransport())return;
        if(next==null){
            if(item!=null && allow==controls && published.fresh(now)){
                worker.postDelayed(refresh,150);
                return;
            }
            next=Track.NONE;
        }
        if(cmd==null){
            cmd=seek.take(published,next,now);
            Stream.lastSeek=seek.status();
        }
        if(cmd!=null && allow && published.fresh(now) && published.allows(cmd) && next.allows(cmd)
                && now>=nextAction && preferences.getBoolean(control,false) && preferences.getBoolean(share,false)){
            worker.removeCallbacks(seekReady);
            nextAction=now+120;
            try{
                apply(cmd);
                if(cmd.action=='S')seek.applied(cmd,next,now);
            }catch(RuntimeException unavailable){
                if(cmd.action=='S')seek.failed();
            }
            Stream.lastSeek=seek.status();
            worker.postDelayed(refresh,180);
            return;
        }
        // Revocation and a disappearing player clear any previously shared title.
        if(next.id!=0 || published.id!=0){
            try{
                if(next.id==0 || (preferences.getBoolean(share,false) && allow==preferences.getBoolean(control,false))){
                    live.send(live.link.player.metadata(next));
                    published=next;
                }
            }catch(Exception ignored){} // Best effort, refreshed independently of audio.
        }
        if(shareNow && !closed)worker.postDelayed(refresh,seek.refreshAfter(now));
    }
}
