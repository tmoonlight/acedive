using System.Windows;

namespace ACEDive;

internal sealed class Companion(IBrain brain)
{
    private Panel? panel;
    private string state = "idle";
    private int count;
    public object Status() => new { state = panel?.State ?? state, steps = panel?.StepCount ?? count };

    public void Open(string goal)
    {
        if (panel != null)
        {
            if (panel.Active || goal != "" && panel.Goal.Text.Trim() != "")
                throw new DiveError("ACEDive 已有任务，请先关闭当前任务窗口");
            panel.OpenDraft(goal);
            return;
        }
        var next = new Panel(brain, goal);
        next.Closed += (_,_) =>
        {
            state = "closed";
            count = next.StepCount;
            panel = null;
        };
        panel = next;
        next.Show();
    }

    public void Stop()
    {
        panel?.Stop("已停止");
        state = "stopped";
    }
}

internal static class Mcp
{
    private static readonly object Empty = new { type = "object", properties = new {}, additionalProperties = false };
    private static readonly object[] Tools =
    [
        new { name = "start", description = "Open an ACEDive draft. The user presses Enter to start the task on the current screen.",
              inputSchema = new { type="object", properties=new { goal=new {type="string",maxLength=1600,minLength=1} }, required=new[]{"goal"}, additionalProperties=false } },
        new { name = "status", description = "Read ACEDive task state and step count only.", inputSchema = Empty, annotations=new { readOnlyHint=true } },
        new { name = "stop", description = "Cancel this ACEDive companion's current task and clear screen markers.", inputSchema = Empty }
    ];

    internal static object Call(JsonElement parameters, Companion app)
    {
        bool failed = false;
        string message;
        try
        {
            string name = parameters.GetProperty("name").GetString() ?? "";
            var args = parameters.TryGetProperty("arguments", out var input) ? input : default;
            if (args.ValueKind != JsonValueKind.Undefined && (args.ValueKind != JsonValueKind.Object ||
                args.EnumerateObject().Any(p => name != "start" || p.Name != "goal")))
                throw new DiveError("不支持的参数");
            switch (name)
            {
                case "start":
                    if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("goal", out var goal) ||
                        goal.ValueKind != JsonValueKind.String || goal.GetString() is not string text ||
                        text.Length is 0 or >1600 || string.IsNullOrWhiteSpace(text))
                        throw new DiveError("请提供任务内容");
                    app.Open(text);
                    break;
                case "stop": app.Stop(); break;
                case "status": break;
                default: throw new DiveError("未知工具");
            }
            message = JsonSerializer.Serialize(app.Status());
        }
        catch (Exception ex) { failed = true; message = Program.Failure(ex); }
        return new { content = new[] { new { type="text",text=message } }, isError=failed };
    }

    internal static async Task<string?> Handle(string line, Func<JsonElement,Task<object>> call)
    {
        object? id = null;
        string Error(int code, string message) => JsonSerializer.Serialize(new {jsonrpc="2.0",id,error=new{code,message}});
        try
        {
            using var doc = JsonDocument.Parse(line);
            var request = doc.RootElement;
            if (request.ValueKind != JsonValueKind.Object || !request.TryGetProperty("method",out var method))
                return Error(-32600,"Invalid request");
            if (!request.TryGetProperty("id", out var token)) return null;
            if (token.ValueKind is not (JsonValueKind.Number or JsonValueKind.String))
                return Error(-32600,"Invalid id");
            id = token;
            var args = request.TryGetProperty("params", out var parameters) ? parameters : default;
            object result;
            switch (method.GetString())
            {
                case "initialize":
                    string? offered = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("protocolVersion",out var version)
                        ? version.GetString() : null;
                    result = new {
                        protocolVersion = offered is "2024-11-05" or "2025-03-26" or "2025-06-18" or "2025-11-25" ? offered : "2025-06-18",
                        capabilities = new { tools = new { listChanged=false }},
                        serverInfo = new { name="acedive", version=typeof(Mcp).Assembly.GetName().Version!.ToString(3) }
                    };
                    break;
                case "ping": result = new {}; break;
                case "tools/list": result = new { tools=Tools }; break;
                case "tools/call": result = await call(args); break;
                default: return Error(-32601,"Method not found");
            }
            return JsonSerializer.Serialize(new { jsonrpc="2.0",id,result });
        }
        catch (JsonException) { return Error(-32700,"Parse error"); }
        catch (Exception) { id=null; return Error(-32602,"Invalid parameters"); }
    }

    public static async Task Serve(Application host, Companion app)
    {
        try
        {
            using var input = new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false));
            using var output = new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)) { AutoFlush=true, NewLine="\n" };
            while (await input.ReadLineAsync() is string line)
            {
                var reply = await Handle(line,p => host.Dispatcher.InvokeAsync(() => Call(p,app)).Task);
                if (reply != null) await output.WriteLineAsync(reply);
            }
        }
        catch (IOException) { }
        finally
        {
            await host.Dispatcher.InvokeAsync(() =>
            {
                app.Stop();
                host.Shutdown();
            });
        }
    }
}
