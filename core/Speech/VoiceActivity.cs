namespace ACEDive.Speech;

// Secondary onset evidence for a weak Silero stream. Use the original PCM,
// not the amplified analysis signal, to measure contrast with recent room noise.
internal sealed class VoiceActivity
{
    private const int Window=14; // 448 ms at 16 kHz
    private readonly double[] recent=new double[64],sorted=new double[64];
    private readonly int[] periods=new int[Window];
    private readonly float[] centered=new float[Segments.Frame];
    private int index,count,cursor;
    private double floor;
    public bool Voiced { get; private set; }

    public bool Observe(short[] block,bool speaking)
    {
        double sum=0,energy=0;
        foreach (short sample in block) { sum+=sample; energy+=(double)sample*sample; }
        double mean=sum/block.Length;
        double rms=Math.Sqrt(Math.Max(0,energy/block.Length-mean*mean));
        if (!speaking)
        {
            recent[index++%recent.Length]=rms;
            count=Math.Min(recent.Length,count+1);
            if (index%4==0)
            {
                Array.Copy(recent,sorted,count);
                Array.Sort(sorted,0,count);
                floor=sorted[count/4];
                index%=recent.Length;
            }
        }

        int period=0;
        if (count>=16 && rms>Math.Max(12,floor*(speaking?1.65:2.0)))
        {
            for (int i=0;i<block.Length;i++) centered[i]=(float)(block[i]-mean);
            period=FindPeriod();
        }
        Voiced=period!=0;
        if (speaking) return false;
        periods[cursor]=period;
        cursor=(cursor+1)%Window;
        if (!Voiced) return false;
        int matches=0,low=int.MaxValue,high=0;
        foreach (int value in periods)
        {
            if (value==0) continue;
            matches++;
            low=Math.Min(low,value);
            high=Math.Max(high,value);
        }
        // A stationary hum and single impulses are not speech. Require
        // several correlated frames with a changing fundamental period.
        return matches>=4 && high-low>=Math.Max(3,low/20);
    }

    private int FindPeriod()
    {
        // Reject isolated impulses and narrow pure tones. Speech has harmonics
        // and needs multiple cycles in the sample window.
        double power=0,adjacent=0,peak=0;
        for (int i=1;i<centered.Length;i++)
        {
            double sample=centered[i];
            power+=sample*sample;
            adjacent+=sample*centered[i-1];
            peak=Math.Max(peak,Math.Abs(sample));
        }
        if (power<=0 || adjacent<.38*power || peak*peak*centered.Length<2.25*power ||
            peak*peak*centered.Length>90*power) return 0;
        const int span=320;
        double left=0;
        for (int i=0;i<span;i++) left+=centered[i]*centered[i];
        if (left==0) return 0;
        double best=.55;
        int period=0;
        for (int lag=40;lag<=192;lag+=2)
        {
            double right=0,cross=0;
            for (int i=0;i<span;i++)
            {
                double y=centered[i+lag];
                cross+=centered[i]*y;
                right+=y*y;
            }
            if (right==0) continue;
            double correlation=cross/Math.Sqrt(left*right);
            if (correlation>best)
            {
                best=correlation;
                period=lag;
            }
        }
        return period;
    }

    public void End()=>Array.Clear(periods,0,periods.Length);
}
