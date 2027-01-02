package local.audiodelivery;

import android.content.*;
import android.graphics.Rect;
import android.os.SystemClock;
import android.view.MotionEvent;
import android.widget.*;
import java.util.ArrayList;
import java.util.List;

/** Invitations and persistent cards for independently controlled sources. */
final class ReceiverPanel extends LinearLayout implements SharedPreferences.OnSharedPreferenceChangeListener {
    private final Main owner;
    private final Devices stored;
    private final Switch enabled;
    private final LinearLayout details,sources;
    private final TextView subtitle,heading;
    private final List<SourceCard> cards=new ArrayList<>();
    private List<String> previous;
    private Sheet choice;
    private ReceiveService.Request shown;
    private long nextUpdate;
    private boolean muted;
    private final PlayerStyle ui;
    private Drag drag;
    private boolean touching;
    private float fingerY;

    ReceiverPanel(Main owner){
        super(owner);this.owner=owner;stored=new Devices(owner,"incoming-devices");setOrientation(VERTICAL);
        ui=owner.ui;
        LinearLayout overview=ui.card();
        enabled=ui.toggle("Принимать звук");enabled.setTextSize(20);enabled.setTypeface(null,android.graphics.Typeface.BOLD);
        ui.add(overview,enabled,0);
        subtitle=ui.text("",15,false);ui.add(overview,subtitle,8);ui.add(this,overview,0);
        details=ui.card();ui.add(this,details,16);
        heading=ui.text("Источники",21,true);ui.add(this,heading,22);
        sources=ui.column();ui.add(this,sources,0);
        enabled.setOnClickListener(v->{
            Intent service=new Intent(owner,ReceiveService.class);
            if(enabled.isChecked())owner.startForegroundService(service);else owner.stopService(service);
            nextUpdate=0;
        });
    }
    @Override protected void onAttachedToWindow(){
        super.onAttachedToWindow();
        stored.prefs.registerOnSharedPreferenceChangeListener(this);
        refreshLabels();
    }

    @Override public void onSharedPreferenceChanged(SharedPreferences storage,String key){
        if(key!=null && (key.startsWith("pc.") || key.startsWith("alias.")))refreshLabels();
    }

    private void refreshLabels(){
        nextUpdate=0;
        if(previous==null || !previous.equals(stored.ids()))return;
        // Keep the existing sliders, expansion state and active gestures.
        for(int i=0;i<cards.size();i++)cards.get(i).setName(stored.label(previous.get(i),previous));
    }

    void refresh(boolean mayReceive){
        // Keep the drop targets stable. Only UI refreshes pause during the gesture.
        if(drag!=null)return;
        ReceiveService service=ReceiveService.current;
        if(enabled.isChecked()!=(service!=null))enabled.setChecked(service!=null);
        enabled.setEnabled(mayReceive || service!=null);
        long now=SystemClock.elapsedRealtime();
        ReceiveService.Request request=service==null?null:service.request;
        if(now>=nextUpdate || request!=shown){
            nextUpdate=now+800;
            List<String> ids=stored.ids();
            boolean updated=!ids.equals(previous);
            if(request!=shown || updated){
                if(choice!=null){choice.dismiss();choice=null;}
                shown=request;details.removeAllViews();
                details.setVisibility(request==null?GONE:VISIBLE);
                if(request!=null)showRequest(service,request,ids);
            }
            if(updated){
                previous=ids;sources.removeAllViews();cards.clear();
                heading.setVisibility(ids.isEmpty()?GONE:VISIBLE);
                for(String id:ids){
                    SourceCard card=new SourceCard(owner,stored,id,stored.label(id,ids),this);
                    if(ids.size()>1)card.header.setOnLongClickListener(v->{
                        if(!touching || drag!=null)return false;
                        drag=new Drag(card);
                        return true;
                    });
                    cards.add(card);ui.add(sources,card.root,12);
                }
            }
            muted=service!=null && !service.sessions.isEmpty() && service.mediaMuted();
            String hint="Слушайте несколько устройств через телефон или подключённую акустику.";
            if(service!=null){
                hint=service.status;
                if(service.status.equals("Приём включён")){
                    hint="Выберите «"+Devices.ownName(owner)+"» на отправителе.";
                    for(IncomingAudio s:service.sessions.values()){
                        if(now-s.lastAudio<2000){hint="Принимаем звук · "+s.output;break;}
                    }
                }
            }
            PlayerStyle.update(subtitle,hint);
        }
        for(SourceCard card:cards)card.update(service,now,muted);
    }

    void addMoveActions(SourceCard card,DeviceMenu menu){
        int from=cards.indexOf(card);
        if(from>0)menu.add("Переместить выше",R.drawable.ic_up,()->move(card,from-1));
        if(from>=0 && from+1<cards.size())menu.add("Переместить ниже",R.drawable.ic_down,()->move(card,from+1));
    }

    private void move(SourceCard card,int to){
        int from=cards.indexOf(card);
        if(from<0 || from==to || to<0 || to>=cards.size())return;
        if(!stored.moveSource(previous,from,to)){nextUpdate=0;return;}
        previous.add(to,previous.remove(from));
        cards.add(to,cards.remove(from));
        sources.removeView(card.root);
        sources.addView(card.root,to);
    }

    @Override public boolean dispatchTouchEvent(MotionEvent event){
        int action=event.getActionMasked();
        fingerY=event.getRawY();
        if(action==MotionEvent.ACTION_DOWN)touching=true;
        boolean handled=super.dispatchTouchEvent(event);
        if(action==MotionEvent.ACTION_UP || action==MotionEvent.ACTION_CANCEL || action==MotionEvent.ACTION_POINTER_DOWN){
            touching=false;
            if(drag!=null)drag.finish(action==MotionEvent.ACTION_UP);
        }else if(drag!=null && action==MotionEvent.ACTION_MOVE)drag.run();
        return handled;
    }

    @Override protected void onDetachedFromWindow(){
        stored.prefs.unregisterOnSharedPreferenceChangeListener(this);
        if(drag!=null)drag.finish(false);
        super.onDetachedFromWindow();
    }

    /** Translate the existing cards during a drag. Write the new order once, on release. */
    private final class Drag implements Runnable {
        final SourceCard card;
        final int from,gap=ui.dp(12);
        final int[] location=new int[2];
        final Rect visible=new Rect();
        final float start;
        int target;

        Drag(SourceCard card){
            this.card=card;
            from=target=cards.indexOf(card);
            sources.getLocationOnScreen(location);
            start=fingerY-location[1];
            requestDisallowInterceptTouchEvent(true);
            card.root.setTranslationZ(ui.dp(6));
        }

        public void run(){
            removeCallbacks(this);
            if(drag!=this)return;
            sources.getLocationOnScreen(location);
            float y=fingerY-location[1];
            float delta=Math.max(gap-card.root.getTop(),Math.min(y-start,sources.getHeight()-card.root.getBottom()));
            card.root.setTranslationY(delta);
            int direction=delta<0?-1:1, next=from, distance=0;
            for(int i=from+direction;i>=0 && i<cards.size();i+=direction){
                int height=cards.get(i).root.getHeight()+gap;
                if(Math.abs(delta)<distance+height/2f)break;
                distance+=height;next=i;
            }
            if(target!=next){
                target=next;
                for(int i=0;i<cards.size();i++)if(i!=from){
                    boolean crossed=i>=Math.min(from,target) && i<=Math.max(from,target);
                    cards.get(i).root.animate().translationY(crossed?-direction*(card.root.getHeight()+gap):0).setDuration(140);
                }
            }
            // Ask the enclosing ScrollView to reveal a little more near either edge.
            if(sources.getLocalVisibleRect(visible)){
                int edge=ui.dp(44),step=ui.dp(8);
                if(y<visible.top+edge && visible.top>0)visible.set(0,Math.max(0,visible.top-step),1,visible.top);
                else if(y>visible.bottom-edge && visible.bottom<sources.getHeight())
                    visible.set(0,visible.bottom,1,Math.min(sources.getHeight(),visible.bottom+step));
                else return;
                if(sources.requestRectangleOnScreen(visible,true))postOnAnimation(this);
            }
        }

        void finish(boolean save){
            removeCallbacks(this);
            drag=null;
            requestDisallowInterceptTouchEvent(false);
            card.root.setTranslationZ(0);
            for(SourceCard c:cards){
                c.root.animate().cancel();
                c.root.setTranslationY(0);
            }
            if(save)move(card,target);
        }
    }

    private Button action(String title,Runnable run){
        Button button=ui.action(title,false);
        button.setOnClickListener(v->run.run());
        return button;
    }
    private void showRequest(ReceiveService service,ReceiveService.Request request,List<String> ids){
        Runnable cancel=()->service.decide(request,false,null);
        if(request.approved){
            label(request.name+" · Ждём подтверждения…");
            details.addView(action("Отмена",cancel),-1,-2);
            return;
        }
        label("Сверьте код · "+request.name+" · "+request.digits.substring(0,3)+" "+request.digits.substring(3));
        List<String> candidates=new ArrayList<>();
        for(String id:ids)if(!service.sessions.containsKey(id) && request.name.equals(stored.info(id).optString("name")))
            candidates.add(id);
        Runnable add=()->service.decide(request,true,null);
        LinearLayout row=new LinearLayout(owner);
        if(candidates.isEmpty()){
            row.addView(action("Подключить",add),new LinearLayout.LayoutParams(0,-2,1));
        }else{
            details.addView(action("Добавить отдельно",add),-1,-2);
            row.addView(action("Заменить…",()->chooseSource(service,request,ids,candidates)),
                new LinearLayout.LayoutParams(0,-2,1));
        }
        LinearLayout.LayoutParams second=new LinearLayout.LayoutParams(0,-2,1);second.setMarginStart(ui.dp(8));
        row.addView(action("Отклонить",cancel),second);
        ui.add(details,row,10);
    }
    private void chooseSource(ReceiveService service,ReceiveService.Request request,List<String> ids,List<String> candidates){
        if(service.request!=request)return;
        String[] names=new String[candidates.size()];
        for(int i=0;i<names.length;i++){
            String id=candidates.get(i);
            names[i]=stored.label(id,ids)+" · "+service.level(id)+"%";
        }
        Sheet dialog=new Sheet(owner,"Какую связь заменить?");
        dialog.choose(names,index->{
            if(service.request==request)service.decide(request,true,candidates.get(index));
        });
        dialog.message("Громкость сохранится. Старая связь перестанет работать.");
        choice=dialog;
        dialog.show();
    }
    private void label(String value){
        TextView t=ui.text(value,16,true);
        t.setPadding(0,0,0,ui.dp(10));details.addView(t);
    }
}
