package local.audiodelivery;

import android.content.*;
import android.security.keystore.KeyProperties;
import android.security.keystore.KeyProtection;
import org.json.*;
import java.security.*;
import java.util.*;
import javax.crypto.*;
import javax.crypto.spec.SecretKeySpec;

final class Devices {
    private static final String SOURCE_ORDER="source-order";
    // The receiver worker and UI have different Devices instances.
    private static final Object sourceOrderLock=new Object();
    final SharedPreferences prefs;
    private final SharedPreferences audio;
    Devices(Context c) { this(c,"devices-v2"); }
    Devices(Context c,String group) { prefs=c.getSharedPreferences(group,Context.MODE_PRIVATE);audio=c.getSharedPreferences("audio",0); }
    static final String SELF_NAME="deviceName";
    static String defaultName(){return DeviceNames.model(android.os.Build.MODEL);}
    static String ownName(Context context){
        return context.getSharedPreferences("audio",0).getString(SELF_NAME,defaultName());
    }
    // Keep preference reads and model validation off the network workers.
    static final class SharedName implements SharedPreferences.OnSharedPreferenceChangeListener {
        private final SharedPreferences audio;
        private final Runnable changed;
        volatile String value;
        SharedName(Context context,Runnable changed){
            this.changed=changed;
            audio=context.getSharedPreferences("audio",0);
            audio.registerOnSharedPreferenceChangeListener(this);
            value=audio.getString(SELF_NAME,defaultName());
        }
        public void onSharedPreferenceChanged(SharedPreferences prefs,String key){
            if(!SELF_NAME.equals(key) && key!=null)return;
            value=audio.getString(SELF_NAME,defaultName());
            if(changed!=null)changed.run();
        }
        void close(){audio.unregisterOnSharedPreferenceChangeListener(this);}
    }
    String selected() { return prefs.getString("selected",""); }
    List<String> ids() {return orderedIDs(prefs.getAll());}
    static List<String> orderedIDs(Map<String,?> snapshot) {
        Set<String> remaining=new TreeSet<>();
        for(String k:snapshot.keySet())if(k.startsWith("pc."))remaining.add(k.substring(3));
        List<String> ordered=new ArrayList<>(remaining.size());
        // Incoming IDs are UUIDs. Keep the previous alphabetical order on upgrade.
        String saved=(String)snapshot.get(SOURCE_ORDER);
        if(saved!=null)for(String id:saved.split(","))if(remaining.remove(id))ordered.add(id);
        ordered.addAll(remaining);
        return ordered;
    }
    static String orderWithSource(List<String> ordered,String id,String replace) throws java.io.IOException {
        if(replace==null)ordered.add(0,id);
        else{
            int index=ordered.indexOf(replace);
            if(index<0)throw new java.io.IOException("Источник уже удалён");
            ordered.set(index,id);
        }
        return String.join(",",ordered);
    }
    boolean moveSource(List<String> previous,int from,int to){
        synchronized(sourceOrderLock){
            List<String> ordered=ids();
            if(!ordered.equals(previous))return false;
            ordered.add(to,ordered.remove(from));
            prefs.edit().putString(SOURCE_ORDER,String.join(",",ordered)).apply();
            return true;
        }
    }
    JSONObject info(String id) {
        try { return new JSONObject(prefs.getString("pc."+id,"{}")); }
        catch(JSONException e) { throw new IllegalStateException(e); }
    }
    String alias(String id){return prefs.getString("alias."+id,"");}
    void setAlias(String id,String name){
        synchronized(sourceOrderLock){
            if(!prefs.contains("pc."+id))return;
            prefs.edit().putString("alias."+id,name.isEmpty()?null:name).apply();
        }
    }
    String display(String id){
        String alias=alias(id);
        return alias.isEmpty()?info(id).optString("name"):alias;
    }
    String label(String id,List<String> ids){
        String name=display(id);
        for(String other:ids)if(!other.equals(id) && name.equals(display(other)))
            return name+" · "+id.substring(0,Math.min(6,id.length()));
        return name;
    }
    void select(String id) { prefs.edit().putString("selected",id).apply(); }
    void rememberVerified(String id,String link,String host,String name) {
        synchronized(sourceOrderLock){
            JSONObject current=info(id);
            if(!link.equals(current.optString("link")))return;
            if((host==null || host.equals(current.optString("hosts"))) &&
                    (name==null || name.equals(current.optString("name"))))return;
            try{
                if(host!=null)current.put("hosts",host);
                if(name!=null)current.put("name",name);
            }catch(JSONException impossible){throw new IllegalStateException(impossible);}
            prefs.edit().putString("pc."+id,current.toString()).apply();
        }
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
        if(!old.isEmpty() && !old.equals(link)){clearPermissions(old);ks.deleteEntry("AudioDelivery."+old);}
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
            synchronized(sourceOrderLock){
                if(replace!=null && prefs.contains("alias."+replace)){
                    String alias=alias(replace);
                    change.remove("alias."+replace).putString("alias."+id,alias);
                    undo.remove("alias."+id).putString("alias."+replace,alias);
                }
                undo.putString(SOURCE_ORDER,prefs.getString(SOURCE_ORDER,null));
                change.putString(SOURCE_ORDER,orderWithSource(ids(),id,replace));
                if(!change.commit()){
                    // A failed commit may still have changed the in-memory snapshot.
                    undo.apply();
                    throw new java.io.IOException("Не удалось сохранить источник");
                }
            }
        }catch(Exception e){
            ks.deleteEntry("AudioDelivery."+id);
            throw e;
        }
        if(replace!=null)try{ks.deleteEntry("AudioDelivery."+replace);}
        catch(KeyStoreException e){android.util.Log.w("AudioDelivery","Не удалось удалить прежний ключ");}
        return saved;
    }
    private void clearPermissions(String link){
        audio.edit().remove("share."+link).remove("controls."+link).apply();
    }
    void forget(String pc) throws Exception {
        String link=info(pc).getString("link");
        store().deleteEntry("AudioDelivery."+link);
        clearPermissions(link);
        SharedPreferences.Editor edit=prefs.edit().remove("pc."+pc).remove("volume."+pc).remove("alias."+pc);
        if(pc.equals(selected())) edit.remove("selected");
        synchronized(sourceOrderLock){
            if(prefs.contains(SOURCE_ORDER)){
                List<String> ordered=ids();
                ordered.remove(pc);
                edit.putString(SOURCE_ORDER,String.join(",",ordered));
            }
            edit.apply();
        }
    }
}
