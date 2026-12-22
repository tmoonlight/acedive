using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Diagnostics;

namespace ACEDive;

internal sealed record Frame(int Width, int Height, byte[] Png)
{
    public static Frame Encode(Bitmap source)
    {
        double ratio = Math.Min(1, 1440d / Math.Max(source.Width, source.Height));
        int w = Math.Max(1, (int)Math.Round(source.Width * ratio));
        int h = Math.Max(1, (int)Math.Round(source.Height * ratio));
        using var image = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(image))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(source, new Rectangle(0, 0, w, h));
        }
        using var stream = new MemoryStream();
        image.Save(stream, ImageFormat.Png);
        return new Frame(w, h, stream.ToArray());
    }

    public Point Map(Point p, Rectangle window)
    {
        if (p.X < 0 || p.Y < 0 || p.X >= Width || p.Y >= Height)
            throw new DiveError("标注超出窗口");
        return new(window.X + (int)((p.X + 0.5) * window.Width / Width),
                   window.Y + (int)((p.Y + 0.5) * window.Height / Height));
    }
}

internal sealed record Step(string Action, string Label, Point? Target, Size Region, string Value, int Delta)
{
    public IReadOnlyList<Mark> Marks { get; init; } = [];
    public int Seconds { get; init; } = 30;
    public bool Writes => Action is "click" or "scroll" or "key" or "type";
    public string Summary => Action switch
    {
        "click" => "点击标记处",
        "scroll" => Delta == 1 ? "向上滚动一格" : "向下滚动一格",
        "type" => "输入「" + Value + "」",
        "key" => "按下 " + Value,
        _ => Label
    };

    public static readonly Dictionary<string, ushort> Keys = new(StringComparer.Ordinal)
    {
        ["Tab"] = 9, ["Enter"] = 13, ["Escape"] = 27, ["Left"] = 37,
        ["Up"] = 38, ["Right"] = 39, ["Down"] = 40
    };

    public static Step Parse(string response, int width, int height, bool guide)
    {
        static DiveError Invalid() => new("模型未返回有效的单步指令，请重试");
        var text = response.Trim();
        string fence = new((char)96, 3);
        if (text.StartsWith(fence, StringComparison.Ordinal) && text.EndsWith(fence, StringComparison.Ordinal) &&
            text.IndexOf('\n') is int nl && nl > 0 && nl < text.Length - 3)
            text = text[(nl + 1)..^3].Trim();
        using var doc = JsonDocument.Parse(text);
        var obj = doc.RootElement;
        if (obj.ValueKind != JsonValueKind.Object) throw Invalid();
        var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in obj.EnumerateObject()) if (!unique.Add(entry.Name)) throw Invalid();
        string Get(string k, int max)
        {
            if (!obj.TryGetProperty(k, out var t) || t.ValueKind != JsonValueKind.String ||
                t.GetString() is not string value || string.IsNullOrWhiteSpace(value) || value.Length > max ||
                value.Any(ch => char.IsControl(ch) || ch is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069'))
                throw Invalid();
            return value;
        }
        int Number(string k, int min, int max)
        {
            if (!obj.TryGetProperty(k, out var n) || n.ValueKind != JsonValueKind.Number ||
                !n.TryGetInt32(out var i) || i < min || i > max) throw Invalid();
            return i;
        }

        var action = Get("action", 12);
        var label = Get("label", 96);
        if (guide && action == "click") action = "point";
        if (guide && action is not ("point" or "annotate" or "ask" or "done")) throw Invalid();
        Point? target = null;
        var region = Size.Empty;
        int delta = 0;
        string value = "";
        switch (action)
        {
            case "annotate":
                if (!obj.TryGetProperty("items", out var items)) throw Invalid();
                return new Step(action,label,null,default,"",0) {
                    Marks=Mark.Read(items,width,height),
                    Seconds=unique.Contains("seconds") ? Number("seconds",1,180) : 30
                };
            case "point":
            case "click":
            case "scroll":
                target = new Point(Number("x", 0, width-1), Number("y", 0, height-1));
                if (unique.Contains("width") || unique.Contains("height"))
                    region = new Size(Number("width", 1, width), Number("height", 1, height));
                if (action == "scroll" && (delta = Number("delta", -1, 1)) == 0) throw Invalid();
                break;
            case "type": value = Get("text", 120); break;
            case "key":
                value = Get("key", 12);
                if (!Keys.ContainsKey(value)) throw Invalid();
                break;
            case "ask":
            case "done": break;
            default: throw Invalid();
        }
        return new Step(action, label, target, region, value, delta);
    }
}

internal static class Probe
{
    public static async Task<string> Run(Model profile, IBrain brain, CancellationToken token)
    {
        using var image = new Bitmap(960, 540);
        int x = Random.Shared.Next(120, 840), y = Random.Shared.Next(90, 450);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.WhiteSmoke);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillEllipse(Brushes.RoyalBlue, x - 38, y - 38, 76, 76);
            g.FillRectangle(Brushes.Coral, 30, 35, 54, 54);
        }
        var frame = Frame.Encode(image);
        var elapsed = Stopwatch.StartNew();
        var step = await brain.Next(profile, "用 point 指向蓝色圆形的中心。", "", true, frame, token);
        if (step.Target is not Point p || Math.Pow(x-p.X,2)+Math.Pow(y-p.Y,2) > 38*38)
            throw new DiveError("已连接，未命中测试图的蓝色圆点");
        return $"{profile.Id} · 读图定位通过 · {elapsed.Elapsed.TotalSeconds:F1} 秒";
    }
}
