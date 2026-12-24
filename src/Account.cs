using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace ACEDive;

internal sealed record AccountModel(string Id,bool Vision);

internal sealed record Login(string Access,string Refresh,DateTimeOffset Expires,
    string User="",string Preferred="",AccountModel[]? Models=null)
{
    public IEnumerable<string> VisionModels => (Models ?? []).Where(m=>m.Vision).Select(m=>m.Id);
}

// ACEDive is its own signed-in device and leaves the login of ACECode alone. The
// service replaces both tokens on every renewal. Programs sharing one login would
// invalidate each other's access token, and one lost renewal would end it for both.
internal sealed class Account(HttpClient client,string? folder=null,Func<DateTimeOffset>? clock=null)
{
    internal const string Endpoint="https://acecode.cc/aceapi/v1/responses";
    private const string Service="https://acecode.cc/api/desktop/";
    private const string Page="https://customers.acecode.cc/customerv2/desktop";
    private const string Callback="/api/desktop/account/callback";
    private static readonly byte[] Purpose=Encoding.UTF8.GetBytes("ACEDive account v1");

    private static Account? shared;
    internal static Account Shared
    {
        get => shared ??= new Account(Web.CreateHttp());
        set => shared=value;
    }

    private readonly string home=folder ?? Path.Combine(Files.Local,"ACEDive");
    private readonly Func<DateTimeOffset> now=clock ?? (()=>DateTimeOffset.UtcNow);
    // Only set while the disk refuses the newest tokens. The previous ones are spent.
    private volatile Login? unsaved;
    private string FileName => Path.Combine(home,"account.dat");

    internal Login? Current
    {
        get
        {
            if (unsaved is Login held) return held;
            try
            {
                return JsonSerializer.Deserialize<Login>(ProtectedData.Unprotect(
                    File.ReadAllBytes(FileName),Purpose,DataProtectionScope.CurrentUser));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
            { return null; }
        }
    }

    // A usable access token. Pass the one the service just refused to get a newer one.
    internal async Task<string> Token(string rejected,CancellationToken token)
    {
        if (Current is Login ready && Usable(ready,rejected)) return ready.Access;
        // Stopping a task must not abandon a renewal: the old token is already
        // spent, and sending it again revokes this device.
        var login=await Task.Run(()=>Locked(()=>Renew(rejected)),CancellationToken.None).WaitAsync(token);
        return login.Access;
    }

    private bool Usable(Login login,string rejected)=>login.Access!=rejected && now()<login.Expires;

    private async Task<Login> Renew(string rejected)
    {
        var login=Current ?? throw new DiveError("请先登录 ACECode 账号");
        // Another ACEDive process renewed while this one waited for the lock.
        if (Usable(login,rejected)) return login;
        var (status,body)=await Call("token",new { grant_type="refresh_token",refresh_token=login.Refresh });
        if (status==HttpStatusCode.Unauthorized)
        {
            Forget();
            throw new DiveError("账号登录已失效，请右键重新登录");
        }
        if (status!=HttpStatusCode.OK) throw new DiveError("账号服务暂不可用，请稍后重试");
        var renewed=Read(body,login);
        Save(renewed);
        return renewed;
    }

    internal async Task<Login> SignIn(Action<string> open,CancellationToken token)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(10));
        var server=new TcpListener(IPAddress.Loopback,0);
        server.Start();
        try
        {
            string redirect="http://127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port+Callback;
            string state=Random(),verifier=Random();
            var answer=new TaskCompletionSource<string>();
            _=Accept(server,redirect,state,answer);
            Open(open,Page+"?client_id=acecode-desktop&code_challenge_method=S256&code_challenge="+
                Encode(Secure.Sha256(Encoding.ASCII.GetBytes(verifier)))+"&state="+state+
                "&redirect_uri="+Uri.EscapeDataString(redirect));
            string code=await answer.Task.WaitAsync(limit.Token);
            if (code=="") throw new DiveError("已取消登录");
            var login=await Task.Run(()=>Locked(async ()=>
            {
                var previous=Current;
                var (status,body)=await Call("token",new { grant_type="authorization_code",code,
                    code_verifier=verifier,redirect_uri=redirect });
                if (status!=HttpStatusCode.OK) throw new DiveError("登录未完成，请重试");
                var fresh=Read(body,null);
                Save(fresh);
                if (previous!=null) await Revoke(previous.Refresh);
                return fresh;
            }),CancellationToken.None);
            return await Sync(CancellationToken.None) ?? login;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new DiveError("登录超时，请重试"); }
        finally { server.Stop(); }
    }

    // Update the user name and model list. Null when signed out.
    internal async Task<Login?> Sync(CancellationToken token)
    {
        if (Current==null) return null;
        string access=await Token("",token);
        var (status,body)=await Call("profile",null,access);
        if (status==HttpStatusCode.Unauthorized)
        {
            access=await Token(access,token);
            (status,body)=await Call("profile",null,access);
        }
        if (status!=HttpStatusCode.OK) throw new DiveError("无法读取账号模型，请稍后重试");
        return await Task.Run(()=>Locked<Login?>(()=>
        {
            // Signed out or replaced meanwhile: this answer belongs to nobody.
            if (Current is not Login login || login.Access!=access) return Task.FromResult<Login?>(Current);
            if (!body.TryGetProperty("account",out var user) || user.ValueKind!=JsonValueKind.Object ||
                !body.TryGetProperty("models",out var models) || models.ValueKind!=JsonValueKind.Array)
                throw new DiveError("账号服务返回的内容无法解析");
            var updated=login with {
                User=Text(user,"username"),Preferred=Text(body,"default_model"),
                Models=models.EnumerateArray().Where(m=>m.ValueKind==JsonValueKind.Object && Text(m,"id")!="")
                    .Select(m=>new AccountModel(Text(m,"id"),SeesImages(m))).ToArray()
            };
            Save(updated);
            return Task.FromResult<Login?>(updated);
        }),CancellationToken.None);
    }

    internal Task SignOut()=>Task.Run(()=>Locked(async ()=>
    {
        var login=Current;
        Forget();
        if (login!=null) await Revoke(login.Refresh);
        return true;
    }));

    // The catalog reports vision=false when support is unknown. Same rule as ACECode.
    private static bool SeesImages(JsonElement model)
    {
        string id=Text(model,"id").ToLowerInvariant();
        return id is "aurora" or "moonlight" or "starrylight" ||
            (id.StartsWith("gpt-",StringComparison.Ordinal) && !id.StartsWith("gpt-image",StringComparison.Ordinal)) ||
            (model.TryGetProperty("vision",out var vision) && vision.ValueKind==JsonValueKind.True);
    }

    private static string Text(JsonElement item,string name)=>
        item.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.String ? value.GetString()! : "";

    private Login Read(JsonElement body,Login? previous)
    {
        string access=Text(body,"access_token"),refresh=Text(body,"refresh_token");
        if (!access.StartsWith("acd_",StringComparison.Ordinal) || !refresh.StartsWith("acr_",StringComparison.Ordinal))
            throw new DiveError("账号服务返回的内容无法解析");
        long seconds=body.TryGetProperty("expires_in",out var ttl) && ttl.TryGetInt64(out long value) ? value : 900;
        seconds=Num.Clamp(seconds,2L,15*24*3600);
        var expires=now().AddSeconds(seconds-Math.Min(30,seconds/2));
        return (previous ?? new Login("","",default)) with { Access=access,Refresh=refresh,Expires=expires };
    }

    private async Task<(HttpStatusCode Status,JsonElement Body)> Call(string path,object? body,string access="")
    {
        using var request=new HttpRequestMessage(body==null ? HttpMethod.Get : HttpMethod.Post,Service+path);
        if (access!="") request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",access);
        if (body!=null)
        {
            request.Content=new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
            request.Content.Headers.ContentType=new MediaTypeHeaderValue("application/json");
        }
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            using var response=await client.SendAsync(request,limit.Token).ConfigureAwait(false);
            var bytes=await response.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
            if (response.StatusCode!=HttpStatusCode.OK) return (response.StatusCode,default);
            using var doc=JsonDocument.Parse(bytes);
            return (response.StatusCode,doc.RootElement);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        { throw new DiveError("连不上账号服务，请检查网络"); }
    }

    private async Task Revoke(string refresh)
    {
        try { await Call("revoke",new { refresh_token=refresh }); }
        catch (DiveError) { }
    }

    private void Save(Login login)
    {
        unsaved=login;
        try
        {
            Files.Store(FileName,ProtectedData.Protect(
                JsonSerializer.SerializeToUtf8Bytes(login),Purpose,DataProtectionScope.CurrentUser));
            unsaved=null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void Forget()
    {
        unsaved=null;
        try { File.Delete(FileName); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // A file handle, unlike a mutex, may be released from another thread and
    // still disappears with its process.
    private async Task<T> Locked<T>(Func<Task<T>> work)
    {
        Directory.CreateDirectory(home);
        long end=Clock.Now+25000;
        while (true)
        {
            FileStream held;
            try { held=new FileStream(Path.Combine(home,"account.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
            catch (IOException) when (Clock.Now<end)
            {
                await Task.Delay(60).ConfigureAwait(false);
                continue;
            }
            catch (IOException) { throw new DiveError("账号正被另一个 ACEDive 使用，请稍后重试"); }
            using (held) return await work().ConfigureAwait(false);
        }
    }

    private static string Encode(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
    private static string Random()=>Encode(Secure.Random(32));

    // Browsers open spare connections and ask for icons. Serve each on its own
    // and let only the exact callback with the matching state finish the login.
    // Stopping the listener ends the wait.
    private static async Task Accept(TcpListener server,string redirect,string state,TaskCompletionSource<string> answer)
    {
        try
        {
            while (true) _=Serve(await server.AcceptTcpClientAsync().ConfigureAwait(false),redirect,state,answer);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { }
    }

    private static async Task Serve(TcpClient connection,string redirect,string state,TaskCompletionSource<string> answer)
    {
        using var client=connection;
        // Reads cannot be cancelled here. Closing the connection ends them.
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var close=limit.Token.Register(client.Close);
        try
        {
            using var stream=client.GetStream();
            using var reader=new StreamReader(stream,Encoding.ASCII,false,4096,true);
            string first=await reader.ReadLineAsync().ConfigureAwait(false) ?? "",host="";
            for (int lines=0; lines<100 && await reader.ReadLineAsync().ConfigureAwait(false) is { Length: > 0 } line; lines++)
                if (line.StartsWith("Host:",StringComparison.OrdinalIgnoreCase)) host=line[5..].Trim();
            var parts=first.Split(' ');
            var expected=new Uri(redirect);
            string? code=null;
            if (parts.Length==3 && parts[0]=="GET" && host==expected.Authority &&
                parts[1].StartsWith(expected.AbsolutePath+"?",StringComparison.Ordinal))
            {
                var query=Query(parts[1][(expected.AbsolutePath.Length+1)..]);
                if (Secure.Same(query.GetValueOrDefault("state",""),state)) code=query.GetValueOrDefault("code","");
            }
            string message=code==null ? "" : code=="" ? "已取消登录" : "ACEDive 已收到授权，可以关闭此页面";
            byte[] page=Encoding.UTF8.GetBytes(code==null ? "" :
                "<!doctype html><meta charset=utf-8><title>ACEDive</title><body style=\"font:18px system-ui;display:grid;place-items:center;height:90vh\">"+message);
            byte[] head=Encoding.ASCII.GetBytes("HTTP/1.1 "+(code==null?"404 Not Found":"200 OK")+
                "\r\nContent-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\nContent-Length: "+
                page.Length+"\r\n\r\n");
            await stream.WriteAsync(head,0,head.Length).ConfigureAwait(false);
            await stream.WriteAsync(page,0,page.Length).ConfigureAwait(false);
            if (code!=null) answer.FinishLater(code);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or InvalidOperationException) { }
    }

    private static Dictionary<string,string> Query(string text)
    {
        var fields=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (string pair in text.Split('&'))
        {
            int split=pair.IndexOf('=');
            string Plain(string part)=>Uri.UnescapeDataString(part.Replace('+',' '));
            if (split>0) fields[Plain(pair[..split])]=Plain(pair[(split+1)..]);
        }
        return fields;
    }

    private static void Open(Action<string> open,string url)
    {
        try { open(url); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        { throw new DiveError("无法打开浏览器"); }
    }

    internal static void OpenBrowser(string url)
    {
        using var _=Process.Start(new ProcessStartInfo(url) { UseShellExecute=true });
    }
}
