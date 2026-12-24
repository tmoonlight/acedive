using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace ACEDive.Speech;

internal interface IRecognizer : IDisposable
{
    Task Check(CancellationToken token);
    Task<string> Transcribe(short[] samples,CancellationToken token);
}

internal sealed class HttpRecognizer : IRecognizer
{
    private readonly HttpClient http;
    private readonly AuthenticationHeaderValue? authorization;
    private readonly Uri url;
    private readonly string language;
    private readonly bool local;

    private readonly string model;
    private readonly bool managedQwen;

    public HttpRecognizer(SpeechSettings settings,HttpMessageHandler? transport=null,string? directory=null)
    {
        string key;
        if (settings.EffectiveEngine=="qwen-http")
        {
            url=SpeechSettings.Normalize(settings.QwenEndpoint);
            model=settings.QwenModel;
            key=settings.ManagedQwen ? "" : settings.QwenKey();
            managedQwen=settings.ManagedQwen && transport==null;
        }
        else
        {
            var home=directory ?? SpeechSettings.Home;
            using var config=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(home,"config.json")));
            var gateway=SpeechSettings.LocalUrl(config.RootElement.GetProperty("port").GetInt32());
            url=settings.Endpoint=="" ? gateway : SpeechSettings.Normalize(settings.Endpoint);
            local=url.AbsoluteUri==gateway.AbsoluteUri;
            key=local ? File.ReadAllText(Path.Combine(home,"api-key.txt")).Trim() : settings.CustomKey();
            if (local && key=="") throw new SpeechFault("KEY");
            model="whisper-1";
        }
        language=settings.Language;
        http=new HttpClient(transport ?? new HttpClientHandler { UseProxy=false,AllowAutoRedirect=false,UseCookies=false })
        {
            BaseAddress=url,
            Timeout=TimeSpan.FromSeconds(30),
            MaxResponseContentBufferSize=1024*1024
        };
        if (key!="") authorization=new AuthenticationHeaderValue("Bearer",key);
    }

    public async Task Check(CancellationToken token)
    {
        if (managedQwen)
        {
            await QwenService.Start(token);
            using var check=await http.GetAsync("/health",token);
            if (!check.IsSuccessStatusCode) throw new SpeechFault("QWEN_HTTP");
            using var status=JsonDocument.Parse(await check.Content.ReadAsByteArrayAsync(token));
            if (!status.RootElement.TryGetProperty("service",out var id) || id.GetString()!="ACEDive.Qwen")
                throw new SpeechFault("QWEN_HTTP");
            return;
        }
        if (!local) return;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(6));
        using var response=await http.GetAsync("/health",limit.Token);
        if (!response.IsSuccessStatusCode) throw new SpeechFault("OFFLINE");
        using var result=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(limit.Token));
        if (!result.RootElement.TryGetProperty("status",out var v) || v.GetString()!="ok")
            throw new SpeechFault("OFFLINE");
    }

    public async Task<string> Transcribe(short[] samples,CancellationToken token)
    {
        using var form=new MultipartFormDataContent();
        var audio=new ByteArrayContent(Wave.Encode(samples));
        audio.Headers.ContentType=new MediaTypeHeaderValue("audio/wav");
        form.Add(audio,"file","speech.wav");
        form.Add(new StringContent(model),"model");
        if (language!="auto") form.Add(new StringContent(language),"language");
        form.Add(new StringContent("json"),"response_format");
        using var request=new HttpRequestMessage(HttpMethod.Post,url) { Content=form };
        request.Headers.Authorization=authorization;
        using var response=await http.SendAsync(request,token);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new SpeechFault("KEY");
        if (response.StatusCode==HttpStatusCode.NotFound) throw new SpeechFault("ADDRESS");
        if (response.StatusCode==HttpStatusCode.BadRequest || (int)response.StatusCode==422)
            throw new SpeechFault("MODEL");
        response.EnsureSuccessStatusCode();
        using var result=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        if (!result.RootElement.TryGetProperty("text",out var output)) throw new SpeechFault("FORMAT");
        var text=output.GetString() ?? "";
        // One final utterance per line on the private pipe, even for multiline results.
        return text.Replace('\r',' ').Replace('\n',' ').Replace('\0',' ').Trim();
    }

    public void Dispose()=>http.Dispose();
}
