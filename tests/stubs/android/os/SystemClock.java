package android.os;
// Host-side test clock. Never packaged in the Android application.
public class SystemClock {
    public static long elapsedRealtime(){return System.nanoTime()/1000000;}
}
