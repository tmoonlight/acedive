using System.Drawing;

namespace ACEDive;

internal sealed record Mark(string Kind,Point[] Points,string Color,string Text,int Size)
{
    public static List<Mark> Read(JsonElement items,int width,int height)
    {
        static DiveError Invalid() => new("标注格式或位置无效，请重试");
        if (items.ValueKind!=JsonValueKind.Array || items.GetArrayLength() is <1 or >24) throw Invalid();
        static int Int(JsonElement field, int max)
        {
            if (field.ValueKind!=JsonValueKind.Number || !field.TryGetInt32(out int n) || n<0 || n>=max)
                throw Invalid();
            return n;
        }
        List<Mark> marks=[];
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind!=JsonValueKind.Object) throw Invalid();
            JsonElement Field(string name) => item.TryGetProperty(name,out var f) ? f : throw Invalid();
            string Str(string name,string fallback = "")
            {
                if (!item.TryGetProperty(name,out var f)) return fallback;
                if (f.ValueKind!=JsonValueKind.String) throw Invalid();
                return f.GetString()!;
            }
            Point PointAt(string suffix) => new(Int(Field("x"+suffix),width),Int(Field("y"+suffix),height));
            string kind=Str("kind");
            var color=Str("color",kind=="text"?"black":"blue");
            if (color is not ("red" or "blue" or "orange" or "purple" or "green" or "black")) throw Invalid();
            Point[] points;
            string text="";
            int size=19;
            switch(kind)
            {
                case "text":
                    points=[PointAt("")];
                    text=Str("text").Trim();
                    if (text.Length is 0 or >300 || text.Any(c=>char.IsControl(c) && c!='\n' ||
                        c is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069')) throw Invalid();
                    if (item.TryGetProperty("size",out var s)) size=Int(s,45);
                    if (size<12) throw Invalid();
                    break;
                case "rect": case "ellipse": case "line": case "arrow":
                    var from=PointAt("");
                    var to=PointAt("2");
                    if (from==to || (kind is "rect" or "ellipse" && (from.X==to.X || from.Y==to.Y))) throw Invalid();
                    points=[from,to];
                    break;
                case "stroke":
                    var list=Field("points");
                    if (list.ValueKind!=JsonValueKind.Array || list.GetArrayLength() is <2 or >128) throw Invalid();
                    points=list.EnumerateArray().Select(p=>p.ValueKind==JsonValueKind.Array && p.GetArrayLength()==2
                        ? new Point(Int(p[0],width),Int(p[1],height)) : throw Invalid()).ToArray();
                    break;
                default: throw Invalid();
            }
            marks.Add(new Mark(kind,points,color,text,size));
        }
        return marks;
    }
}
