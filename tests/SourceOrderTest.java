package local.audiodelivery;

import java.util.Arrays;
import java.util.HashMap;
import java.util.Map;

/** Run with Devices.java and android.jar on the JVM. No phone or keystore required. */
public final class SourceOrderTest {
    private static void check(Map<String,String> prefs,String... expected){
        if(!Devices.orderedIDs(prefs).equals(Arrays.asList(expected)))throw new AssertionError();
    }
    public static void main(String[] args)throws Exception{
        Map<String,String> prefs=new HashMap<>();
        prefs.put("pc.b","b");prefs.put("pc.a","a");prefs.put("volume.b","42");
        check(prefs,"a","b"); // Upgrade without a saved order.
        prefs.put("source-order","b,a");
        check(prefs,"b","a");
        prefs.put("source-order",Devices.orderWithSource(Devices.orderedIDs(prefs),"z",null));
        prefs.put("pc.z","z");
        check(prefs,"z","b","a");
        prefs.put("source-order",Devices.orderWithSource(Devices.orderedIDs(prefs),"c","b"));
        prefs.remove("pc.b");prefs.put("pc.c","c");
        check(prefs,"z","c","a");
        prefs.remove("pc.c");
        check(prefs,"z","a");
        prefs.put("source-order","z,c,z");
        check(prefs,"z","a"); // Stale or duplicated entries never create cards.
        System.out.println("PASS: source order migration, new first, replacement, deletion and stale entries.");
    }
}
