namespace ACEDive.Speech;

internal sealed class SpeechFault(string code) : Exception(code);

// A 512-sample window at 16 kHz is 32 ms. Keep the onset and the soft end
// of consonants, but don't send the whole silence interval for transcription.
internal sealed class Segments(Action onset,Action<short[]> submit,Action reset,Action tooLong)
{
    public const int Rate=16000, Frame=512, EndFrames=15;
    private const int PreRoll=10, StartFrames=5, Tail=8, MaxSamples=Rate*60;
    private readonly Queue<short[]> lead=new();
    private readonly List<short> audio=[];
    private readonly VoiceActivity activity=new();
    private uint evidence,weak;
    private int idleFrames;
    private int quiet;
    private bool speaking, overflow;
    internal bool Speaking=>speaking;

    public void Push(short[] block,float probability)
    {
        bool secondary=activity.Observe(block,speaking);
        if (!speaking)
        {
            if (probability>=.25f || activity.Voiced) idleFrames=0;
            else if (++idleFrames>=8*Rate/Frame)
            {
                // Refresh recurrent state on prolonged inactivity, not in
                // the middle of speech. Leave the raw lead buffer intact.
                idleFrames=0;
                reset();
            }
            lead.Enqueue(block);
            if (lead.Count>PreRoll+StartFrames) lead.Dequeue();
            // Tolerate up to two low-energy windows in a short onset.
            evidence=((evidence<<1) | (probability>=.55f?1u:0u)) & 0x7f;
            // Soft consonants may not produce five high scores within 224 ms.
            // Accumulate speech evidence over 480 ms, never trigger on raw volume.
            weak=((weak<<1) | (probability>=.30f?1u:0u)) & 0x7fff;
            bool strong=(evidence&1)!=0 && System.Numerics.BitOperations.PopCount(evidence)>=StartFrames;
            bool sustained=(weak&1)!=0 && System.Numerics.BitOperations.PopCount(weak)>=8;
            if (!strong && !sustained && !secondary) return;
            idleFrames=0;
            speaking=true;
            onset();
            while (lead.TryDequeue(out var part)) audio.AddRange(part);
            return;
        }
        if (!overflow) audio.AddRange(block);
        if (audio.Count>MaxSamples)
        {
            overflow=true;
            audio.Clear();
            tooLong();
        }
        quiet=probability<.25f && !activity.Voiced ? quiet+1 : 0;
        if (quiet<EndFrames) return;
        if (!overflow)
        {
            audio.RemoveRange(audio.Count-(EndFrames-Tail)*Frame,(EndFrames-Tail)*Frame);
            submit(audio.ToArray());
            audio.Clear();
        }
        speaking=overflow=false;
        quiet=0;
        evidence=weak=0;
        activity.End();
        reset();
    }
}
