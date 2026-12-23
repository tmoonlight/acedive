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

internal class DiveError(string message) : Exception(message);

// The desktop is between two states. Worth another look before giving up.
internal sealed class Unsettled(string message) : DiveError(message);

internal sealed class Model
{
    public required string Name { get; init; }
    public required string Id { get; init; }
    public required Uri Endpoint { get; init; }
    public required bool Responses { get; init; }
    public required string Key { get; init; }
    public string Instructions { get; set; } = "";
    // Paid from the signed-in account. The key is fetched for each request.
    public bool Account { get; init; }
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

    // ACECode reserves names starting with "(acecode:", so no saved model collides.
    private const string AccountPrefix = "(acecode:account) ";
    public static string AccountName(string id) => AccountPrefix + id;
    public static string Label(string name) =>
        name.StartsWith(AccountPrefix, StringComparison.Ordinal) ? name[AccountPrefix.Length..] : name;
    public static List<string> AccountNames() =>
        ACEDive.Account.Shared.Current?.VisionModels.Select(AccountName).ToList() ?? [];

    // The entry a choice stands for, so the menu can mark it.
    public static string Active(string name)
    {
        try { return Resolve(name).Name; }
        catch (DiveError) { return name; }
    }

    public static List<string> Names()
    {
        var result = new List<string>();
        // List the default only when there is a connection for it.
        try { if (!Resolve(DefaultName).Account) result.Add(DefaultName); }
        catch (DiveError) { }
        if (!Custom)
        {
            try
            {
                using var doc = Saved();
                result.AddRange(ProfilesIn(doc).Select(v => v.Str("name")));
            }
            catch (DiveError) { }
        }
        result.AddRange(AccountNames());
        return result.Distinct(StringComparer.Ordinal).ToList();
    }

    public static Model Resolve(string name)
    {
        if (name.StartsWith(AccountPrefix, StringComparison.Ordinal))
        {
            string id = Label(name);
            if (ACEDive.Account.Shared.Current is not Login login) throw new DiveError("请先登录 ACECode 账号");
            if (!login.VisionModels.Contains(id)) throw new DiveError("账号里已没有 " + id + "，请右键重新选择模型");
            return new Model { Name = name, Id = id, Endpoint = new Uri(ACEDive.Account.Endpoint),
                Key = "", Responses = true, Account = true };
        }
        if (Custom) return Connect(name, name, Option("endpoint"),
            Option("protocol") is { Length: > 0 } api ? api : "responses", Option("apiKey"));
        try
        {
            using var doc = Saved();
            return ResolveSaved(doc, name);
        }
        // The default model needs no choice when the account has it.
        catch (DiveError) when (name == TerraId && AccountNames().Contains(AccountName(TerraId)))
        { return Resolve(AccountName(TerraId)); }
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
                throw new DiveError("没有 6.1 Terra，请右键登录或选择模型");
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
    private readonly string cacheKey = Guid.NewGuid().ToString("N");
    // An answer normally takes about three seconds. Now and then one never comes.
    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(15);

    // The account token goes to the account endpoint and nowhere else. Two reasons
    // to send again, once each: the service refused the token before doing any work,
    // or it kept silent far longer than usual.
    private async Task<HttpResponseMessage> Send(Model profile, byte[] body, CancellationToken token)
    {
        string key = profile.Account ? await Account.Shared.Token("", token) : profile.Key;
        bool renewed = !profile.Account, resent = !profile.Account;
        while (true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, profile.Endpoint);
            if (key != "") request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (!resent) limit.CancelAfter(Patience);
            HttpResponseMessage response;
            try { response = await client.SendAsync(request, limit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!resent && !token.IsCancellationRequested)
            {
                resent = true;
                continue;
            }
            if (response.StatusCode != HttpStatusCode.Unauthorized || renewed) return response;
            response.Dispose();
            renewed = true;
            key = await Account.Shared.Token(key, token).ConfigureAwait(false);
        }
    }

    // The account service explains refusals such as an empty balance in Chinese.
    private static async Task<string> Refusal(Model profile, HttpResponseMessage response, CancellationToken token)
    {
        string general = $"模型服务返回 HTTP {(int)response.StatusCode}，请核对模型、地址和权限";
        if (!profile.Account) return general;
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
            string text = doc.RootElement.GetProperty("error").GetProperty("message").GetString() ?? "";
            text = string.Concat(text.Where(c => !char.IsControl(c)));
            return text.Length is > 0 and <= 80 ? text : general;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return general; }
    }

    internal static string Effort { get; set; } = "low";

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
        in pixels centered at x,y.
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
        The user reads your words as text on the desktop, so speak up readily there. To answer, chat or
        report, finish with {"action":"done","label":"今日日程","text":"今天有三场会议。\n10:00 周会…"}.
        To ask for something you need: {"action":"ask","label":"选择文件","text":"有两份报表，要打开哪一份？"}.
        text holds the full message, up to 1000 characters, \n for a new line, no Markdown. Say what you
        found or did, not just that it is done. label is a title of a few words. Optional x,y place the
        text: its top left in a blank area beside what it is about. Omit them otherwise.
        Return done once the updated screen shows completion.
        """;
    private const string Assisted = """
        Execute the task. Each reply costs seconds, so send every action you can already decide
        from this image in ONE reply, 1 to 8 steps in order:
        {"label":"登录","steps":[{"action":"click","x":410,"y":360},{"action":"type","text":"ann"},
        {"action":"key","key":"Tab"},{"action":"type","text":"example"},{"action":"key","key":"Enter"}]}
        Actions: click, double_click, right_click (x,y), scroll (x,y and delta = wheel notches, positive
        up, negative down, -20..20), type (text, no newline, into the focused field), key (Enter, Tab,
        Escape, Space, Backspace, Delete, Home, End, PageUp, PageDown, Up, Down, Left, Right, F1..F12,
        Win, or a combination such as Ctrl+A or Alt+Left), wait (ms, while something loads), say (text,
        to tell the user something on the desktop without stopping).
        Every x,y in a reply refers to THIS image. End the reply where the next target is not visible yet.
        Keys and text may continue in a window that an earlier step opens. You then get the updated
        screen. If it changes too early, the remaining steps are not sent and the history says so.
        Use point for directions and annotate for on-screen text and drawings.
        """;

    public async Task<Step> Next(Model profile, string goal, string history, bool guide, Frame frame, CancellationToken token)
    {
        string policy = Instruction + "\n" + (guide ? "GUIDE ONLY: return point, annotate, ask or done. Choose just the NEXT step. Do not operate the desktop." : Assisted);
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
        if (profile.Account)
        {
            var fields = JsonSerializer.SerializeToNode(body)!.AsObject();
            fields["prompt_cache_key"] = cacheKey;
            // Unset, the service thinks at medium effort before every step.
            fields["reasoning"] = new System.Text.Json.Nodes.JsonObject { ["effort"] = Effort };
            body = fields;
        }
        using var response = await Send(profile, JsonSerializer.SerializeToUtf8Bytes(body), token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new DiveError(await Refusal(profile, response, token).ConfigureAwait(false));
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
                // Reasoning items may carry "content": null.
                if (msg.TryGetProperty("content", out var parts) && parts.ValueKind == JsonValueKind.Array)
                    foreach (var item in parts.EnumerateArray())
                        if (item.GetProperty("type").GetString() == "output_text") text = item.GetProperty("text").GetString();
        }
        else if (root.TryGetProperty("choices", out var choices))
            text = choices[0].GetProperty("message").GetProperty("content").GetString();
        token.ThrowIfCancellationRequested();
        return Step.Parse(text ?? "", frame.Width, frame.Height, guide);
    }
}
