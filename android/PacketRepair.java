package local.audiodelivery;

import java.nio.ByteBuffer;
import java.util.Arrays;

/** XOR of three sealed audio packets. A reconstructed packet still carries its original authentication tag. */
final class PacketRepair {
    static final int GROUP=3, AUDIO_BYTES=992, HEADER=8, SIGNED_BYTES=HEADER+AUDIO_BYTES;
    static final int SIZE=SIGNED_BYTES+16, MAGIC=0x41444631;
    static final int INTERLEAVED_MAGIC=0x41444632, STRIDE=4;
    static final byte LEGACY_CAPABILITY=82, INTERLEAVED_CAPABILITY=83;
    // Keep recovery history longer than the largest playback queue plus a round trip.
    static final int HISTORY=128, MAX_REPEATS=2, REQUEST_LIMIT=12;
    static void combine(byte[] target,int offset,byte[] source,int start){
        for(int i=0;i<AUDIO_BYTES;i++)target[offset+i]^=source[start+i];
    }
    static final class Encoder {
        final byte[] parity=new byte[SIZE];
        private int base=-1;
        boolean add(byte[] packet,int seq){
            if(seq%GROUP==0){
                base=seq;
                Arrays.fill(parity,HEADER,SIGNED_BYTES,(byte)0);
                ByteBuffer.wrap(parity).putInt(MAGIC).putInt(seq);
            }
            if(base<0 || seq-base!=seq%GROUP)return false;
            combine(parity,HEADER,packet,0);
            return seq-base==GROUP-1;
        }
        // For each column i, send parity for i, i+4, i+8 alongside i+12.
        // Any four consecutive lost datagrams of audio leave their other columns intact.
        boolean interleave(byte[][] history,int seq){
            int first=seq-GROUP*STRIDE;
            if(first<0 || first%(GROUP*STRIDE)>=STRIDE)return false;
            ByteBuffer.wrap(parity).putInt(INTERLEAVED_MAGIC).putInt(first);
            Arrays.fill(parity,HEADER,SIGNED_BYTES,(byte)0);
            for(int number=first;number<seq;number+=STRIDE){
                byte[] audio=history[number%history.length];
                if(audio==null || ByteBuffer.wrap(audio).getInt(12)!=number)return false;
                combine(parity,HEADER,audio,0);
            }
            return true;
        }
    }
    static final class Decoder {
        // Covers the receiver replay window, including packets arriving out of order.
        private final Slot[] slots=new Slot[HISTORY/GROUP+STRIDE*2];
        private final int stride;
        Decoder(int stride){this.stride=stride;}
        static final class Slot {
            int base=-1,mask,missing;
            boolean parity,done;
            final byte[] bytes=new byte[AUDIO_BYTES];
        }
        Slot add(int seq,byte[] data,boolean parity){
            int row=(seq/stride)%GROUP;
            int base=seq-row*stride;
            int index=(base/(GROUP*stride)*stride+base%stride)%slots.length;
            Slot slot=slots[index];
            if(slot==null)slots[index]=slot=new Slot();
            if(base<slot.base)return null;
            if(base!=slot.base){
                slot.base=base;slot.mask=0;slot.parity=false;slot.done=false;
                Arrays.fill(slot.bytes,(byte)0);
            }
            if(slot.done)return null;
            if(parity){
                if(slot.parity)return null;
                slot.parity=true;
                combine(slot.bytes,0,data,HEADER);
            }else{
                int bit=1<<row;
                if((slot.mask&bit)!=0)return null;
                slot.mask|=bit;
                if(slot.mask==7){slot.done=true;return null;}
                combine(slot.bytes,0,data,0);
            }
            if(!slot.parity || Integer.bitCount(slot.mask)!=GROUP-1)return null;
            slot.done=true;
            slot.missing=base+Integer.numberOfTrailingZeros((~slot.mask)&7)*stride;
            return slot;
        }
    }
}
