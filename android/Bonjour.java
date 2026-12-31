package local.audiodelivery;

import android.content.Context;
import android.net.nsd.NsdManager;
import android.net.nsd.NsdServiceInfo;
import android.os.Build;
import java.io.IOException;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.util.ArrayDeque;
import java.util.HashSet;
import java.util.LinkedHashSet;
import java.util.Set;

/** DNS-SD only supplies local addresses. NEAR and the normal handshake still verify peers. */
final class Bonjour {
    private static final String TYPE="_audiodelivery._udp";
    private static final int PROTOCOL=NsdManager.PROTOCOL_DNS_SD;

    private static NsdManager manager(Context context){
        try{return context.getApplicationContext().getSystemService(NsdManager.class);}
        catch(RuntimeException unavailable){return null;}
    }

    static final class Advertisement implements NsdManager.RegistrationListener,AutoCloseable {
        private final NsdManager nsd;
        private boolean registered,closed;

        Advertisement(Context context){nsd=manager(context);}

        void start(String receiverId){
            if(nsd==null || !receiverId.matches("[0-9a-f]{32}"))return;
            NsdServiceInfo info=new NsdServiceInfo();
            info.setServiceType(TYPE);
            info.setServiceName("AD-"+receiverId);
            info.setPort(SecureLink.PORT);
            try{nsd.registerService(info,PROTOCOL,this);}
            catch(RuntimeException unavailable){/* Direct and broadcast UDP still work. */}
        }

        public synchronized void onServiceRegistered(NsdServiceInfo info){
            registered=true;
            if(closed)close(); // Reception was turned off while registration was pending.
        }
        public void onRegistrationFailed(NsdServiceInfo info,int error){}
        public void onServiceUnregistered(NsdServiceInfo info){}
        public void onUnregistrationFailed(NsdServiceInfo info,int error){}
        public synchronized void close(){
            closed=true;
            if(!registered)return;
            registered=false;
            try{nsd.unregisterService(this);}catch(RuntimeException ignored){}
        }
    }

    /** One short-lived browser per discovery/reconnection attempt. No polling during playback. */
    static final class Search implements NsdManager.DiscoveryListener,NsdManager.ResolveListener,AutoCloseable {
        private final NsdManager nsd;
        private final LanRoute route;
        private final String expected;
        private final Set<String> seen=new HashSet<>();
        private final ArrayDeque<NsdServiceInfo> pending=new ArrayDeque<>();
        private final Set<InetAddress> addresses=new LinkedHashSet<>();
        private boolean started,resolving,closed;

        Search(Context context,LanRoute route,String receiverId){
            nsd=manager(context);
            this.route=route;
            expected=receiverId==null?null:"AD-"+receiverId;
        }
        synchronized void start(){
            if(nsd==null || started || closed)return;
            started=true;
            try{nsd.discoverServices(TYPE,PROTOCOL,this);}
            catch(RuntimeException unavailable){closed=true;}
        }
        synchronized void addTo(Set<InetAddress> targets){targets.addAll(addresses);}
        public void onDiscoveryStarted(String type){}
        public synchronized void onStartDiscoveryFailed(String type,int error){closed=true;}
        public void onDiscoveryStopped(String type){}
        public void onStopDiscoveryFailed(String type,int error){}
        public void onServiceLost(NsdServiceInfo info){}
        public synchronized void onServiceFound(NsdServiceInfo info){
            if(closed || seen.size()>=24)return;
            if(Build.VERSION.SDK_INT>=33 && info.getNetwork()!=null && !route.wifi.equals(info.getNetwork()))return;
            String name=info.getServiceName();
            // A service name can acquire a suffix when the OS detects a name collision.
            if(name==null || !name.matches("(?i)AD-[0-9a-f]{32}(?: \\([0-9]+\\)|-[0-9]+)?") ||
                    (expected!=null && !name.regionMatches(true,0,expected,0,expected.length())) ||
                    !seen.add(name))return;
            pending.add(info);
            resolveNext();
        }
        // Android 10-13 may only resolve one service at a time.
        private void resolveNext(){
            while(!closed && !resolving && !pending.isEmpty()){
                resolving=true;
                try{nsd.resolveService(pending.remove(),this);}
                catch(RuntimeException unavailable){resolving=false;}
            }
        }
        public synchronized void onResolveFailed(NsdServiceInfo info,int error){
            resolving=false;
            resolveNext();
        }
        public synchronized void onServiceResolved(NsdServiceInfo info){
            resolving=false;
            if(closed)return;
            if(info.getPort()==SecureLink.PORT){
                addAddress(info.getHost());
                // getHost() may return only the IPv6 address on dual-stack Wi-Fi.
                // Use the full address list on Android 14+ while building with SDK 33.
                if(Build.VERSION.SDK_INT>=34)try{
                    Object hosts=NsdServiceInfo.class.getMethod("getHostAddresses").invoke(info);
                    if(hosts instanceof Iterable<?>)for(Object host:(Iterable<?>)hosts)
                        if(host instanceof InetAddress)addAddress((InetAddress)host);
                }catch(ReflectiveOperationException|SecurityException ignored){}
            }
            resolveNext();
        }
        private void addAddress(InetAddress host){
            if(!(host instanceof Inet4Address) || addresses.size()>=24)return;
            try{addresses.add(route.directPeer(host.getHostAddress()));}
            catch(IOException rejected){/* Ignore self, broadcast and off-link addresses. */}
        }
        public synchronized void close(){
            if(closed)return;
            closed=true;
            pending.clear();
            if(started)try{nsd.stopServiceDiscovery(this);}catch(RuntimeException ignored){}
            if(resolving && Build.VERSION.SDK_INT>=34)try{
                NsdManager.class.getMethod("stopServiceResolution",NsdManager.ResolveListener.class).invoke(nsd,this);
            }catch(ReflectiveOperationException|SecurityException ignored){}
        }
    }
}
