package local.audiodelivery;

import java.nio.ByteBuffer;
import java.util.Arrays;
import java.util.Random;

/** Exercise every alignment of a Wi-Fi burst, including a wrap of the sender history. */
public final class PacketRepairTest {
    private static void run(int stride,int firstLost,int count){
        PacketRepair.Encoder sender=new PacketRepair.Encoder();
        PacketRepair.Decoder receiver=new PacketRepair.Decoder(stride);
        byte[][] history=new byte[PacketRepair.HISTORY][];
        byte[][] restored=new byte[count][];
        Random random=new Random(42);
        for(int number=0;number<firstLost+count+PacketRepair.GROUP*stride;number++){
            byte[] audio=new byte[PacketRepair.AUDIO_BYTES];
            random.nextBytes(audio);
            ByteBuffer.wrap(audio).putInt(12,number);
            history[number%history.length]=audio;
            boolean ready=stride==1?sender.add(audio,number):sender.interleave(history,number);
            // Losing a transmission also loses the parity sent alongside it.
            if(number>=firstLost && number<firstLost+count)continue;
            receiver.add(number,audio,false);
            if(!ready)continue;
            int base=ByteBuffer.wrap(sender.parity).getInt(4);
            PacketRepair.Decoder.Slot slot=receiver.add(base,sender.parity,true);
            if(slot!=null)restored[slot.missing-firstLost]=slot.bytes.clone();
            if(receiver.add(base,sender.parity,true)!=null)throw new AssertionError("Repeated parity");
        }
        for(int i=0;i<count;i++){
            byte[] original=history[(firstLost+i)%history.length];
            if(!Arrays.equals(original,restored[i]))throw new AssertionError("Missing or corrupt packet "+(firstLost+i));
        }
    }

    public static void main(String[] args){
        for(int start=120;start<132;start++){
            for(int count=1;count<=PacketRepair.STRIDE;count++)run(PacketRepair.STRIDE,start,count);
        }
        // Legacy parity is sent with the last packet of a group.
        run(1,120,1);
        run(1,121,1);
        System.out.println("PASS: consecutive losses, history wrap, duplicate parity and legacy groups");
    }
}
