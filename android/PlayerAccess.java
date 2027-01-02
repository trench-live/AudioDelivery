package local.audiodelivery;

import android.app.NotificationManager;
import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.provider.Settings;
import android.service.notification.NotificationListenerService;

/**
 * An enabled component grants access to the system's active MediaSessions.
 * AudioDelivery does not inspect notifications or their contents.
 */
public final class PlayerAccess extends NotificationListenerService {
    static final boolean SUPPORTED=true;
    static ComponentName component(Context context){return new ComponentName(context,PlayerAccess.class);}
    static boolean openSettings(Context context){
        if(android.os.Build.VERSION.SDK_INT>=30)try{
            context.startActivity(new Intent(Settings.ACTION_NOTIFICATION_LISTENER_DETAIL_SETTINGS)
                .putExtra(Settings.EXTRA_NOTIFICATION_LISTENER_COMPONENT_NAME,component(context).flattenToString()));
            return true;
        }catch(RuntimeException ignored){}
        try{
            context.startActivity(new Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS));
            return true;
        }catch(RuntimeException unavailable){return false;}
    }
    static boolean allowed(Context context){
        try {
            return context.getSystemService(NotificationManager.class)
                .isNotificationListenerAccessGranted(component(context));
        }catch(RuntimeException unavailable){return false;}
    }
}
