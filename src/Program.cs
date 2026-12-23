using System.Net.Http;
using System.Windows;

namespace ACEDive;

internal static class Program
{
    internal static string Failure(Exception ex) => ex switch
    {
        DiveError err => err.Message,
        OperationCanceledException => "请求已取消或超时",
        HttpRequestException => "无法连接模型服务，请检查地址或网络",
        JsonException => "模型返回的内容无法解析",
        _ => "操作失败，请检查窗口状态或模型配置"
    };

    private static async Task<int> Check()
    {
        try
        {
            using var http = Vision.CreateHttp();
            string message = await Probe.Run(Profiles.Resolve(Preferences.Load().Model), new Vision(http), default);
            Console.WriteLine(JsonSerializer.Serialize(new { @event = "result", ok = true, message }));
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { @event = "result", ok = false, message = Failure(ex) }));
            return 1;
        }
    }

    private static async Task<int> SignIn()
    {
        try
        {
            var login = await Account.Shared.SignIn(Account.OpenBrowser, default);
            Preferences.UseAccount(login);
            Console.WriteLine(JsonSerializer.Serialize(new { @event = "result", ok = true, message = "已登录 " + login.User }));
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { @event = "result", ok = false, message = Failure(ex) }));
            return 1;
        }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--login"]) return SignIn().GetAwaiter().GetResult();
        if (args is ["--probe"]) return Check().GetAwaiter().GetResult();
        if (args is ["--speech-settings"])
        {
            var editor=new Application();
            editor.Run(new SpeechWindow { ShowInTaskbar=true });
            Console.WriteLine(JsonSerializer.Serialize(new { @event="result",ok=true }));
            return 0;
        }
        bool mcp = args is ["--mcp"];
        if (!mcp && args is not ([] or ["--panel"])) return 64;
        Trace.FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ACEDive", "timing.log");
        using var http = Vision.CreateHttp();
        var app = new Application { ShutdownMode = mcp ? ShutdownMode.OnExplicitShutdown : ShutdownMode.OnLastWindowClose };
        var companion = new Companion(new Vision(http));
        if (mcp) _ = Task.Run(() => Mcp.Serve(app, companion));
        else companion.Open("");
        return app.Run();
    }
}
