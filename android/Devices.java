package local.audiodelivery;

import android.content.*;
import android.security.keystore.KeyProperties;
import android.security.keystore.KeyProtection;
import android.util.Base64;
import org.json.*;
import java.security.*;
import java.util.*;
import javax.crypto.*;
import javax.crypto.spec.SecretKeySpec;

final class Devices {
    final SharedPreferences prefs;
    Devices(Context c) { this(c,"devices-v2"); }
    Devices(Context c,String group) { prefs=c.getSharedPreferences(group,Context.MODE_PRIVATE); }
    String selected() { return prefs.getString("selected",""); }
    List<String> ids() {
        List<String> list=new ArrayList<>();
        for(String k:prefs.getAll().keySet()) if(k.startsWith("pc.")) list.add(k.substring(3));
        Collections.sort(list); return list;
    }
    JSONObject info(String id) {
        try { return new JSONObject(prefs.getString("pc."+id,"{}")); }
        catch(JSONException e) { throw new IllegalStateException(e); }
    }
    String label(String id,List<String> ids){
        String name=info(id).optString("name");
        for(String other:ids)if(!other.equals(id) && name.equals(info(other).optString("name")))
            return name+" · "+id.substring(0,Math.min(6,id.length()));
        return name;
    }
    void select(String id) { prefs.edit().putString("selected",id).apply(); }
    void rememberHost(String id,String host) {
        JSONObject current=info(id);
        if(!current.has("link") || host.equals(current.optString("hosts")))return;
        try{current.put("hosts",host);}catch(JSONException impossible){throw new IllegalStateException(impossible);}
        prefs.edit().putString("pc."+id,current.toString()).apply();
    }
    static KeyStore store() throws Exception {
        KeyStore ks=KeyStore.getInstance("AndroidKeyStore"); ks.load(null); return ks;
    }
    SecretKey key(String link) throws Exception {
        return (SecretKey)store().getKey("AudioDelivery."+link,null);
    }
    void save(String pc,String link,String name,String hosts,byte[] key) throws Exception {
        KeyStore ks=store(); String old=info(pc).optString("link");
        ks.setEntry("AudioDelivery."+link,new KeyStore.SecretKeyEntry(new SecretKeySpec(key,"HmacSHA256")),
            new KeyProtection.Builder(KeyProperties.PURPOSE_SIGN).setDigests(KeyProperties.DIGEST_SHA256).build());
        JSONObject obj=new JSONObject().put("link",link).put("name",name).put("hosts",hosts);
        if(!prefs.edit().putString("pc."+pc,obj.toString()).putString("selected",pc).commit())
            throw new java.io.IOException("Не удалось сохранить устройство");
        if(!old.isEmpty() && !old.equals(link)) ks.deleteEntry("AudioDelivery."+old);
    }
    void forget(String pc) throws Exception {
        store().deleteEntry("AudioDelivery."+info(pc).getString("link"));
        SharedPreferences.Editor edit=prefs.edit().remove("pc."+pc).remove("volume."+pc);
        if(pc.equals(selected())) edit.remove("selected");
        edit.apply();
    }
}
