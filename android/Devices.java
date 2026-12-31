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
    private static void install(KeyStore ks,String link,byte[] key) throws Exception {
        ks.setEntry("AudioDelivery."+link,new KeyStore.SecretKeyEntry(new SecretKeySpec(key,"HmacSHA256")),
            new KeyProtection.Builder(KeyProperties.PURPOSE_SIGN).setDigests(KeyProperties.DIGEST_SHA256).build());
    }
    void save(String pc,String link,String name,String hosts,byte[] key) throws Exception {
        KeyStore ks=store(); String old=info(pc).optString("link");
        install(ks,link,key);
        JSONObject obj=new JSONObject().put("link",link).put("name",name).put("hosts",hosts);
        if(!prefs.edit().putString("pc."+pc,obj.toString()).putString("selected",pc).commit())
            throw new java.io.IOException("Не удалось сохранить устройство");
        if(!old.isEmpty() && !old.equals(link)) ks.deleteEntry("AudioDelivery."+old);
    }
    // An incoming link is always a new ID. Keep the chosen old key until the
    // new key is readable and the whole preferences change is on disk.
    SecretKey saveSource(String id,String name,byte[] raw,String replace) throws Exception {
        KeyStore ks=store();
        if(prefs.contains("pc."+id) || ks.containsAlias("AudioDelivery."+id))
            throw new java.io.IOException("Источник уже существует");
        JSONObject obj=new JSONObject().put("link",id).put("name",name).put("hosts","");
        SharedPreferences.Editor change=prefs.edit().putString("pc."+id,obj.toString());
        SharedPreferences.Editor undo=prefs.edit().remove("pc."+id);
        if(replace!=null){
            String old=prefs.getString("pc."+replace,null);
            if(old==null || !replace.equals(new JSONObject(old).optString("link")))
                throw new java.io.IOException("Источник уже удалён");
            change.remove("pc."+replace);
            undo.putString("pc."+replace,old);
            if(prefs.contains("volume."+replace)){
                int volume=prefs.getInt("volume."+replace,100);
                change.remove("volume."+replace).putInt("volume."+id,volume);
                undo.remove("volume."+id).putInt("volume."+replace,volume);
            }
            if(replace.equals(selected())){
                change.remove("selected");
                undo.putString("selected",replace);
            }
        }
        install(ks,id,raw);
        SecretKey saved;
        try{
            saved=(SecretKey)ks.getKey("AudioDelivery."+id,null);
            if(saved==null)throw new KeyStoreException("Ключ не сохранён");
            if(!change.commit()){
                // A failed commit may still have changed the in-memory snapshot.
                undo.apply();
                throw new java.io.IOException("Не удалось сохранить источник");
            }
        }catch(Exception e){
            ks.deleteEntry("AudioDelivery."+id);
            throw e;
        }
        if(replace!=null)try{ks.deleteEntry("AudioDelivery."+replace);}
        catch(KeyStoreException e){android.util.Log.w("AudioDelivery","Не удалось удалить прежний ключ");}
        return saved;
    }
    void forget(String pc) throws Exception {
        store().deleteEntry("AudioDelivery."+info(pc).getString("link"));
        SharedPreferences.Editor edit=prefs.edit().remove("pc."+pc).remove("volume."+pc);
        if(pc.equals(selected())) edit.remove("selected");
        edit.apply();
    }
}
