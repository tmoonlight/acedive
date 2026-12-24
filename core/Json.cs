using System.Collections;
using System.Globalization;
using System.Reflection;

namespace ACEDive;

// JSON for model replies, settings and MCP. .NET Framework 4.5 has nothing suitable
// built in: its parser keeps one of two duplicate names and rounds 1.5 to a whole
// number, and replies that decide where to click must not be repaired like that. Names
// and rules follow System.Text.Json, which earlier versions of ACEDive used.
internal enum JsonValueKind { Undefined, Object, Array, String, Number, True, False, Null }

internal sealed class JsonException(string message) : Exception(message);

internal readonly struct JsonProperty(string name,JsonElement value)
{
    public string Name { get; }=name;
    public JsonElement Value { get; }=value;
}

internal readonly struct JsonElement
{
    // List<JsonProperty>, List<JsonElement>, the string, or the number as written.
    private readonly object? content;
    internal JsonElement(JsonValueKind kind,object? content=null)
    {
        ValueKind=kind;
        this.content=content;
    }

    public JsonValueKind ValueKind { get; }

    private T As<T>(JsonValueKind kind)=>ValueKind==kind ? (T)content!
        : throw new InvalidOperationException($"JSON {ValueKind} is not {kind}");

    public IReadOnlyList<JsonProperty> EnumerateObject()=>As<List<JsonProperty>>(JsonValueKind.Object);
    public IReadOnlyList<JsonElement> EnumerateArray()=>As<List<JsonElement>>(JsonValueKind.Array);
    public int GetArrayLength()=>EnumerateArray().Count;
    public JsonElement this[int index]=>EnumerateArray()[index];

    // The last one wins, as in other parsers. EnumerateObject shows duplicates.
    public bool TryGetProperty(string name,out JsonElement value)
    {
        var all=EnumerateObject();
        for (int i=all.Count-1; i>=0; i--)
            if (all[i].Name==name) { value=all[i].Value; return true; }
        value=default;
        return false;
    }

    public JsonElement GetProperty(string name)=>TryGetProperty(name,out var value) ? value : throw new KeyNotFoundException(name);

    public string? GetString()=>ValueKind==JsonValueKind.Null ? null : As<string>(JsonValueKind.String);

    // Only a plain whole number. 1.0 and 1e2 are not.
    public bool TryGetInt64(out long value)=>
        long.TryParse(As<string>(JsonValueKind.Number),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out value);

    public bool TryGetInt32(out int value)
    {
        bool fits=TryGetInt64(out long wide) && wide is >=int.MinValue and <=int.MaxValue;
        value=fits ? (int)wide : 0;
        return fits;
    }

    public int GetInt32()=>TryGetInt32(out int value) ? value : throw new FormatException("not a whole number");

    internal string Number=>As<string>(JsonValueKind.Number);

    public override string ToString()=>ValueKind switch
    {
        JsonValueKind.String=>(string)content!,
        JsonValueKind.Undefined or JsonValueKind.Null=>"",
        _=>JsonSerializer.Serialize(this)
    };
}

internal sealed class JsonDocument : IDisposable
{
    private JsonDocument(JsonElement root)=>RootElement=root;
    public JsonElement RootElement { get; }
    public static JsonDocument Parse(string text)=>new(new JsonReader(text).Read());
    public static JsonDocument Parse(byte[] utf8)=>Parse(Decode(utf8,utf8.Length));
    public static JsonDocument Parse(Stream stream)
    {
        using var copy=new MemoryStream();
        stream.CopyTo(copy);
        return Parse(Decode(copy.GetBuffer(),(int)copy.Length));
    }
    public void Dispose() { }

    private static string Decode(byte[] utf8,int length)
    {
        int start=length>=3 && utf8[0]==0xef && utf8[1]==0xbb && utf8[2]==0xbf ? 3 : 0;
        try { return new UTF8Encoding(false,true).GetString(utf8,start,length-start); }
        catch (DecoderFallbackException) { throw new JsonException("not UTF-8"); }
    }
}

internal sealed class JsonReader(string text)
{
    // Deeper than any real document. Protects the stack.
    private const int MaxDepth=64;
    private int at;

    private JsonException Bad(string what)=>new($"JSON: {what} at {at}");

    internal JsonElement Read()
    {
        var value=Value(0);
        Space();
        return at==text.Length ? value : throw Bad("extra text");
    }

    private void Space()
    {
        while (at<text.Length && text[at] is ' ' or '\t' or '\n' or '\r') at++;
    }

    private bool Next(char c)
    {
        Space();
        if (at>=text.Length || text[at]!=c) return false;
        at++;
        return true;
    }

    private JsonElement Word(string word,JsonValueKind kind)
    {
        if (string.CompareOrdinal(text,at,word,0,word.Length)!=0) throw Bad("unknown word");
        at+=word.Length;
        return new JsonElement(kind);
    }

    private JsonElement Value(int depth)
    {
        if (depth>MaxDepth) throw Bad("too deep");
        Space();
        if (at>=text.Length) throw Bad("unexpected end");
        switch (text[at])
        {
            case '{': return Object(depth);
            case '[': return Array(depth);
            case '"': return new JsonElement(JsonValueKind.String,String());
            case 't': return Word("true",JsonValueKind.True);
            case 'f': return Word("false",JsonValueKind.False);
            case 'n': return Word("null",JsonValueKind.Null);
            default: return new JsonElement(JsonValueKind.Number,Number());
        }
    }

    private JsonElement Object(int depth)
    {
        at++;
        var entries=new List<JsonProperty>();
        if (Next('}')) return new JsonElement(JsonValueKind.Object,entries);
        do
        {
            Space();
            if (at>=text.Length || text[at]!='"') throw Bad("name expected");
            string name=String();
            if (!Next(':')) throw Bad("colon expected");
            entries.Add(new JsonProperty(name,Value(depth+1)));
        }
        while (Next(','));
        return Next('}') ? new JsonElement(JsonValueKind.Object,entries) : throw Bad("object not closed");
    }

    private JsonElement Array(int depth)
    {
        at++;
        var items=new List<JsonElement>();
        if (Next(']')) return new JsonElement(JsonValueKind.Array,items);
        do items.Add(Value(depth+1));
        while (Next(','));
        return Next(']') ? new JsonElement(JsonValueKind.Array,items) : throw Bad("array not closed");
    }

    private bool Digits()
    {
        int start=at;
        while (at<text.Length && text[at] is >= '0' and <= '9') at++;
        return at>start;
    }

    private string Number()
    {
        int start=at;
        if (text[at]=='-') at++;
        int first=at;
        if (!Digits() || text[first]=='0' && at>first+1) throw Bad("bad number");
        if (at<text.Length && text[at]=='.')
        {
            at++;
            if (!Digits()) throw Bad("bad number");
        }
        if (at<text.Length && text[at] is 'e' or 'E')
        {
            at++;
            if (at<text.Length && text[at] is '+' or '-') at++;
            if (!Digits()) throw Bad("bad number");
        }
        return text.Substring(start,at-start);
    }

    private string String()
    {
        int start=++at;
        // Most strings have nothing to unescape.
        while (at<text.Length && text[at]!='"' && text[at]!='\\' && text[at]>=' ') at++;
        if (at<text.Length && text[at]=='"') return Whole(text.Substring(start,at++-start));
        var result=new StringBuilder(text,start,at-start,Math.Max(16,at-start+32));
        while (true)
        {
            if (at>=text.Length) throw Bad("string not closed");
            char c=text[at++];
            if (c=='"') return Whole(result.ToString());
            if (c<' ') throw Bad("control character in a string");
            if (c!='\\') { result.Append(c); continue; }
            if (at>=text.Length) throw Bad("string not closed");
            result.Append(text[at++] switch
            {
                '"'=>'"','\\'=>'\\','/'=>'/','b'=>'\b','f'=>'\f','n'=>'\n','r'=>'\r','t'=>'\t',
                'u'=>Hex(),_=>throw Bad("unknown escape")
            });
        }
    }

    private char Hex()
    {
        int code=0;
        for (int i=0; i<4; i++,at++)
        {
            int digit=at>=text.Length ? -1 : text[at] switch
            {
                >= '0' and <= '9' and var c=>c-'0',
                >= 'a' and <= 'f' and var c=>c-'a'+10,
                >= 'A' and <= 'F' and var c=>c-'A'+10,
                _=>-1
            };
            if (digit<0) throw Bad("bad escape");
            code=code*16+digit;
        }
        return (char)code;
    }

    // Half of a surrogate pair is not a character.
    private string Whole(string value)
    {
        for (int i=0; i<value.Length; i++)
        {
            if (!char.IsSurrogate(value[i])) continue;
            if (!char.IsHighSurrogate(value[i]) || ++i>=value.Length || !char.IsLowSurrogate(value[i])) throw Bad("half a character");
        }
        return value;
    }
}

internal static class JsonSerializer
{
    private const BindingFlags Visible=BindingFlags.Public|BindingFlags.Instance;

    // Pure ASCII, so it survives any console or pipe encoding.
    public static string Serialize(object? value)
    {
        var text=new StringBuilder();
        Write(text,value);
        return text.ToString();
    }

    public static byte[] SerializeToUtf8Bytes(object? value)=>Encoding.ASCII.GetBytes(Serialize(value));
    public static JsonDocument SerializeToDocument(object? value)=>JsonDocument.Parse(Serialize(value));

    private static void Write(StringBuilder text,object? value)
    {
        switch (value)
        {
            case null: text.Append("null"); break;
            case string s: Quote(text,s); break;
            case bool flag: text.Append(flag ? "true" : "false"); break;
            case int or long or uint or short or ushort or byte:
                text.Append(((IFormattable)value).ToString(null,CultureInfo.InvariantCulture));
                break;
            case double number:
                if (double.IsNaN(number) || double.IsInfinity(number)) throw new ArgumentException("not a JSON number");
                text.Append(number.ToString("R",CultureInfo.InvariantCulture));
                break;
            case DateTimeOffset time:
                Quote(text,time.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz",CultureInfo.InvariantCulture));
                break;
            case JsonElement element: Write(text,element); break;
            case IDictionary map: Members(text,map.Keys.Cast<string>().Select((string,object?) (k)=>(k,map[k]))); break;
            case IEnumerable list:
                text.Append('[');
                bool more=false;
                foreach (var item in list)
                {
                    if (more) text.Append(',');
                    more=true;
                    Write(text,item);
                }
                text.Append(']');
                break;
            default:
                Members(text,value.GetType().GetProperties(Visible).Where(p=>p.GetIndexParameters().Length==0)
                    .Select((string,object?) (p)=>(p.Name,p.GetValue(value,null))));
                break;
        }
    }

    private static void Write(StringBuilder text,JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object: Members(text,element.EnumerateObject().Select(p=>(p.Name,(object?)p.Value))); break;
            case JsonValueKind.Array: Write(text,(object)element.EnumerateArray()); break;
            case JsonValueKind.String: Quote(text,element.GetString()!); break;
            case JsonValueKind.Number: text.Append(element.Number); break;
            case JsonValueKind.True: text.Append("true"); break;
            case JsonValueKind.False: text.Append("false"); break;
            case JsonValueKind.Null: text.Append("null"); break;
            default: throw new InvalidOperationException("no JSON value");
        }
    }

    private static void Members(StringBuilder text,IEnumerable<(string Name,object? Value)> members)
    {
        text.Append('{');
        bool more=false;
        foreach (var (name,value) in members)
        {
            if (more) text.Append(',');
            more=true;
            Quote(text,name);
            text.Append(':');
            Write(text,value);
        }
        text.Append('}');
    }

    private static void Quote(StringBuilder text,string value)
    {
        text.Append('"');
        int done=0;
        for (int i=0; i<value.Length; i++)
        {
            char c=value[i];
            if (c is >= ' ' and < (char)127 && c!='"' && c!='\\') continue;
            text.Append(value,done,i-done);
            done=i+1;
            if (c is '"' or '\\') text.Append('\\').Append(c);
            else if (c=='\n') text.Append("\\n");
            else text.Append("\\u").Append(((int)c).ToString("x4",CultureInfo.InvariantCulture));
        }
        text.Append(value,done,value.Length-done).Append('"');
    }

    public static T? Deserialize<T>(byte[] utf8) { using var doc=JsonDocument.Parse(utf8); return Read<T>(doc.RootElement); }
    public static T? Deserialize<T>(Stream stream) { using var doc=JsonDocument.Parse(stream); return Read<T>(doc.RootElement); }
    private static T? Read<T>(JsonElement element)=>(T?)Read(element,typeof(T));

    // Records only. Every name is a parameter of the record. A missing one keeps its
    // default, and names the record does not know are skipped.
    private static object? Read(JsonElement element,Type type)
    {
        bool Is(JsonValueKind kind)=>element.ValueKind==kind;
        JsonException Mismatch()=>new($"JSON {element.ValueKind} does not fit {type.Name}");
        if (Is(JsonValueKind.Null)) return type.IsValueType ? throw Mismatch() : null;
        if (type==typeof(string)) return Is(JsonValueKind.String) ? element.GetString() : throw Mismatch();
        if (type==typeof(bool)) return Is(JsonValueKind.True) || (Is(JsonValueKind.False) ? false : throw Mismatch());
        if (type==typeof(DateTimeOffset))
            return Is(JsonValueKind.String) && DateTimeOffset.TryParse(element.GetString(),CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,out var time) ? time : throw Mismatch();
        if (type.IsArray)
        {
            if (!Is(JsonValueKind.Array)) throw Mismatch();
            var items=element.EnumerateArray();
            var array=System.Array.CreateInstance(type.GetElementType()!,items.Count);
            for (int i=0; i<items.Count; i++) array.SetValue(Read(items[i],type.GetElementType()!),i);
            return array;
        }
        if (!Is(JsonValueKind.Object)) throw Mismatch();
        var create=type.GetConstructors(Visible).OrderByDescending(c=>c.GetParameters().Length).First();
        return create.Invoke(create.GetParameters().Select(p=>element.TryGetProperty(p.Name!,out var value)
            ? Read(value,p.ParameterType)
            : p.IsOptional ? p.DefaultValue
            : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray());
    }
}
