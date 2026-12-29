using System;

// One instance per outgoing stream. Both channels share the same gain envelope.
sealed class OutputGain {
    public const int MaximumDb=36;
    double previous=1;
    double heldPeak;

    // Returns the original peak for Windows capture diagnostics.
    public int Apply(byte[] pcm,int decibels){
        int peak=0;
        for(int i=0;i<pcm.Length;i+=2)
            peak=Math.Max(peak,Math.Abs((int)BitConverter.ToInt16(pcm,i)));

        // Look at the whole 5 ms packet before amplifying. Reduce gain immediately
        // for transients, then release gradually across subsequent packets.
        heldPeak=Math.Max(peak,heldPeak*0.98);
        if(decibels==0 && previous==1)return peak;
        double requested=Math.Pow(10,Math.Max(0,Math.Min(MaximumDb,decibels))/20.0);
        double limit=Math.Max(1,32767.0/Math.Max(1,heldPeak));
        double start=Math.Min(previous,limit);
        double end=Math.Min(requested,limit);
        int frames=pcm.Length/4;
        for(int frame=0;frame<frames;frame++){
            double gain=start+(end-start)*(frame+1)/frames;
            for(int offset=frame*4;offset<frame*4+4;offset+=2){
                int sample=(int)Math.Round(BitConverter.ToInt16(pcm,offset)*gain);
                pcm[offset]=(byte)sample;
                pcm[offset+1]=(byte)(sample>>8);
            }
        }
        previous=end;
        return peak;
    }
}
