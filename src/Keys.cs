namespace ACEDive;

// One key, or modifiers held around one key: "Enter", "Ctrl+A", "Win".
internal static class Keys
{
    private static readonly Dictionary<string,ushort> Holds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ctrl"]=17, ["Shift"]=16, ["Alt"]=18, ["Win"]=91
    };
    private static readonly Dictionary<string,ushort> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Tab"]=9, ["Enter"]=13, ["Escape"]=27, ["Esc"]=27, ["Space"]=32, ["Backspace"]=8, ["Delete"]=46,
        ["PageUp"]=33, ["PageDown"]=34, ["End"]=35, ["Home"]=36, ["Left"]=37, ["Up"]=38, ["Right"]=39, ["Down"]=40
    };

    // Virtual keys in the order they go down. Null when the name is unknown.
    internal static ushort[]? Read(string text)
    {
        var parts=text.Split('+').Select(part=>part.Trim()).ToArray();
        var result=new List<ushort>();
        for (int i=0; i<parts.Length; i++)
        {
            bool last=i==parts.Length-1;
            if (Holds.TryGetValue(parts[i],out ushort hold) && (!last || hold==91)) result.Add(hold);
            else if (last && Final(parts[i],i>0) is ushort key) result.Add(key);
            else return null;
        }
        return result.Distinct().Count()==result.Count ? result.ToArray() : null;
    }

    private static ushort? Final(string name,bool held)
    {
        if (Named.TryGetValue(name,out ushort key)) return key;
        if (name.Length is 2 or 3 && name[0] is 'F' or 'f' && int.TryParse(name[1..],out int f) && f is >= 1 and <= 12)
            return (ushort)(111+f);
        // A character on its own is text, not a key.
        return held && name.Length==1 && name[0] is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' ? char.ToUpperInvariant(name[0]) : null;
    }

    // Navigation keys share scan codes with the numeric keypad.
    internal static bool Extended(ushort key) => key is >= 33 and <= 40 or 46 or 91;
}
