package local.audiodelivery;

import java.net.InetAddress;
import java.nio.ByteBuffer;
import java.util.Arrays;
import javax.crypto.Cipher;
import javax.crypto.spec.IvParameterSpec;
import javax.crypto.spec.SecretKeySpec;

public final class LinkCryptoTest {
    static void check(boolean value){if(!value)throw new AssertionError();}
    public static void main(String[] args)throws Exception {
        SecretKeySpec root=new SecretKeySpec(new byte[32],"HmacSHA256");
        SecureLink link=new SecureLink(root,"test",InetAddress.getLoopbackAddress(),null);
        byte[] frame=new byte[976];Arrays.fill(frame,16,976,(byte)42);link.seal(frame);
        Cipher decode=Cipher.getInstance("AES/CTR/NoPadding");
        decode.init(Cipher.DECRYPT_MODE,new SecretKeySpec(SecureLink.mac(root,"enc|test"),"AES"),new IvParameterSpec(new byte[16]));
        check(Arrays.equals(decode.doFinal(link.packet,16,960),Arrays.copyOfRange(frame,16,976)));
        SecretKeySpec tag=new SecretKeySpec(SecureLink.mac(root,"mac|test"),"HmacSHA256");
        javax.crypto.Mac mac=javax.crypto.Mac.getInstance("HmacSHA256");mac.init(tag);
        check(Arrays.equals(Arrays.copyOf(mac.doFinal(Arrays.copyOf(link.packet,976)),16),Arrays.copyOfRange(link.packet,976,992)));
        byte[] ping=link.ping();check(ping[0]==80 && ByteBuffer.wrap(ping,1,4).getInt()==0);
        check(Arrays.equals(Arrays.copyOf(mac.doFinal(Arrays.copyOf(ping,5)),16),Arrays.copyOfRange(ping,5,21)));
        byte[] pong=ping.clone();pong[0]=81;
        link.acceptAck(pong,21);check(!link.confirmed);
        System.arraycopy(mac.doFinal(Arrays.copyOf(pong,5)),0,pong,5,16);
        link.acceptAck(pong,21);check(link.confirmed);long response=link.lastResponse;
        Thread.sleep(10);link.acceptAck(pong,21);check(link.lastResponse==response);
        // Audio and heartbeat use one authenticator safely from different workers.
        final Throwable[] error=new Throwable[1];
        Thread t=new Thread(()->{try{for(int i=0;i<2000;i++)link.ping();}catch(Throwable e){error[0]=e;}});t.start();
        for(int i=0;i<2000;i++)link.seal(frame);t.join();check(error[0]==null);
        check(Arrays.equals(Arrays.copyOf(mac.doFinal(Arrays.copyOf(link.packet,976)),16),Arrays.copyOfRange(link.packet,976,992)));
        System.out.println("PASS: Android encryption, heartbeat authentication, replay rejection and concurrent workers");
    }
}
