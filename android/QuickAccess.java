package local.audiodelivery;
import android.app.*;
import android.content.*;

public class QuickAccess extends BroadcastReceiver {
    static final String STOP="local.audiodelivery.STOP";
    static final String UP="local.audiodelivery.UP", DOWN="local.audiodelivery.DOWN";
    static Notification.Builder builder(Context c,String text){
        NotificationManager nm=c.getSystemService(NotificationManager.class);
        nm.createNotificationChannel(new NotificationChannel("audio","AudioDelivery",NotificationManager.IMPORTANCE_LOW));
        return new Notification.Builder(c,"audio").setSmallIcon(R.drawable.notification_icon)
            .setContentTitle("AudioDelivery").setContentText(text)
            .setOnlyAlertOnce(true).setOngoing(true).setColor(0xff1c533d);
    }
    static PendingIntent main(Context c,String action){
        Intent i=new Intent(c,Main.class).setAction(action)
            .addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP|Intent.FLAG_ACTIVITY_SINGLE_TOP);
        return PendingIntent.getActivity(c,1,i,PendingIntent.FLAG_IMMUTABLE);
    }
    static void bindControl(Context c,android.widget.RemoteViews row,int id,String action){
        Intent command=new Intent(c,QuickAccess.class).setAction(action);
        row.setOnClickPendingIntent(id,PendingIntent.getBroadcast(c,1,command,PendingIntent.FLAG_IMMUTABLE));
    }
    static Notification controls(Context c,String status,android.widget.RemoteViews row){
        Notification.Builder notification=builder(c,status).setStyle(new Notification.DecoratedCustomViewStyle())
            .setCustomContentView(row);
        android.widget.RemoteViews expanded=new android.widget.RemoteViews(c.getPackageName(),R.layout.notification_expanded);
        expanded.removeAllViews(R.id.controls_slot);
        expanded.addView(R.id.controls_slot,row.clone());
        expanded.setOnClickPendingIntent(R.id.open_app,main(c,Intent.ACTION_MAIN));
        return notification.setCustomBigContentView(expanded).build();
    }
    static Notification playing(Context c){
        android.widget.RemoteViews row=new android.widget.RemoteViews(c.getPackageName(),R.layout.notification_controls);
        bindControl(c,row,R.id.quieter,DOWN);
        bindControl(c,row,R.id.louder,UP);
        bindControl(c,row,R.id.stop_stream,STOP);
        String level=Stream.volumePercent+"%";
        row.setTextViewText(R.id.stream_level,level);
        row.setContentDescription(R.id.stream_level,"Громкость потока "+level);
        return controls(c,Stream.status,row);
    }
    static void setVolume(Context c,int level){
        Stream.volumePercent=Math.max(0,Math.min(100,level));
        c.getSharedPreferences("audio",0).edit().putInt("volume",Stream.volumePercent).apply();
    }
    static void refreshVolume(Context c){
        if(Stream.active)c.getSystemService(NotificationManager.class).notify(1,playing(c));
    }
    static void idle(Context c){
        if(ReceiveService.current!=null)return;
        NotificationManager nm=c.getSystemService(NotificationManager.class);
        if(!c.getSharedPreferences("audio",0).getBoolean("quick",true)){nm.cancel(2);return;}
        android.widget.RemoteViews row=new android.widget.RemoteViews(c.getPackageName(),R.layout.notification_start);
        Intent start=new Intent(c,StartTransmission.class).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK|Intent.FLAG_ACTIVITY_SINGLE_TOP);
        row.setOnClickPendingIntent(R.id.start_stream,PendingIntent.getActivity(c,2,start,PendingIntent.FLAG_IMMUTABLE));
        nm.notify(2,controls(c,"Готово к передаче",row));
    }
    public void onReceive(Context c,Intent i){
        String action=i.getAction();
        if(STOP.equals(action)){c.stopService(new Intent(c,Stream.class));return;}
        if(UP.equals(action)||DOWN.equals(action)){
            if(Stream.active){setVolume(c,Stream.volumePercent+(UP.equals(action)?5:-5));refreshVolume(c);}
            return;
        }
        if(!Stream.active && (Intent.ACTION_MY_PACKAGE_REPLACED.equals(action) ||
            (Intent.ACTION_BOOT_COMPLETED.equals(action) && c.getSharedPreferences("audio",0).getBoolean("boot",true))))idle(c);
    }
}
