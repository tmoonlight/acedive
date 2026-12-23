namespace ACEDive;

// Where the time of a task went. Local only, and only numbers and fixed names: no
// goal, label, typed text, coordinates or window titles.
internal static class Trace
{
    private const long Limit=512*1024;
    private static readonly object gate=new();
    // Null turns it off.
    internal static string? FileName { get; set; }

    internal static void Write(object entry)
    {
        if (FileName is not string file) return;
        try
        {
            lock (gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                if (File.Exists(file) && new FileInfo(file).Length>Limit) File.Move(file,file+".old",true);
                File.AppendAllText(file,DateTime.Now.ToString("MM-dd HH:mm:ss.fff ")+JsonSerializer.Serialize(entry)+"\n");
            }
        }
        // Another ACEDive may hold the file. Losing a line never stops a task.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
