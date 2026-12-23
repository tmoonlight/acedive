namespace ACEDive;

// The last few exchanges, so an answer to a question still knows the question.
// Kept in memory only.
internal sealed class Talk(Func<long>? clock=null)
{
    private const int Kept=3;
    private static readonly TimeSpan Fresh=TimeSpan.FromMinutes(10);
    private readonly Func<long> now=clock ?? (()=>Environment.TickCount64);
    private readonly List<(long At,string Asked,string Answered)> turns=[];

    internal void Add(string asked,string answered)
    {
        turns.Add((now(),asked,answered));
        if (turns.Count>Kept) turns.RemoveAt(0);
    }

    internal IEnumerable<string> Recall() => turns.Where(t=>now()-t.At<Fresh.TotalMilliseconds)
        .Select(t=>"Earlier the user said: "+t.Asked+"\nand you answered: "+t.Answered);
}
