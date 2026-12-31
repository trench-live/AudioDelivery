package local.audiodelivery;

import android.net.*;
import android.system.ErrnoException;
import android.system.OsConstants;
import java.io.IOException;
import java.net.*;
import java.nio.ByteBuffer;
import java.util.LinkedHashSet;
import java.util.Set;

/** One Wi-Fi network and the socket policy used for a connection attempt. */
final class LanRoute {
    final Network wifi;
    private final ConnectivityManager manager;
    private final LinkProperties properties;
    private boolean systemRoute;

    LanRoute(ConnectivityManager manager) throws IOException {
        this.manager=manager;
        wifi=wifi(manager);
        properties=manager.getLinkProperties(wifi);
        if(properties==null)throw new IOException("Нет адреса Wi-Fi");
    }

    static Network wifi(ConnectivityManager manager) throws IOException {
        for(Network n:manager.getAllNetworks()){
            NetworkCapabilities c=manager.getNetworkCapabilities(n);
            if(c!=null && c.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)
                    && c.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN))return n;
        }
        throw new IOException("Wi-Fi недоступен");
    }

    static boolean vpnActive(ConnectivityManager manager){
        Network active=manager.getActiveNetwork();
        NetworkCapabilities c=active==null?null:manager.getNetworkCapabilities(active);
        return c!=null && c.hasTransport(NetworkCapabilities.TRANSPORT_VPN);
    }

    private static boolean permissionDenied(Exception error){
        if(error instanceof SecurityException)return true;
        for(Throwable cause=error;cause!=null;cause=cause.getCause()){
            if(cause instanceof ErrnoException){
                int code=((ErrnoException)cause).errno;
                return code==OsConstants.EPERM || code==OsConstants.EACCES;
            }
            // Some Android builds only include the errno in the SocketException text.
            String message=cause.getMessage();
            if(message!=null && (message.contains("EPERM") || message.contains("EACCES")))return true;
        }
        return false;
    }

    DatagramSocket open() throws IOException { return open(false); }

    // Keep discovery on the same Wi-Fi and ephemeral port as the subsequent
    // NEAR probes. We expect unicast replies and never join a multicast group.
    private DatagramSocket create(boolean discovery) throws IOException {
        if(!discovery)return new DatagramSocket();
        MulticastSocket socket=null;
        try{
            socket=new MulticastSocket(null);
            socket.setReuseAddress(false);
            socket.bind(new InetSocketAddress(0));
            socket.setTimeToLive(255);
            String name=properties.getInterfaceName();
            NetworkInterface nic=name==null?null:NetworkInterface.getByName(name);
            if(nic!=null)socket.setNetworkInterface(nic);
            return socket;
        }catch(IOException | SecurityException unavailable){
            if(socket!=null)socket.close();
            return new DatagramSocket();
        }
    }

    DatagramSocket open(boolean discovery) throws IOException {
        if(!systemRoute){
            DatagramSocket socket=create(discovery);
            try{
                wifi.bindSocket(socket);
                return socket;
            }catch(IOException | SecurityException error){
                socket.close();
                if(!permissionDenied(error))throw error;
            }
        }
        // A VPN can disallow selecting a network but still route LAN destinations.
        // Let Android apply the VPN's routes to a fresh socket, including for audio.
        if(manager.getNetworkCapabilities(wifi)==null ||
                (!wifi.equals(manager.getActiveNetwork()) && !vpnActive(manager)))
            throw new IOException("Проверьте Wi-Fi и доступ к локальной сети в VPN");
        systemRoute=true;
        return new DatagramSocket();
    }

    private static int ipv4(InetAddress address){
        return ByteBuffer.wrap(address.getAddress()).getInt();
    }

    boolean contains(InetAddress peer){
        if(!(peer instanceof Inet4Address) || peer.isAnyLocalAddress() ||
                peer.isLoopbackAddress() || peer.isMulticastAddress())return false;
        for(LinkAddress local:properties.getLinkAddresses()){
            int prefix=local.getPrefixLength();
            if(!(local.getAddress() instanceof Inet4Address) || prefix<=0)continue;
            int mask=-1<<(32-prefix);
            if((ipv4(local.getAddress())&mask)==(ipv4(peer)&mask))return true;
        }
        return false;
    }

    // A typed address must be a single on-link host. Never resolve hostnames
    // or send a directed discovery to our own address or a subnet broadcast.
    InetAddress directPeer(String host) throws IOException {
        if(!host.matches("[0-9]{1,3}(\\.[0-9]{1,3}){3}"))throw new IOException("Введите IPv4-адрес приёмника.");
        InetAddress peer;
        try{peer=InetAddresses.parseNumericAddress(host);}
        catch(IllegalArgumentException e){throw new IOException("Проверьте IP-адрес приёмника.");}
        if(!host.equals(peer.getHostAddress()) || !contains(peer) ||
                !(peer.isSiteLocalAddress() || peer.isLinkLocalAddress()))
            throw new IOException("Укажите локальный IP-адрес из вашей сети Wi-Fi.");
        for(LinkAddress local:properties.getLinkAddresses()){
            int prefix=local.getPrefixLength();
            if(!(local.getAddress() instanceof Inet4Address) || prefix<=0)continue;
            int mask=-1<<(32-prefix), ip=ipv4(peer);
            if((ip&mask)!=(ipv4(local.getAddress())&mask))continue;
            if(peer.equals(local.getAddress()) || (prefix<31 && ((ip&~mask)==0 || (ip&~mask)==~mask)))
                throw new IOException("Укажите IP-адрес другого устройства.");
        }
        return peer;
    }

    Set<InetAddress> targets(String hints) throws IOException {
        Set<InetAddress> addresses=new LinkedHashSet<>();
        for(RouteInfo route:properties.getRoutes()){
            if(route.isDefaultRoute() && contains(route.getGateway()))addresses.add(route.getGateway());
        }
        for(String host:hints.split(",")){
            if(!host.matches("[0-9]{1,3}(\\.[0-9]{1,3}){3}"))continue;
            try{
                InetAddress peer=InetAddresses.parseNumericAddress(host);
                if(contains(peer))addresses.add(peer);
            }catch(IllegalArgumentException ignored){}
        }
        for(LinkAddress local:properties.getLinkAddresses()){
            int prefix=local.getPrefixLength();
            if(!(local.getAddress() instanceof Inet4Address) || prefix<=0 || prefix>=31)continue;
            int broadcast=ipv4(local.getAddress()) | (-1>>>prefix);
            addresses.add(InetAddress.getByAddress(ByteBuffer.allocate(4).putInt(broadcast).array()));
        }
        return addresses;
    }
}
