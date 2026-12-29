package local.audiodelivery;

import android.app.*;
import android.content.*;
import android.os.SystemClock;
import android.widget.*;
import java.util.List;

/** Controls for incoming devices. Rebuild the rows only when a source or its state changes. */
final class ReceiverPanel extends LinearLayout {
    private final Main owner;
    private final Devices stored;
    private final Switch enabled;
    private final LinearLayout details;
    private String previous="";
    private long nextUpdate;
    private int dp(int value){return Math.round(value*getResources().getDisplayMetrics().density);}

    ReceiverPanel(Main owner){
        super(owner);this.owner=owner;stored=new Devices(owner,"incoming-devices");setOrientation(VERTICAL);
        enabled=new Switch(owner);enabled.setText("Принимать звук");enabled.setTextSize(17);
        enabled.setPadding(0,dp(16),0,dp(12));addView(enabled,-1,-2);
        details=new LinearLayout(owner);details.setOrientation(VERTICAL);addView(details,-1,-2);
        enabled.setOnClickListener(v->{
            Intent service=new Intent(owner,ReceiveService.class);
            if(enabled.isChecked())owner.startForegroundService(service);else owner.stopService(service);
            nextUpdate=0;
        });
    }
    void refresh(boolean mayReceive){
        ReceiveService service=ReceiveService.current;
        enabled.setChecked(service!=null);enabled.setEnabled(mayReceive || service!=null);
        long now=SystemClock.elapsedRealtime();
        if(now<nextUpdate)return;
        nextUpdate=now+800;

        List<String> ids=stored.ids();
        String request=service==null?"":service.requestId;
        StringBuilder state=new StringBuilder(service==null?"Приём выключен":service.status).append(request);
        boolean muted=service!=null && !service.sessions.isEmpty() && service.mediaMuted();
        for(String id:ids)state.append(id).append(playback(service,id,now,muted));
        String value=state.toString();
        if(previous.equals(value))return;
        previous=value;details.removeAllViews();
        if(!request.isEmpty()){
            label("Сверьте код · "+service.requestText);
            LinearLayout actions=new LinearLayout(owner);details.addView(actions);
            for(boolean allow:new boolean[]{true,false}){
                Button b=new Button(owner);b.setText(allow?"Подключить":"Отклонить");b.setAllCaps(false);
                actions.addView(b,new LinearLayout.LayoutParams(0,-2,1));
                b.setOnClickListener(v->service.decide(request,allow));
            }
        }
        if(service!=null && ids.isEmpty())label("На другом телефоне нажмите «Добавить устройство».");
        for(String id:ids){
            String name=stored.label(id,ids);
            label(name+" · "+playback(service,id,now,muted));
            if(service!=null){
            SeekBar gain=new SeekBar(owner);gain.setContentDescription("Громкость · "+name);
            gain.setMax(100);gain.setProgress(service.level(id));details.addView(gain,-1,dp(44));
            gain.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener(){
                public void onProgressChanged(SeekBar bar,int n,boolean user){if(user)service.volume(id,n);}
                public void onStartTrackingTouch(SeekBar b){} public void onStopTrackingTouch(SeekBar b){}
            });
            }
            Button forget=new Button(owner);forget.setText("Забыть");forget.setAllCaps(false);details.addView(forget,-2,-2);
            forget.setOnClickListener(v->new AlertDialog.Builder(owner).setMessage("Забыть "+name+"?")
                .setPositiveButton("Забыть",(d,w)->{
                    ReceiveService live=ReceiveService.current;
                    if(live!=null)live.forget(id);else try{stored.forget(id);}catch(Exception e){Toast.makeText(owner,"Не удалось забыть источник",Toast.LENGTH_LONG).show();}
                }).setNegativeButton("Отмена",null).show());
        }
    }
    private static String playback(ReceiveService service,String id,long now,boolean muted){
        if(service==null)return "Приём выключен";
        IncomingAudio audio=service.sessions.get(id);
        return audio==null?"Ожидание":audio.playbackStatus(now,muted);
    }
    private void label(String value){
        TextView t=new TextView(owner);t.setTextColor(0xff374c42);t.setTextSize(15);
        t.setPadding(0,dp(8),0,dp(6));t.setText(value);details.addView(t);
    }
}
