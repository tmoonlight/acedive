namespace ACEDive;

// Decides when a page has finished drawing. A picture taken halfway through is out
// of date by the time the model answers, and that costs another whole request.
internal sealed class Calm
{
    internal const int Patience=1200;
    private byte[]? last;
    private long since;
    private bool drew;
    private int limit=Patience;

    internal void Begin() { last=null; since=0; drew=false; }

    // Feed one coarse picture. True once nothing moved for a moment, or time is up.
    internal bool Add(byte[]? now,long elapsed)
    {
        bool same=now!=null && last!=null && now.Length==last.Length && Alike(last,now);
        if (!same)
        {
            since=elapsed;
            // Pages often show an empty outline first and fill it a little later.
            drew|=last!=null;
        }
        last=now;
        if (elapsed-since>=(drew ? 300 : 110)) { limit=Patience; return true; }
        if (elapsed<limit) return false;
        // Something plays here all the time. Do not wait in full before every step.
        limit=200;
        return true;
    }

    // A spinner or a blinking caret covers a few cells and does not count.
    private static bool Alike(byte[] a,byte[] b)
    {
        int moved=0;
        for (int i=0; i+2<a.Length; i+=4)
            if (Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>48) moved++;
        return moved*4<=a.Length/250;
    }
}
