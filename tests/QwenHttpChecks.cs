using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ACEDive.QwenServer;
using ACEDive.Speech;

internal static partial class Tests
{
    // Real HTTP transport, ephemeral loopback, no model worker or forwarder.
    private static async Task QwenHttpChecks()
    {
        int calls=0;
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        short[] expected=[short.MinValue,0,1,short.MaxValue];
        bool ready=false;
        await using var app=QwenApi.Create(0,()=>ready,async (pcm,lang,token)=>
        {
            Check((calls==0 ? pcm.SequenceEqual(expected) : pcm.Length>=15*Segments.Frame) && lang=="zh",
                "WAV samples and Chinese reach mock only");
            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(4),token);
            return "合成响应";
        });
        await app.StartAsync();
        try
        {
            var url=new Uri(app.Urls.Single());
            Check(url.Host=="127.0.0.1" && url.Port!=QwenService.Port,"dedicated loopback only");
            using var http=new HttpClient(new HttpClientHandler { UseProxy=false,AllowAutoRedirect=false }){BaseAddress=url};
            using var cold=await http.GetAsync("/health");
            Check(cold.StatusCode==HttpStatusCode.ServiceUnavailable,"loading is not ready");
            Check((await http.GetStringAsync("/")).Contains("加载中") && calls==0,"root browser status");
            ready=true;
            using var view=await http.GetAsync("/v1/audio/transcriptions");
            var html=await view.Content.ReadAsStringAsync();
            Check(view.IsSuccessStatusCode && view.Content.Headers.ContentType?.MediaType=="text/html" &&
                view.Headers.CacheControl?.NoStore==true && html.Contains("服务就绪") && html.Contains("等待音频") &&
                calls==0,"GET on the posting route does not transcribe");
            Check((await http.GetStringAsync("/health")).Contains("ACEDive.Qwen"),"service health");
            Check((await http.GetStringAsync("/v1/models")).Contains(QwenService.Model),"model id");
            using var blocked=new HttpRequestMessage(HttpMethod.Get,"/health");
            blocked.Headers.Add("Origin","https://browser.invalid");
            using var rejected=await http.SendAsync(blocked);
            Check(rejected.StatusCode==HttpStatusCode.Forbidden,"browser origin not allowed");
            using var bad=new MultipartFormDataContent();
            bad.Add(new StringContent(QwenService.Model),"model");
            bad.Add(new ByteArrayContent([1,2,3]),"file","bad.wav");
            using var malformed=await http.PostAsync("/v1/audio/transcriptions",bad);
            Check(malformed.StatusCode==HttpStatusCode.BadRequest && calls==0,"malformed audio rejected before model");

            var target=new SpeechSettings(Engine:"qwen-http").WithQwenAddress(url.AbsoluteUri,QwenService.Model);
            Check(!target.ManagedQwen,"isolated HTTP destination");
            using var client=new HttpRecognizer(target,new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false});
            await client.Check(default);
            var pending=client.Transcribe(expected,default);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Check((await http.GetStringAsync("/")).Contains("正在转写"),"read status during transcription");
            try { await client.Transcribe(expected,default); throw new Exception("overlap was accepted"); }
            catch (HttpRequestException ex) { Check(ex.StatusCode==HttpStatusCode.TooManyRequests,"busy service"); }
            release.TrySetResult();
            Check(await pending=="合成响应" && calls==1,"no retries or fallback");
            var resultPage=await http.GetStringAsync("/v1/audio/transcriptions");
            Check(resultPage.Contains("已转写") && resultPage.Contains("转出文字</dt><dd>1") &&
                !resultPage.Contains("合成响应") && calls==1,"no transcript exposed on status page");
            using var other=new HttpRecognizer(target with { QwenModel="unexpected" },
                new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false});
            try { await other.Transcribe(expected,default); throw new Exception("wrong model was accepted"); }
            catch (SpeechFault ex) { Check(ex.Message=="MODEL" && calls==1,"reject wrong model"); }
            var events=new System.Collections.Concurrent.ConcurrentQueue<string>();
            await Dictate.Stream((receive,token)=>
            {
                var frames=new CaptureFrames(receive);
                for (int i=0;i<15+Segments.EndFrames;i++)
                {
                    var chunk=new short[Segments.Frame];
                    if (i<15) chunk[0]=1024;
                    frames.Add(chunk.AsSpan(0,201));
                    frames.Add(chunk.AsSpan(201));
                }
            },frame=>frame[0]==0?0f:.38f,()=>{},client.Transcribe,events.Enqueue,default,meter:true);
            Check(calls==2 && events.First()=="READY" && events.Count(e=>e=="VOICE")==1 &&
                events.Any(e=>e.StartsWith("LEVEL ")) && events.Count(e=>e=="TEXT 合成响应")==1 &&
                !events.Contains("NO_VOICE"),"partial buffers to weak voice to mock HTTP and one final text");
        }
        finally
        {
            release.TrySetResult();
            await app.StopAsync();
        }
    }
}
