using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ACEDive.Speech;

internal sealed record SpeechSettings(string Language="zh",string DeviceId="",string DeviceName="",
    string Endpoint="",string ProtectedKey="",string Engine="",
    string QwenEndpoint=QwenService.Url,string QwenModel=QwenService.Model,string QwenProtectedKey="")
{
    private static readonly string Local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    internal static readonly string Home=Path.Combine(Local,"WhisperLocal");
    internal static readonly string FileName=Path.Combine(Local,"ACEDive","speech.json");

    internal static readonly string QwenHome=Path.Combine(Local,"ACEDive","Qwen3-ASR");
    internal static readonly string QwenPython=Path.Combine(QwenHome,"venv","Scripts","python.exe");
    internal static readonly string QwenWeights=Path.Combine(QwenHome,"Qwen3-ASR-1.7B");
    internal static bool QwenInstalled=>File.Exists(QwenPython) &&
        File.Exists(Path.Combine(QwenWeights,"model.safetensors.index.json"));

    // Preserve explicit endpoints from earlier releases. Never fall back from
    // a selected engine after a failed request.
    internal string SelectEngine(bool installed)=>Engine!="" ? Engine :
        Endpoint=="" && installed ? "qwen" : "whisper";
    internal string EffectiveEngine=>SelectEngine(QwenInstalled);

    internal static Uri LocalUrl(int port)
    {
        if (port is <=0 or >65535) throw new SpeechFault("CONFIG");
        return new Uri($"http://127.0.0.1:{port}/v1/audio/transcriptions");
    }

    public static Uri Normalize(string address)
    {
        if (!Uri.TryCreate(address.Trim(),UriKind.Absolute,out var url) ||
            url.Scheme is not ("http" or "https") || url.Host=="" || url.UserInfo!="" ||
            url.Query!="" || url.Fragment!="" || url.Port<=0)
            throw new SpeechFault("ADDRESS");
        string path=url.AbsolutePath.TrimEnd('/');
        if (path.Length==0) path="/v1";
        if (!path.EndsWith("/audio/transcriptions",StringComparison.OrdinalIgnoreCase))
            path+="/audio/transcriptions";
        return new Uri(url.GetLeftPart(UriPartial.Authority)+path);
    }

    public static string DefaultAddress()
    {
        try
        {
            using var config=JsonDocument.Parse(File.ReadAllText(Path.Combine(Home,"config.json")));
            return LocalUrl(config.RootElement.GetProperty("port").GetInt32()).AbsoluteUri;
        }
        catch (Exception) { return ""; }
    }

    public SpeechSettings WithAddress(string address,string local)
    {
        var value=address.Trim()=="" ? "" : Normalize(address).AbsoluteUri;
        if (value==local) value="";
        return Endpoint==value ? this : this with { Endpoint=value,ProtectedKey="" };
    }

    internal bool ManagedQwen=>QwenEndpoint==QwenService.Url;

    internal SpeechSettings WithQwenAddress(string address,string model)
    {
        string endpoint=string.IsNullOrWhiteSpace(address) ? QwenService.Url : Normalize(address).AbsoluteUri;
        string id=string.IsNullOrWhiteSpace(model) ? QwenService.Model : model.Trim();
        if (id.Length>256 || id.Any(char.IsControl)) throw new SpeechFault("MODEL");
        return this with
        {
            QwenEndpoint=endpoint,
            QwenModel=endpoint==QwenService.Url ? QwenService.Model : id,
            QwenProtectedKey=endpoint==QwenEndpoint ? QwenProtectedKey : ""
        };
    }

    // Bind Qwen credentials to both the engine and the exact URL. Neither
    // changing providers nor entering the Whisper URL transfers a credential.
    public SpeechSettings WithQwenKey(string key)
    {
        var slot=new SpeechSettings(Endpoint:"qwen-http|"+QwenEndpoint);
        return this with { QwenProtectedKey=slot.WithKey(key).ProtectedKey };
    }

    public string QwenKey()=>new SpeechSettings(Endpoint:"qwen-http|"+QwenEndpoint,
        ProtectedKey:QwenProtectedKey).CustomKey();

    public SpeechSettings WithKey(string key)
    {
        if (key.Trim()=="") return this with { ProtectedKey="" };
        if (Endpoint=="" || key.Any(char.IsControl)) throw new SpeechFault("KEY");
        var data=ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()),Encoding.UTF8.GetBytes(Endpoint),
            DataProtectionScope.CurrentUser);
        return this with { ProtectedKey=Convert.ToBase64String(data) };
    }

    public string CustomKey()
    {
        if (ProtectedKey=="" || Endpoint=="") return "";
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ProtectedKey),
                Encoding.UTF8.GetBytes(Endpoint),DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is CryptographicException or FormatException) { throw new SpeechFault("KEY"); }
    }

    public static SpeechSettings Load(string? path=null)
    {
        path??=FileName;
        if (!File.Exists(path)) return new();
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        var value=JsonSerializer.Deserialize<SpeechSettings>(stream);
        if (value==null || value.Language is not ("zh" or "en" or "auto") || value.DeviceId==null ||
            value.QwenEndpoint==null || value.QwenProtectedKey==null || string.IsNullOrWhiteSpace(value.QwenModel) ||
            value.Engine is not ("" or "qwen" or "qwen-http" or "whisper") || value.DeviceName==null || value.Endpoint==null || value.ProtectedKey==null)
            throw new SpeechFault("SETTINGS");
        if (value.Endpoint!="") Normalize(value.Endpoint);
        return value.WithQwenAddress(value.QwenEndpoint,value.QwenModel);
    }

    public void Save(string? path=null)
    {
        path??=FileName;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp=path+"."+Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(this));
            File.Move(temp,path,true);
        }
        finally { File.Delete(temp); }
    }
}
