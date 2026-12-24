namespace ACEDive.Speech;

// Keep the analysis level separate from the captured PCM. A changing gain is
// useful for detection, but would also bring up pauses inside a spoken command.
internal sealed class SpeechLevel
{
    private const int AnalysisTarget=4096, PhraseTarget=8192;
    private const int MaxAnalysisGain=32, MaxPhraseGain=64;
    private float envelope;

    private static int Peak(short[] samples,int start,int count)
    {
        int peak=0;
        for (int i=start; i<start+count; i++) peak=Math.Max(peak,Math.Abs((int)samples[i]));
        return peak;
    }

    public void Analyze(short[] block,float[] destination)
    {
        // Fast attack prevents overshoot. With a 32 ms half-life even a
        // full-scale click decays to the maximum gain in 256 ms, inside
        // the detector's 320 ms lead buffer.
        envelope=Math.Max(Peak(block,0,block.Length),envelope*.5f);
        float gain=Num.Clamp(AnalysisTarget/Math.Max(1f,envelope),1f,MaxAnalysisGain);
        for (int i=0;i<block.Length;i++) destination[i]=block[i]*(gain/32768f);
    }

    public void Reset()=>envelope=0;

    // The worker exclusively owns this copy of the finished utterance.
    public static void Normalize(short[] samples)
    {
        if (samples.Length==0) return;
        int[] peaks=new int[(samples.Length+Segments.Frame-1)/Segments.Frame];
        for (int i=0;i<peaks.Length;i++)
        {
            int start=i*Segments.Frame;
            peaks[i]=Peak(samples,start,Math.Min(Segments.Frame,samples.Length-start));
        }
        Array.Sort(peaks);
        // A single key click or a plosive should not set the level of an
        // entire sentence. Use the 90th percentile of the frame peaks.
        int reference=peaks[peaks.Length-1-peaks.Length/10];
        if (reference==0 || reference>=PhraseTarget) return;
        double gain=Math.Min(MaxPhraseGain,(double)PhraseTarget/reference);
        const int knee=24576,room=short.MaxValue-knee;
        for (int i=0;i<samples.Length;i++)
        {
            double amplified=samples[i]*gain;
            double excess=Math.Abs(amplified)-knee;
            if (excess>0)
                amplified=Math.Sign(amplified)*(knee+room*excess/(room+excess));
            samples[i]=(short)Math.Round(amplified);
        }
    }
}
