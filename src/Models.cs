global using System;
global using System.Collections.Generic;
global using System.IO;
global using System.Linq;
global using System.Text;
global using System.Text.Json;
global using System.Threading;
global using System.Threading.Tasks;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace ACEDive;

internal sealed class DiveError(string message) : Exception(message);

internal sealed class Model
{
    public required string Name { get; init; }
    public required string Id { get; init; }
    public required Uri Endpoint { get; init; }
    public required bool Responses { get; init; }
    public required string Key { get; init; }
    public string Instructions { get; set; } = "";
    public string Origin => Endpoint.GetLeftPart(UriPartial.Authority);
    public override string ToString() => Name;
}

internal static class Profiles
{
    internal static string Option(string key)
    {
        var value = Environment.GetEnvironmentVariable("ACECODE_PLUGIN_OPTION_" + key.ToUpperInvariant())?.Trim() ?? "";
        return value.StartsWith("$" + "{user_config.", StringComparison.Ordinal) ? "" : value;
    }

    private static string ConfigPath()
    {
        string data = Environment.GetEnvironmentVariable("ACECODE_PLUGIN_DATA") ?? "";
        if (Path.IsPathFullyQualified(data))
        {
            var d = new DirectoryInfo(data);
            if (d.Name == "acedive" && d.Parent?.Name == "data" && d.Parent.Parent?.Name == "plugins" &&
                d.Parent.Parent.Parent is DirectoryInfo root)
                return Path.Combine(root.FullName, "config.json");
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".acecode", "config.json");
    }

    internal const string TerraId = "gpt-6.1-terra";
    public static string DefaultName => Option("model") is { Length: > 0 } name ? name : TerraId;
    public static bool Custom => Option("endpoint").Length != 0;

    // Never combine an endpoint supplied by a plugin with a credential from a saved profile.
    public static Model Connect(string name, string id, string url, string protocol, string key)
    {
        if (id.Length is 0 or > 256 || id.Any(char.IsControl)) throw new DiveError("请填写模型 ID");
        if (!Uri.TryCreate(url.TrimEnd('/'), UriKind.Absolute, out var uri) ||
            (uri.Scheme != "https" && uri.Scheme != "http") || uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new DiveError("请填写有效的模型服务地址");
        if (uri.Scheme == "http" && !uri.IsLoopback &&
            (!IPAddress.TryParse(uri.Host, out var ip) || !IsPrivateV4(ip)))
            throw new DiveError("公网接口须使用 HTTPS");
        var path = uri.AbsolutePath.TrimEnd('/');
        var responses = path.EndsWith("/responses", StringComparison.OrdinalIgnoreCase);
        var chat = path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase);
        if (!responses && !chat)
        {
            if (protocol.ToLowerInvariant() is not ("" or "responses" or "chat_completions"))
                throw new DiveError("协议请填写 responses 或 chat_completions");
            responses = protocol.Equals("responses", StringComparison.OrdinalIgnoreCase);
            uri = new Uri(uri.AbsoluteUri.TrimEnd('/') + (responses ? "/responses" : "/chat/completions"));
        }
        return new Model { Name = name, Id = id, Endpoint = uri, Key = key, Responses = responses };
    }

    private static bool IsPrivateV4(IPAddress address) => address.GetAddressBytes() switch
    {
        [10, _, _, _] or [192, 168, _, _] or [172, >= 16 and <= 31, _, _] => true,
        _ => false
    };

    private static string Str(this JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    private static JsonDocument Saved()
    {
        try
        {
            using var f = new FileStream(ConfigPath(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonDocument.Parse(f);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { throw new DiveError("无法读取 ACECode 模型，请检查配置或填写自定义接口"); }
    }

    private static IEnumerable<JsonElement> ProfilesIn(JsonDocument doc)
    {
        if (doc.RootElement.TryGetProperty("saved_models", out var rows) && rows.ValueKind == JsonValueKind.Array)
            foreach (var row in rows.EnumerateArray())
                if (row.ValueKind == JsonValueKind.Object && row.Str("provider") == "openai" &&
                    row.Str("model") != "" && row.Str("base_url") != "" && row.Str("name") != "" &&
                    !row.Str("name").StartsWith("(acecode:", StringComparison.Ordinal))
                    yield return row;
    }

    public static List<string> Names()
    {
        var result = new List<string> { DefaultName };
        if (!Custom)
        {
            try
            {
                using var doc = Saved();
                result.AddRange(ProfilesIn(doc).Select(v => v.Str("name")));
            }
            catch (DiveError) { }
        }
        return result.Distinct(StringComparer.Ordinal).ToList();
    }

    public static Model Resolve(string name)
    {
        if (Custom) return Connect(name, name, Option("endpoint"),
            Option("protocol") is { Length: > 0 } api ? api : "responses", Option("apiKey"));
        using var doc = Saved();
        return ResolveSaved(doc, name);
    }

    internal static Model ResolveSaved(JsonDocument doc, string name)
    {
        var rows = ProfilesIn(doc).ToArray();
        var matches = rows.Where(v => v.Str("name") == name).ToArray();
        if (name == TerraId)
        {
            // Model aliases in ACECode need not match their wire IDs. Only the
            // connection may be reused. Never retry with a different model.
            if (matches.Length == 0)
                matches = rows.Where(v => v.Str("model") == TerraId).ToArray();
            if (matches.Length == 0)
                matches = rows.Where(v => v.Str("models_dev_provider_id") == "acemodel" &&
                    v.Str("api_protocol") == "responses" &&
                    v.Str("model").StartsWith("gpt-", StringComparison.Ordinal) &&
                    v.Str("model").EndsWith("-terra", StringComparison.Ordinal)).ToArray();
            if (matches.Length != 1)
                throw new DiveError("无法确定 6.1 Terra 连接，请在 ACECode 中保存同名模型");
            var route = matches[0];
            return Connect(name, TerraId, route.Str("base_url"), route.Str("api_protocol"), route.Str("api_key"));
        }
        if (matches.Length != 1) throw new DiveError("请选择已保存的 OpenAI 兼容模型，或在插件设置中配置接口");
        var item = matches[0];
        return Connect(name, item.Str("model"), item.Str("base_url"), item.Str("api_protocol"), item.Str("api_key"));
    }
}

internal interface IBrain
{
    Task<Step> Next(Model profile, string goal, string history, bool guide, Frame frame, CancellationToken token);
}

internal sealed class Vision(HttpClient client) : IBrain
{
    internal static void VerifyTerra(string? reported)
    {
        if (reported == Profiles.TerraId) return;
        const string prefix = Profiles.TerraId + "-";
        if (reported != null && reported.StartsWith(prefix,StringComparison.Ordinal) &&
            DateOnly.TryParseExact(reported[prefix.Length..], "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
            return;
        throw new DiveError("服务未确认 6.1 Terra，已停止本次操作");
    }

    public static HttpClient CreateHttp() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    }) { Timeout = TimeSpan.FromSeconds(50), MaxResponseContentBufferSize = 2_000_000 };

    private const string Instruction = """
        You are ACEDive, a visual assistant for one Windows display.
        Return ONLY one JSON object. Use the user's language for a short, concrete label.
        Example shape: {"action":"point","x":410,"y":360,"label":"选择导出"}
        x,y MUST be integer PIXELS in the supplied image from its top left, not percentages.
        Aim at the visible center of a control. For a larger selected region add width and height
        in pixels centered at x,y. Choose just the NEXT step.
        For drawing, teaching, circling content or displaying text, use action "annotate". Return ALL
        requested marks in one response, with a brief task title as label, and optional seconds 1..180.
        Example: {"action":"annotate","label":"标出重点","seconds":30,"items":[
        {"kind":"ellipse","x":55,"y":120,"x2":265,"y2":178,"color":"red"},
        {"kind":"text","x":55,"y":195,"text":"这里是标题","size":20},
        {"kind":"arrow","x":300,"y":230,"x2":260,"y2":170,"color":"blue"}]}
        Up to 24 items. Text x,y is top left, size 12..44, max 300 characters per item.
        Rectangle and ellipse use opposite corners. Line and arrow use endpoints. Use kind
        "stroke" with points [[x,y],[x,y],...] for freehand, 2..128 points. All coordinates are
        integer image pixels inside the image. Use lowercase kinds text, rect, ellipse, line, arrow,
        stroke. Optional color red, blue, green, orange, purple, black. Place text away from the target.
        For multiple text lines, use separate text items.
        Other options: {"action":"ask","label":"请先展开菜单"} or {"action":"done","label":"已完成"}.
        Return done once the updated screen shows completion.
        """;
    private const string Assisted = """
        Execute tasks one action per reply. You receive the updated screen after each action.
        Use point for directions and annotate for on-screen text and drawings.
        Available actions: click (x,y), scroll (x,y and delta = 1 up or -1 down), type
        (text, no newline, into the focused field), key (key = Enter, Tab, Escape, Up, Down,
        Left or Right). Use label for each action.
        """;

    public async Task<Step> Next(Model profile, string goal, string history, bool guide, Frame frame, CancellationToken token)
    {
        string policy = Instruction + "\n" + (guide ? "GUIDE ONLY: return point, annotate, ask or done. Do not operate the desktop." : Assisted);
        if (Profiles.Option("instructions") is { Length: > 0 } instructions) policy += "\n" + instructions;
        if (profile.Instructions.Trim().Length>0) policy += "\n" + profile.Instructions;
        string prompt = $"Image: {frame.Width} x {frame.Height} pixels.\nGoal: {goal}\nPrevious steps:\n{history}";
        string url = "data:image/png;base64," + Convert.ToBase64String(frame.Png);
        object body;
        if (profile.Responses)
        {
            body = new
            {
                model = profile.Id, store = false, stream = false, instructions = policy,
                input = new[] { new { role = "user", content = new object[] {
                    new { type = "input_text", text = prompt }, new { type = "input_image", image_url = url }
                }}}
            };
        }
        else
        {
            body = new
            {
                model = profile.Id, stream = false, messages = new object[] {
                    new { role = "system", content = policy },
                    new { role = "user", content = new object[] {
                        new { type = "text", text = prompt }, new { type = "image_url", image_url = new { url } }
                    }}
                }
            };
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, profile.Endpoint);
        if (profile.Key != "") request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", profile.Key);
        request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var response = await client.SendAsync(request, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new DiveError($"模型服务返回 HTTP {(int)response.StatusCode}，请核对模型、地址和权限");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
        var root = doc.RootElement;
        if (profile.Id == Profiles.TerraId)
            VerifyTerra(root.TryGetProperty("model",out var model) && model.ValueKind == JsonValueKind.String
                ? model.GetString() : null);
        string? text = null;
        if (root.TryGetProperty("output_text", out var direct)) text = direct.GetString();
        else if (root.TryGetProperty("output", out var output))
        {
            foreach (var msg in output.EnumerateArray())
                if (msg.TryGetProperty("content", out var parts))
                    foreach (var item in parts.EnumerateArray())
                        if (item.GetProperty("type").GetString() == "output_text") text = item.GetProperty("text").GetString();
        }
        else if (root.TryGetProperty("choices", out var choices))
            text = choices[0].GetProperty("message").GetProperty("content").GetString();
        token.ThrowIfCancellationRequested();
        return Step.Parse(text ?? "", frame.Width, frame.Height, guide);
    }
}
