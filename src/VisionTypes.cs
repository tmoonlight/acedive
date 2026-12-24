using System.Drawing;
using System.Drawing.Drawing2D;
using System.Diagnostics;

namespace ACEDive;

internal sealed record Step(string Action, string Label, Point? Target, Size Region, string Value, int Delta)
{
    public IReadOnlyList<Mark> Marks { get; init; } = [];
    public int Seconds { get; init; } = 30;
    // More actions from the same reply, all chosen from the same image.
    public IReadOnlyList<Step> Then { get; init; } = [];
    // Where the words in Value go on the screen. Null for the usual place.
    public Point? Place { get; init; }
    public bool Speaks => Action is "done" or "ask" or "say";
    public const int MaxSteps = 8;
    public bool Clicks => Action is "click" or "double_click" or "right_click";
    public bool Writes => Clicks || Action is "scroll" or "key" or "type";
    // Goes into the history the model reads.
    public string Summary => Action switch
    {
        "click" => "点击 " + At,
        "double_click" => "双击 " + At,
        "right_click" => "右键点击 " + At,
        "scroll" => (Delta > 0 ? "向上滚动 " : "向下滚动 ") + Math.Abs(Delta) + " 格",
        "type" => "输入「" + Value + "」",
        "key" => "按下 " + Value,
        "wait" => "等待 " + Delta + " 毫秒",
        _ => Label
    };
    private string At => Target is Point p ? $"({p.X},{p.Y})" : "标记处";

    // The model picked the same thing again on a newer image. Labels may differ. It
    // may aim at another part of the same wide button, but not at another row.
    public bool Repeats(Step earlier) =>
        Action == earlier.Action && Value == earlier.Value && Delta == earlier.Delta &&
        (Target is Point a && earlier.Target is Point b
            ? Math.Abs(a.X-b.X) <= 40 && Math.Abs(a.Y-b.Y) <= 12
            : Target == earlier.Target);

    public static Step Parse(string response, int width, int height, bool guide)
    {
        var text = response.Trim();
        string fence = new((char)96, 3);
        if (text.StartsWith(fence, StringComparison.Ordinal) && text.EndsWith(fence, StringComparison.Ordinal) &&
            text.IndexOf('\n') is int nl && nl > 0 && nl < text.Length - 3)
            text = text[(nl + 1)..^3].Trim();
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw Invalid();
        if (!root.TryGetProperty("steps", out var list)) return ParseOne(root, width, height, guide, "");
        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() is 0 or > MaxSteps) throw Invalid();
        string shared = Names(root).Contains("label") ? Text(root, "label", 96) : "";
        var steps = list.EnumerateArray().Select(item => ParseOne(item, width, height, guide, shared)).ToList();
        // Directions show one place at a time.
        if (guide) return steps[0];
        // Whether the task is finished, or what to show next, is judged on the screen
        // after these actions. Anything the model said about it in advance is dropped.
        int count = steps.FindIndex(s => !s.Writes && s.Action is not ("wait" or "say"));
        if (count >= 0 && !steps.Take(count).Any(s => s.Writes))
        {
            // Nothing changes the screen first, so the ending holds. Keep what was said before it.
            var end = steps[count];
            var said = steps.Take(count).Where(s => s.Action == "say").ToList();
            return !end.Speaks || end.Value != "" || said.Count == 0 ? end
                : end with { Value = string.Join("\n", said.Select(s => s.Value)), Place = said[0].Place };
        }
        return steps[0] with { Then = steps.GetRange(1, (count < 0 ? steps.Count : count) - 1) };
    }

    private static DiveError Invalid() => new("模型未返回有效的指令，请重试");

    private static HashSet<string> Names(JsonElement obj)
    {
        var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in obj.EnumerateObject()) if (!unique.Add(entry.Name)) throw Invalid();
        return unique;
    }

    private static string Plain(string value, bool lines) =>
        lines ? value.Replace("\r\n", "\n").Replace('\t', ' ').Trim() : value;

    private static string Text(JsonElement obj, string k, int max, bool lines = false)
    {
        if (!obj.TryGetProperty(k, out var t) || t.ValueKind != JsonValueKind.String ||
            Plain(t.GetString()!, lines) is not string value || string.IsNullOrWhiteSpace(value) || value.Length > max ||
            value.Any(ch => char.IsControl(ch) && !(lines && ch == '\n') || ch is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069'))
            throw Invalid();
        return value;
    }

    // label: the title of the whole reply, for steps without their own.
    private static Step ParseOne(JsonElement obj, int width, int height, bool guide, string shared)
    {
        if (obj.ValueKind != JsonValueKind.Object) throw Invalid();
        var unique = Names(obj);
        string Get(string k, int max) => Text(obj, k, max);
        int Number(string k, int min, int max)
        {
            if (!obj.TryGetProperty(k, out var n) || n.ValueKind != JsonValueKind.Number ||
                !n.TryGetInt32(out var i) || i < min || i > max) throw Invalid();
            return i;
        }

        int? Coordinate(string k) => obj.TryGetProperty(k, out var n) && n.ValueKind == JsonValueKind.Number &&
            n.TryGetInt32(out int i) && i >= 0 ? i : null;

        var action = Get("action", 12);
        // Only an outcome or a direction is read by the user.
        bool silent = unique.Contains("text") || action is "click" or "double_click" or "right_click" or "scroll" or "key" or "wait";
        var label = unique.Contains("label") || !(silent || shared != "") ? Get("label", 96) : shared;
        if (guide && action is "click" or "double_click" or "right_click") action = "point";
        if (guide && action is not ("point" or "annotate" or "ask" or "done" or "say")) throw Invalid();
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
            case "double_click":
            case "right_click":
            case "scroll":
                target = new Point(Number("x", 0, width-1), Number("y", 0, height-1));
                if (unique.Contains("width") || unique.Contains("height"))
                    region = new Size(Number("width", 1, width), Number("height", 1, height));
                if (action == "scroll" && (delta = Number("delta", -20, 20)) == 0) throw Invalid();
                break;
            case "type": value = Get("text", 1000); break;
            case "key":
                value = Get("key", 32);
                if (Keys.Read(value) == null) throw Invalid();
                break;
            case "wait": delta = Number("ms", 1, 5000); break;
            case "ask":
            case "done":
            case "say":
                if (action == "say" || unique.Contains("text")) value = Text(obj, "text", 1200, true);
                return new Step(action, label, null, default, value, 0) {
                    // Words are never lost over a bad position.
                    Place = Coordinate("x") is int left && Coordinate("y") is int top && left < width && top < height
                        ? new Point(left, top) : null
                };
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
        var random = new Random();
        int x = random.Next(120, 840), y = random.Next(90, 450);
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
