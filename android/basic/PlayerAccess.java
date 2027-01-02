package local.audiodelivery;

import android.content.Context;

/** Basic builds never request access to notifications. */
final class PlayerAccess {
    static final boolean SUPPORTED=false;
    static boolean allowed(Context context){return false;}
    static boolean openSettings(Context context){return false;}
}
