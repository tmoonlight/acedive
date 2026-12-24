namespace ACEDive.Speech;

// WinMM normally returns a full header. Some devices also return partial buffers.
internal sealed class CaptureFrames(Action<short[]> deliver)
{
    private short[] block=new short[Segments.Frame];
    private int used;

    public void Add(short[] samples)=>Add(samples,0,samples.Length);
    public void Add(short[] samples,int start,int count)
    {
        while (count>0)
        {
            int n=Math.Min(count,block.Length-used);
            Array.Copy(samples,start,block,used,n);
            used+=n;
            start+=n;
            count-=n;
            if (used!=block.Length) continue;
            var complete=block;
            block=new short[Segments.Frame];
            used=0;
            deliver(complete);
        }
    }
}

internal sealed class InputMonitor(Action<string> emit)
{
    private int peak,frames,silent,active,gap;
    private bool missing,voiced;
    private readonly int[] history=new int[20],ordered=new int[20];
    private int position,seen,threshold=328;

    public void Add(short[] frame,bool speech=false)
    {
        voiced|=speech;
        foreach (short sample in frame) peak=Math.Max(peak,Math.Abs((int)sample));
        if (++frames<4) return;
        emit("LEVEL "+Dictate.Level(peak));
        silent=peak<=2 ? Math.Min(32,silent+1) : 0;
        if (missing!=(silent>=32))
        {
            missing=!missing;
            emit(missing ? "NO_SIGNAL" : "SIGNAL");
        }
        if (voiced) active=gap=0;
        else
        {
            // Re-estimate the floor even after a prolonged burst. A steady fan
            // must not permanently disable feedback for the next utterance.
            history[position]=peak;
            position=(position+1)%history.Length;
            seen=Math.Min(history.Length,seen+1);
            if (active==0 || active>=40)
            {
                Array.Copy(history,ordered,seen);
                Array.Sort(ordered,0,seen);
                threshold=seen<8 ? 328 : Math.Max(64,ordered[seen/4]*2);
            }
            if (peak>=threshold) { active=Math.Min(40,active+1); gap=0; }
            else if (active>0 && ++gap>=5)
            {
                if (active>=3 && active<40) emit("NO_VOICE");
                active=gap=0;
            }
        }
        voiced=false;
        peak=frames=0;
    }
}
