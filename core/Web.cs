using System.Net;
using System.Net.Http;

namespace ACEDive;

internal static class Web
{
    // Every program calls this first. The defaults of .NET Framework 4.5 are SSL 3 and
    // TLS 1.0, which today's servers refuse.
    internal static void Prepare()
    {
        ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12|SecurityProtocolType.Tls11|SecurityProtocolType.Tls;
        // Otherwise each POST first waits for a permission many services never send.
        ServicePointManager.Expect100Continue=false;
        ServicePointManager.UseNagleAlgorithm=false;
        ServicePointManager.DefaultConnectionLimit=16;
        // Servers drop quiet connections after about a minute. A request sent down such
        // a connection fails, so give it up earlier.
        ServicePointManager.MaxServicePointIdleTime=30_000;
    }

    // For model and account services. Redirects could carry a key to another address.
    internal static HttpClient CreateHttp()
    {
        var handler=new HttpClientHandler
        {
            AllowAutoRedirect=false,
            UseCookies=false,
            AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate
        };
        if (EnvironmentProxy.Read(Environment.GetEnvironmentVariable) is IWebProxy proxy) handler.Proxy=proxy;
        return new HttpClient(handler) { Timeout=TimeSpan.FromSeconds(50),MaxResponseContentBufferSize=2_000_000 };
    }
}

// HTTP_PROXY and its relatives come before the Windows proxy settings, as in newer .NET.
// .NET Framework itself only knows the Windows settings.
internal sealed class EnvironmentProxy : IWebProxy
{
    private readonly Uri? http,https;
    private readonly string[] direct;
    public ICredentials? Credentials { get; set; }

    private EnvironmentProxy(Uri? http,Uri? https,string[] direct)
    {
        this.http=http;
        this.https=https;
        this.direct=direct;
    }

    internal static EnvironmentProxy? Read(Func<string,string?> variable)
    {
        string? Value(string name)=>variable(name)?.Trim() is { Length: > 0 } value ? value : null;
        string login="";
        Uri? Address(string name)
        {
            string? text=Value(name) ?? Value("all_proxy");
            if (text==null) return null;
            if (!text.Contains("://")) text="http://"+text;
            // SOCKS is not supported by .NET Framework. The Windows settings remain.
            if (!Uri.TryCreate(text,UriKind.Absolute,out var uri) || uri.Scheme!="http") return null;
            if (uri.UserInfo!="") login=uri.UserInfo;
            return new UriBuilder("http",uri.Host,uri.Port).Uri;
        }
        Uri? http=Address("http_proxy"),https=Address("https_proxy");
        if (http==null && https==null) return null;
        var direct=(Value("no_proxy") ?? "").Split(',').Select(item=>item.Trim().ToLowerInvariant()).Where(item=>item!="").ToArray();
        var proxy=new EnvironmentProxy(http,https,direct);
        int split=login.IndexOf(':');
        if (login!="") proxy.Credentials=new NetworkCredential(Uri.UnescapeDataString(split<0 ? login : login[..split]),
            split<0 ? "" : Uri.UnescapeDataString(login[(split+1)..]));
        return proxy;
    }

    private Uri? For(Uri destination)=>destination.Scheme=="https" ? https : http;
    public Uri GetProxy(Uri destination)=>For(destination) ?? destination;
    public bool IsBypassed(Uri host)
    {
        if (For(host)==null || host.IsLoopback) return true;
        string name=host.Host.ToLowerInvariant();
        return direct.Any(item=>item=="*" || item==name || item[0]=='.' && (name.EndsWith(item,StringComparison.Ordinal) || name==item[1..]));
    }
}
