using System;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

// A snapshot belongs to only one sender session. Never move a pending
// gesture across a reconnect, even when both senders start with track 1.
sealed class MediaState {
    public const int Playing=1, Play=2, Pause=4, Previous=8, Next=16, Seek=32;
    public readonly int Track, Flags, Position, Duration;
    public readonly string Title, Artist, App;
    public readonly long Received;
    public readonly object Session;
    public bool Supports(int action){
        return Track>0 && (Flags&action)!=0 && (action!=Seek || Duration>0);
    }
    public bool SameTrack(MediaState other){
        return other!=null && Session==other.Session && Track==other.Track;
    }
    public MediaState(int track,int flags,int position,int duration,string title,string artist,string app,
                      object session=null,long received=0){
        Track=track;Flags=flags;Position=position;Duration=duration;
        Title=title;Artist=artist;App=app;Session=session;Received=received;
    }
    public int PositionAt(long now){
        long drift=(Flags&Playing)!=0?Math.Max(0,now-Received):0;
        return (int)Math.Min(Duration,Position+drift);
    }
    static string Field(string value,int limit){
        if(string.IsNullOrEmpty(value))return "";
        var bytes=Encoding.UTF8.GetBytes(value);
        int n=Math.Min(bytes.Length,limit);
        while(n<bytes.Length && n>0 && (bytes[n]&192)==128)n--;
        return Convert.ToBase64String(bytes,0,n);
    }
    public string Encode(){
        return String.Format(CultureInfo.InvariantCulture,"{0}|{1}|{2}|{3}|{4}|{5}|{6}",
            Track,Flags,Position,Duration,Field(Title,320),Field(Artist,180),Field(App,96));
    }
}

// One channel per 'play' transcript, with independent sequence fences for
// metadata (ADM5) and commands (ADC5). Neither changes the audio counters.
sealed class MediaChannel {
    const string Actions="PABNS";
    readonly byte[] encryptionKey, macKey;
    readonly object token=new object();
    readonly bool sender,names;
    int outgoing,lastReceived;
    public MediaChannel(byte[] key,string transcript,bool sender,bool names=false){
        this.sender=sender;
        this.names=names;
        if(names)transcript="names-v1|"+transcript;
        encryptionKey=Receiver.Mac(key,"media-enc|"+transcript);
        macKey=Receiver.Mac(key,"media-mac|"+transcript);
    }
    public static bool Recognized(byte[] packet,bool command,bool names=false){
        return packet.Length>=56 && packet.Length<=952 && ((packet.Length-40)&15)==0 &&
            packet[0]=='A' && packet[1]=='D' && (names
                ?packet[2]=='N' && packet[3]==(command?'2':'1')
                :packet[2]==(command?'C':'M') && packet[3]=='5');
    }
    byte[] Tag(byte[] packet){
        using(var hmac=new HMACSHA256(macKey))return hmac.ComputeHash(packet,0,packet.Length-16);
    }
    Aes Cipher(){
        var aes=Aes.Create();aes.Key=encryptionKey;
        aes.Mode=CipherMode.CBC;aes.Padding=PaddingMode.PKCS7;
        return aes;
    }
    public byte[] Seal(string message){
        if(outgoing==int.MaxValue || message.Length>911)return null;
        byte[] text=Encoding.ASCII.GetBytes(message);
        using(var aes=Cipher()){
            aes.GenerateIV();
            using(var enc=aes.CreateEncryptor()){
                byte[] cipher=enc.TransformFinalBlock(text,0,text.Length);
                var packet=new byte[cipher.Length+40];
                string magic=names?(sender?"ADN1":"ADN2"):(sender?"ADM5":"ADC5");
                Buffer.BlockCopy(Encoding.ASCII.GetBytes(magic),0,packet,0,4);
                Buffer.BlockCopy(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(++outgoing)),0,packet,4,4);
                Buffer.BlockCopy(aes.IV,0,packet,8,16);
                Buffer.BlockCopy(cipher,0,packet,24,cipher.Length);
                Buffer.BlockCopy(Tag(packet),0,packet,packet.Length-16,16);
                return packet;
            }
        }
    }
    string[] Open(byte[] packet){
        if(!Recognized(packet,sender,names))return null;
        int n=IPAddress.NetworkToHostOrder(BitConverter.ToInt32(packet,4));
        if(n<=lastReceived)return null;
        try{
            if(!Receiver.Matches(Tag(packet),packet,packet.Length-16,16))return null;
            using(var aes=Cipher()){
                var iv=new byte[16];Buffer.BlockCopy(packet,8,iv,0,16);
                using(var dec=aes.CreateDecryptor(encryptionKey,iv)){
                    byte[] message=dec.TransformFinalBlock(packet,24,packet.Length-40);
                    foreach(var b in message)if(b<33 || b>126)return null;
                    lastReceived=n;
                    return Encoding.ASCII.GetString(message).Split('|');
                }
            }
        }catch(CryptographicException){return null;}
    }
    static bool Number(string field,out int value){
        return int.TryParse(field,NumberStyles.None,CultureInfo.InvariantCulture,out value) && value>=0 && field.Length<=10;
    }
    static string Decode(string field,int limit){
        var bytes=Convert.FromBase64String(field);
        if(bytes.Length>limit || Convert.ToBase64String(bytes)!=field)throw new FormatException();
        string value=new UTF8Encoding(false,true).GetString(bytes);
        var text=new StringBuilder(value.Length);
        foreach(var c in value){
            if(char.IsControl(c) || c=='\u2028' || c=='\u2029')text.Append(' ');
            else if(char.GetUnicodeCategory(c)!=UnicodeCategory.Format)text.Append(c);
        }
        return text.ToString().Trim();
    }
    public string ReadName(byte[] packet){
        if(!names)return null;
        string[] fields=Open(packet);
        return fields!=null && fields.Length==1?DeviceNames.Decode(fields[0],true):null;
    }
    public MediaState ReadState(byte[] packet,long now){
        if(sender)return null;
        string[] f=Open(packet);
        int track,flags,position,duration;
        if(f==null || f.Length!=7 || !Number(f[0],out track) || !Number(f[1],out flags) || flags>63 ||
           !Number(f[2],out position) || !Number(f[3],out duration))return null;
        if(track==0 && (flags!=0 || position!=0 || duration!=0 || f[4]+f[5]+f[6]!=""))return null;
        try{
            return new MediaState(track,flags,position,duration,Decode(f[4],320),Decode(f[5],180),
                                  Decode(f[6],96),token,now);
        }catch(FormatException){return null;}
        catch(DecoderFallbackException){return null;}
    }
    public static bool Valid(MediaState state,int action,int value){
        return state!=null && state.Supports(action) &&
            (action==MediaState.Seek?value>=0 && value<=state.Duration:value==0);
    }
    public byte[] Command(MediaState state,int action,int value){
        if(sender || state==null || state.Session!=token || !Valid(state,action,value))return null;
        for(int i=0;i<Actions.Length;i++)if(action==(2<<i))
            return Seal(String.Format(CultureInfo.InvariantCulture,"{0}|{1}|{2}",state.Track,Actions[i],value));
        return null;
    }
    public bool AcceptCommand(byte[] packet,MediaState state,Action<int,int,int> perform){
        if(!sender || state==null)return false;
        string[] f=Open(packet);
        int track,value;
        if(f==null || f.Length!=3 || !Number(f[0],out track) || track!=state.Track ||
            f[1].Length!=1 || !Number(f[2],out value))return false;
        int index=Actions.IndexOf(f[1][0]);
        if(index<0 || !Valid(state,2<<index,value))return false;
        perform(track,2<<index,value);
        return true;
    }
}
