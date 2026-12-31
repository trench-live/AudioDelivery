package local.audiodelivery;

import android.app.*;
import android.content.*;
import android.os.SystemClock;
import android.widget.*;
import java.util.ArrayList;
import java.util.List;

/** Controls for incoming devices. Rebuild the rows only when a source or its state changes. */
final class ReceiverPanel extends LinearLayout {
    private final Main owner;
    private final Devices stored;
    private final Switch enabled;
    private final LinearLayout details;
    private String previous="";
    private AlertDialog choice;
    private ReceiveService.Request shown;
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
        ReceiveService.Request request=service==null?null:service.request;
        if(request!=shown){
            if(choice!=null){choice.dismiss();choice=null;}
            shown=request;previous="";
        }
        StringBuilder state=new StringBuilder(service==null?"Приём выключен":service.status);
        boolean muted=service!=null && !service.sessions.isEmpty() && service.mediaMuted();
        for(String id:ids)state.append(id).append(playback(service,id,now,muted));
        String value=state.toString();
        if(previous.equals(value))return;
        previous=value;details.removeAllViews();
        if(request!=null)showRequest(service,request,ids);
        else if(service!=null && ids.isEmpty())label("На другом телефоне нажмите «Добавить устройство».");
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
    private Button action(String title,Runnable run){
        Button button=new Button(owner);button.setText(title);button.setAllCaps(false);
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
        row.addView(action("Отклонить",cancel),new LinearLayout.LayoutParams(0,-2,1));
        details.addView(row);
    }
    private void chooseSource(ReceiveService service,ReceiveService.Request request,List<String> ids,List<String> candidates){
        if(service.request!=request)return;
        String[] names=new String[candidates.size()];
        for(int i=0;i<names.length;i++){
            String id=candidates.get(i);
            names[i]=stored.label(id,ids)+" · "+service.level(id)+"%";
        }
        AlertDialog.Builder builder=new AlertDialog.Builder(owner).setTitle("Какую связь заменить?")
            .setNegativeButton("Отмена",null);
        if(names.length==1){
            builder.setMessage(names[0]+"\nГромкость сохранится. Старая связь перестанет работать.");
        }else{
            builder.setSingleChoiceItems(names,-1,(d,w)->((AlertDialog)d).getButton(AlertDialog.BUTTON_POSITIVE).setEnabled(true));
        }
        choice=builder.setPositiveButton("Заменить",(d,w)->{
            int index=names.length==1?0:((AlertDialog)d).getListView().getCheckedItemPosition();
            if(index>=0)service.decide(request,true,candidates.get(index));
        }).show();
        if(names.length>1)choice.getButton(AlertDialog.BUTTON_POSITIVE).setEnabled(false);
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
