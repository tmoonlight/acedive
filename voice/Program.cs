namespace ACEDive.Speech;

internal static class Program
{
    private static int Main(string[] args)
    {
        Web.Prepare();
        Child.KeepOwnPipes();
        return Dictate.Run(args).GetAwaiter().GetResult();
    }
}
