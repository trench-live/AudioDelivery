package local.audiodelivery;

import android.content.Context;
import android.net.nsd.NsdManager;
import android.net.nsd.NsdServiceInfo;
import android.os.Build;
import android.os.SystemClock;
import java.io.IOException;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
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
        private final Set<InetAddress> directAnswers=new HashSet<>();
        private byte[] query;
        private long nextQuery;
        private int attempts,sent;
        private boolean started,resolving,closed;

        Search(Context context,LanRoute route,String receiverId){
            nsd=manager(context);
            this.route=route;
            expected=receiverId;
        }
        // Same one-shot PTR request as Windows. Even if Android NSD fails or
        // returns only IPv6, the receiver can reply directly over IPv4.
        void poll(DatagramSocket socket,Set<InetAddress> targets){
            if(query==null){
                query=MdnsQuery.query();
                if(nsd!=null)try{
                    started=true;
                    nsd.discoverServices(TYPE,PROTOCOL,this);
                }catch(RuntimeException unavailable){started=false;}
            }
            long now=SystemClock.elapsedRealtime();
            if(attempts<3 && now>=nextQuery){
                attempts++;
                nextQuery=now+1000;
                try{
                    InetAddress group=InetAddress.getByAddress(new byte[]{(byte)224,0,0,(byte)251});
                    socket.send(new DatagramPacket(query,query.length,group,MdnsQuery.PORT));
                    sent++;
                }catch(IOException | SecurityException ignored){/* NSD and NEAR still work. */}
            }
            synchronized(this){targets.addAll(addresses);}
            targets.addAll(directAnswers);
        }
        // Only use the source of a matching response as a candidate. Do not
        // follow an arbitrary address from an additional DNS record.
        boolean accept(DatagramPacket reply){
            if(query==null || reply.getPort()!=MdnsQuery.PORT || directAnswers.size()>=24 ||
                    !route.contains(reply.getAddress()) || directAnswers.contains(reply.getAddress()) ||
                    !MdnsQuery.matches(query,reply.getData(),reply.getLength(),expected))return false;
            try{return directAnswers.add(route.directPeer(reply.getAddress().getHostAddress()));}
            catch(IOException rejected){return false;}
        }
        synchronized String summary(){
            return "Bonjour · запросов "+sent+" · ответили "+directAnswers.size()+" · адресов от Android "+addresses.size();
        }
        public void onDiscoveryStarted(String type){}
        public synchronized void onStartDiscoveryFailed(String type,int error){started=false;}
        public void onDiscoveryStopped(String type){}
        public void onStopDiscoveryFailed(String type,int error){}
        public void onServiceLost(NsdServiceInfo info){}
        public synchronized void onServiceFound(NsdServiceInfo info){
            if(closed || seen.size()>=24)return;
            if(Build.VERSION.SDK_INT>=33 && info.getNetwork()!=null && !route.wifi.equals(info.getNetwork()))return;
            String name=info.getServiceName();
            if(!MdnsQuery.acceptsName(name,expected) || !seen.add(name))return;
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
