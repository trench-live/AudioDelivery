package local.audiodelivery;

import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.MessageDigest;
import java.util.Base64;
import javax.crypto.SecretKey;

/** Network names never include local nicknames. An empty edit restores the default. */
final class DeviceNames {
    static final String VERSION="N1:";

    static String edit(String input){
        String value=trim(input);
        return value!=null && value.codePointCount(0,value.length())<=32 ? value:null;
    }

    static String model(String raw){
        String value=raw==null?null:trim(raw);
        return value==null || value.isEmpty()?"Android":value;
    }

    private static String trim(String input){
        int first=input.length(),end=0;
        for(int i=0;i<input.length();){
            int cp=input.codePointAt(i);
            if(Character.isISOControl(cp) || Character.getType(cp)==Character.SURROGATE ||
                    cp==0x061c || cp==0x200e || cp==0x200f || (cp>=0x2028 && cp<=0x202e) ||
                    (cp>=0x2066 && cp<=0x2069))return null;
            int next=i+Character.charCount(cp);
            if(!Character.isWhitespace(cp) && !Character.isSpaceChar(cp) && Character.getType(cp)!=Character.FORMAT){
                first=Math.min(first,i);
                end=next;
            }
            i=next;
        }
        String value=end==0?"":input.substring(first,end);
        return value.getBytes(StandardCharsets.UTF_8).length<=120?value:null;
    }

    static String encode(String name){
        return Base64.getEncoder().encodeToString(name.getBytes(StandardCharsets.UTF_8));
    }

    // Older phones can have model names longer than our 32-character editor limit.
    static String decode(String encoded){
        if(encoded==null || encoded.isEmpty() || encoded.length()>160)return null;
        try{
            String decoded=new String(Base64.getDecoder().decode(encoded),StandardCharsets.UTF_8);
            if(!encode(decoded).equals(encoded))return null; // Reject malformed UTF-8.
            String name=trim(decoded);
            return name==null || name.isEmpty()?null:name;
        }catch(IllegalArgumentException invalid){return null;}
    }

    // Previous receivers copy the entire label into the signed challenge
    // without parsing it. Previous senders must still get their exact OK.
    static String approval(SecretKey key,String transcript,String ownName,boolean names)
            throws GeneralSecurityException {
        if(!names)return "OK|"+SecureLink.B64.encodeToString(SecureLink.mac(key,"OK|"+transcript));
        String encoded=encode(ownName);
        byte[] tag=SecureLink.mac(key,"OKN|"+transcript+"|"+encoded);
        return "OKN|"+encoded+"|"+SecureLink.B64.encodeToString(tag);
    }

    static String verifiedName(SecretKey key,String transcript,String reply) throws GeneralSecurityException {
        if(!reply.startsWith("OKN|"))return null;
        String[] parts=reply.split("\\|",-1);
        if(parts.length!=3)return null;
        byte[] expected=SecureLink.mac(key,"OKN|"+transcript+"|"+parts[1]);
        try{
            if(!MessageDigest.isEqual(expected,SecureLink.decode(parts[2])))return null;
        }catch(IllegalArgumentException malformed){return null;}
        return decode(parts[1]);
    }
}
