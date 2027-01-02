using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

// Local labels are not part of a pairing or its network identity. Keep them
// outside the existing files so upgrading does not rewrite keys or consent.
static class DeviceNames {
    static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
    public const string Capability="N1:";

    public static bool Valid(string value,bool legacy=false){
        if(String.IsNullOrWhiteSpace(value) || value.Length>120)return false;
        int count=0;
        for(int i=0;i<value.Length;i++){
            char c=value[i];
            if(Char.IsControl(c) || c=='\u061c' || c=='\u200e' || c=='\u200f' ||
                (c>='\u2028' && c<='\u202e') || (c>='\u2066' && c<='\u2069'))return false;
            if(Char.IsSurrogate(c)){
                if(!Char.IsSurrogatePair(value,i))return false;
                i++;
            }
            if(++count>32 && !legacy)return false;
        }
        return Utf8.GetByteCount(value)<=120;
    }

    public static string Decode(string encoded,bool legacy=false){
        if(encoded.Length==0 || encoded.Length>160)return null;
        try{
            var bytes=Convert.FromBase64String(encoded);
            if(Convert.ToBase64String(bytes)!=encoded)return null;
            var value=Utf8.GetString(bytes);
            return Valid(value,legacy)?value.Trim():null;
        }catch(FormatException){return null;}
        catch(DecoderFallbackException){return null;}
    }

    public static string AliasPath(string records,string id,bool incoming){
        Guid parsed;
        if(!Guid.TryParseExact(id,"N",out parsed))throw new IOException("Неизвестный идентификатор устройства.");
        return Path.Combine(Path.GetDirectoryName(records),(incoming?"source-":"destination-")+parsed.ToString("N")+".dat");
    }

    public static string Read(string path){
        if(!File.Exists(path))return null;
        try{
            var bytes=ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
            string value=Utf8.GetString(bytes);
            if(Valid(value))return value.Trim();
        }catch(IOException){}catch(UnauthorizedAccessException){}catch(CryptographicException){}catch(DecoderFallbackException){}
        Diagnostics.Add("Не удалось прочитать имя устройства.");
        return null;
    }

    public static string Save(string path,string value){
        if(value==null){File.Delete(path);return null;}
        value=value.Trim();
        if(!Valid(value))throw new ArgumentException("Введите имя от 1 до 32 символов.");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path+".new",ProtectedData.Protect(Utf8.GetBytes(value),null,DataProtectionScope.CurrentUser));
        if(File.Exists(path))File.Replace(path+".new",path,null);
        else File.Move(path+".new",path);
        return value;
    }

    public static void Forget(string path){
        try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
}

// Each play handshake gets independent counters. A new edit replaces all
// scheduled copies of the previous one. Repeated copies retain their sequence
// so the peer accepts each change at most once, even after packet reordering.
sealed class LiveDeviceNames {
    static readonly int[] retryDelays={350,650,2000};
    readonly MediaChannel channel;
    string advertised;
    byte[] pending;
    int retry;
    long due;

    public LiveDeviceNames(byte[] key,string transcript,bool sender,string initial){
        channel=new MediaChannel(key,transcript,sender,names:true);
        advertised=initial;
    }

    public byte[] TakePacket(string own,long now){
        if(own!=advertised){
            advertised=own;
            pending=null;
            if(!DeviceNames.Valid(own,true))return null;
            try{pending=channel.Seal(Convert.ToBase64String(Encoding.UTF8.GetBytes(own)));}
            catch(CryptographicException){return null;}
            retry=0;
            due=now;
        }
        if(pending==null || now<due)return null;
        var packet=pending;
        if(retry==retryDelays.Length)pending=null;
        else due=now+retryDelays[retry++];
        return packet;
    }

    public string ReadName(byte[] packet){return channel.ReadName(packet);}
}
