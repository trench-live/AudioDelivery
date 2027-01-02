package local.audiodelivery;

import android.view.Gravity;
import android.view.View;
import android.widget.*;
import java.util.Locale;
import local.audiodelivery.PlayerChannel.Track;

/** One card per paired source. Keep sliders and expansion state alive across refreshes. */
final class SourceCard {
    final LinearLayout root,header;
    private final Main owner;
    private final PlayerStyle ui;
    private final String id;
    private final TextView label;
    private final ImageButton menu;
    private final Devices stored;
    private final LinearLayout summary,controls,timeline,actions;
    private final TextView subtitle,details,app,elapsed,total,level;
    private final SeekBar position,volume;
    private final ImageButton disclosure,previous,next,toggle;
    private boolean expanded=true,dragging;
    private long previewUntil;
    private int displayedSecond=-1;
    private IncomingAudio stream;
    private Track track=Track.NONE;
    private int seekTrack;
    private boolean paused;

    SourceCard(Main owner,Devices stored,String id,String name,ReceiverPanel panel){
        this.owner=owner;this.stored=stored;this.id=id;ui=owner.ui;
        root=ui.card();
        header=ui.row();
        ui.leading(header,R.drawable.ic_speaker);
        LinearLayout title=ui.column();
        label=ui.shortText(name,17,true);ui.add(title,label,0);
        subtitle=ui.shortText("",13,false);ui.add(title,subtitle,2);
        ui.flex(header,title);
        menu=ui.icon(R.drawable.ic_more,"Настройки источника "+name,false);
        menu.setOnClickListener(v->{
            DeviceMenu popup=new DeviceMenu(owner,menu);
            popup.add("Переименовать",R.drawable.ic_edit,()->owner.rename(stored,id));
            panel.addMoveActions(this,popup);
            popup.add("Забыть устройство",R.drawable.ic_trash,this::forget);
            popup.show();
        });
        header.addView(menu);ui.add(root,header,0);
        summary=ui.row();summary.setMinimumHeight(ui.dp(40));
        LinearLayout metadata=ui.column();
        details=ui.text("",15,false);details.setMaxLines(2);
        details.setEllipsize(android.text.TextUtils.TruncateAt.END);ui.add(metadata,details,0);
        app=ui.shortText("",13,false);ui.add(metadata,app,2);
        ui.flex(summary,metadata);
        disclosure=ui.icon(R.drawable.ic_down,"Показать плеер",false);
        disclosure.setRotation(expanded?180:0);
        disclosure.setOnClickListener(v->expand());summary.addView(disclosure);
        summary.setOnClickListener(v->expand());ui.add(root,summary,6);

        controls=ui.column();timeline=ui.column();
        position=ui.slider("Позиция воспроизведения",10000);
        position.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener(){
            public void onStartTrackingTouch(SeekBar s){dragging=true;seekTrack=track.id;}
            public void onStopTrackingTouch(SeekBar s){
                dragging=false;
                if(seekTrack==track.id){
                    previewUntil=android.os.SystemClock.elapsedRealtime()+1000;
                    send('S',toMillis(s.getProgress()));
                }
            }
            public void onProgressChanged(SeekBar s,int value,boolean user){
                if(!user)return;
                int ms=toMillis(value);displayedSecond=-1;elapsed.setText(clock(ms));
                if(!dragging)send('S',ms); // Accessibility and keyboard events.
            }
        });
        ui.add(timeline,position,0);
        LinearLayout captions=ui.row();elapsed=time();total=time();
        ui.flex(captions,elapsed);captions.addView(total);ui.add(timeline,captions,0);
        ui.add(controls,timeline,0);
        actions=ui.row();actions.setGravity(Gravity.CENTER);
        previous=ui.icon(R.drawable.ic_previous,"Предыдущий трек",false);
        toggle=ui.icon(R.drawable.ic_play,"Воспроизвести",true);
        next=ui.icon(R.drawable.ic_next,"Следующий трек",false);
        previous.setOnClickListener(v->send('B',0));
        next.setOnClickListener(v->send('N',0));
        toggle.setOnClickListener(v->send(paused?'P':'A',0));
        actions.addView(previous);
        LinearLayout.LayoutParams center=new LinearLayout.LayoutParams(ui.dp(50),ui.dp(50));
        center.setMargins(ui.dp(16),0,ui.dp(16),0);actions.addView(toggle,center);
        actions.addView(next);ui.add(controls,actions,10);
        ui.add(root,controls,0);

        LinearLayout gain=ui.row();volume=ui.slider("Громкость · "+name,100);
        level=ui.shortText("",15,false);level.setTextColor(ui.accent);level.setGravity(Gravity.END);
        level.setMinWidth(ui.dp(56));level.setFontFeatureSettings("tnum");
        volume.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener(){
            public void onProgressChanged(SeekBar bar,int n,boolean user){
                if(user){
                    ReceiveService live=ReceiveService.current;
                    if(live!=null)live.volume(id,n);
                    else if(stored.prefs.contains("pc."+id))stored.prefs.edit().putInt("volume."+id,n).apply();
                }
                PlayerStyle.update(level,n+" %");
            }
            public void onStartTrackingTouch(SeekBar bar){}public void onStopTrackingTouch(SeekBar bar){}
        });
        ui.flex(gain,volume);gain.addView(level);ui.add(root,gain,8);
    }

    void setName(String name){
        PlayerStyle.update(label,name);
        menu.setContentDescription("Настройки источника "+name);
        volume.setContentDescription("Громкость · "+name);
    }

    private void forget(){
        new Sheet(owner,"Забыть источник?").message(label.getText()+"\nДля подключения потребуется снова сверить код.")
            .destructive("Забыть",()->{
                ReceiveService live=ReceiveService.current;
                if(live!=null)live.forget(id);else try{stored.forget(id);}
                catch(Exception e){Toast.makeText(owner,"Не удалось забыть источник",Toast.LENGTH_LONG).show();}
            }).alternate("Отмена",null).show();
    }
    private TextView time(){
        TextView t=ui.shortText("",12,false);t.setFontFeatureSettings("tnum");return t;
    }
    private String clock(int ms){
        int secs=ms/1000;
        return secs>=3600?String.format(Locale.ROOT,"%d:%02d:%02d",secs/3600,secs/60%60,secs%60)
            :String.format(Locale.ROOT,"%d:%02d",secs/60,secs%60);
    }
    private int toMillis(int fraction){return (int)((long)fraction*track.duration/10000);}
    private void expand(){
        boolean motion=android.animation.ValueAnimator.areAnimatorsEnabled() && root.isLaidOut();
        if(motion && root.getParent() instanceof android.view.ViewGroup){
            android.transition.AutoTransition transition=new android.transition.AutoTransition();
            transition.setOrdering(android.transition.TransitionSet.ORDERING_TOGETHER);
            transition.setDuration(190);
            android.transition.TransitionManager.beginDelayedTransition((android.view.ViewGroup)root.getParent(),transition);
        }
        expanded=!expanded;
        disclosure.animate().cancel();
        if(motion)disclosure.animate().rotation(expanded?180:0).setDuration(180).start();
        else disclosure.setRotation(expanded?180:0);
        showControls();
    }
    private void showControls(){
        disclosure.setContentDescription(expanded?"Свернуть плеер":"Показать плеер");
        controls.setVisibility(expanded && disclosure.getVisibility()==View.VISIBLE?View.VISIBLE:View.GONE);
    }
    private void send(char action,int value){
        ReceiveService live=ReceiveService.current;
        if(live!=null && stream!=null)live.control(id,stream,new PlayerChannel.Command(track.id,action,value));
    }
    private static void visible(View v,boolean yes){v.setVisibility(yes?View.VISIBLE:View.GONE);}

    private void bind(Track incoming,boolean connected){
        track=incoming;
        String title=track.title.isEmpty()?"Название неизвестно":
                track.artist.isEmpty()?track.title:track.artist+" — "+track.title;
        PlayerStyle.update(details,title);
        details.setTypeface(null,track.title.isEmpty()?android.graphics.Typeface.NORMAL:android.graphics.Typeface.BOLD);
        PlayerStyle.update(app,track.app);visible(app,!track.app.isEmpty());
        details.setTextColor(track.title.isEmpty()?ui.muted:ui.ink);
        details.setTextSize(track.title.isEmpty()?13:15);
        visible(summary,connected);
        paused=!track.has(PlayerChannel.PLAYING);
        boolean hasToggle=track.has(paused?PlayerChannel.PLAY:PlayerChannel.PAUSE);
        boolean hasButtons=hasToggle || track.has(PlayerChannel.PREVIOUS|PlayerChannel.NEXT);
        boolean canExpand=hasButtons || track.duration>0;
        visible(disclosure,canExpand);summary.setClickable(canExpand);
        visible(actions,hasButtons);visible(timeline,track.duration>0);
        position.setEnabled(track.has(PlayerChannel.SEEK));position.setAlpha(position.isEnabled()?1f:0.6f);
        total.setText(clock(track.duration));
        visible(toggle,hasToggle);visible(previous,track.has(PlayerChannel.PREVIOUS));visible(next,track.has(PlayerChannel.NEXT));
        toggle.setImageResource(paused?R.drawable.ic_play:R.drawable.ic_pause);
        toggle.setContentDescription(paused?"Воспроизвести":"Пауза");
        showControls();
    }

    void update(ReceiveService service,long now,boolean muted){
        IncomingAudio live=service==null?null:service.sessions.get(id);
        Track current=live==null?Track.NONE:live.track;
        if(!current.fresh(now))current=Track.NONE;
        if(live!=stream || current.id!=track.id){
            // A finger still on a previous track must not scrub the new one.
            if(!position.isPressed())dragging=false;
            seekTrack=0;previewUntil=0;displayedSecond=-1;
        }
        if(live!=stream || current.id!=track.id || current.flags!=track.flags || !current.sameContent(track)
                || summary.getVisibility()==View.VISIBLE && live==null){
            stream=live;bind(current,live!=null);
        }else track=current;
        String state=live==null?"Не в сети":live.playbackStatus(now,muted);
        if(live!=null && track.id>0 && paused && !muted && live.playbackError.isEmpty())state="Пауза";
        PlayerStyle.update(subtitle,state);
        if(!volume.isPressed()){
            int n=stored.prefs.getInt("volume."+id,100);
            if(volume.getProgress()!=n)volume.setProgress(n);
            if(level.getText().length()==0)level.setText(n+" %");
        }
        if(expanded && track.duration>0 && !dragging && now>=previewUntil){
            int ms=track.at(now);
            position.setProgress((int)((long)ms*10000/track.duration));
            if(displayedSecond!=ms/1000){displayedSecond=ms/1000;PlayerStyle.update(elapsed,clock(ms));}
        }
    }
}
