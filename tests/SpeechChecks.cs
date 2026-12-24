using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ACEDive;
using ACEDive.Speech;

internal static partial class Tests
{
    private sealed class SpeechTransport(string url,string language,string? token,string model="whisper-1") : HttpMessageHandler
    {
        public int Posts;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellation)
        {
            if (request.Method==HttpMethod.Get)
            {
                Check(request.RequestUri!.AbsoluteUri=="http://127.0.0.1:8080/health" &&
                    request.Headers.Authorization==null,"only check local gateway");
                return new(HttpStatusCode.OK) { Content=new StringContent("""{"status":"ok"}""") };
            }
            Posts++;
            Check(request.RequestUri!.AbsoluteUri==url && request.Method==HttpMethod.Post,"speech address");
            Check(request.Headers.Authorization?.Parameter==token,"isolated speech key");
            var parts=((MultipartFormDataContent)request.Content!).ToDictionary(p=>p.Headers.ContentDisposition!.Name!.Trim('"'));
            Check(await parts["model"].ReadAsStringAsync(cancellation)==model,"isolated model ID");
            Check(language=="auto" ? !parts.ContainsKey("language") :
                await parts["language"].ReadAsStringAsync(cancellation)==language,"speech language");
            Check(parts["file"].Headers.ContentType!.MediaType=="audio/wav","WAV form");
            return new(HttpStatusCode.OK) { Content=new StringContent("""{"text":"  下一页\n  "}""") };
        }
    }

    private static Task<string> Lost()
    {
        var failed=new TaskCompletionSource<string>();
        failed.SetException(new HttpRequestException());
        return failed.Task;
    }

    static async Task SpeechOptions()
    {
        var root=TempFolder();
        try
        {
            var dir=root.FullName;
            var settingsFile=Path.Combine(dir,"speech.json");
            var local=SpeechSettings.Load(settingsFile);
            Check(local.Language=="zh" && local.Endpoint=="" && local.DeviceId=="","Mandarin defaults");
            Check(local.SelectEngine(true)=="qwen" && local.SelectEngine(false)=="whisper","engine discovery");
            File.WriteAllText(settingsFile,"""{"Language":"en","DeviceId":"old","Endpoint":"https://speech.invalid/v1"}""");
            var legacy=SpeechSettings.Load(settingsFile);
            Check(legacy.SelectEngine(true)=="whisper" && legacy.DeviceId=="old" && legacy.Language=="en",
                "existing HTTP endpoint is not overridden");
            Check((local with {Engine="qwen"}).SelectEngine(false)=="qwen","missing Qwen does not change routing");
            Check((local with {Engine="whisper"}).SelectEngine(true)=="whisper","explicit Whisper selection wins");
            File.WriteAllText(Path.Combine(dir,"config.json"),"""{"port":8080,"vad_path":"local.bin"}""");
            File.WriteAllText(Path.Combine(dir,"api-key.txt"),"fixture-local");
            string gateway=SpeechSettings.LocalUrl(8080).AbsoluteUri;
            const string other="http://192.168.1.10:9000/v1/audio/transcriptions";
            var custom=local.WithAddress("http://192.168.1.10:9000",gateway) with { Language="en" };
            Check(custom.Endpoint==other && custom.WithAddress(other,gateway)==custom,"normalize custom URL");
            Check(custom.WithAddress("http://127.0.0.1:8080/v1",gateway).Endpoint=="","back to WhisperLocal");
            foreach (var bad in new[]{"file:///local", "https://user:pass@sample.invalid", "not a url",
                                      "https://sample.invalid/v1?key=x"})
            {
                try { SpeechSettings.Normalize(bad); throw new Exception("bad URL accepted"); }
                catch (SpeechFault e) { Check(e.Message=="ADDRESS","bad address"); }
            }
            var secret=(custom with { Language="auto" }).WithKey("fixture-other");
            secret.Save(settingsFile);
            Check(!File.ReadAllText(settingsFile).Contains("fixture-other"),"encrypted user key");
            var saved=SpeechSettings.Load(settingsFile);
            Check(saved.CustomKey()=="fixture-other" && saved.WithAddress("https://new.invalid",gateway).CustomKey()=="",
                "forget key on endpoint switch");
            var qwen=(saved with { Engine="qwen-http",Language="zh" })
                .WithQwenAddress("http://192.168.1.10:9000/v1","qwen-test").WithQwenKey("fixture-q");
            qwen.Save(settingsFile);
            qwen=SpeechSettings.Load(settingsFile);
            Check(qwen.QwenKey()=="fixture-q" && qwen.CustomKey()=="fixture-other","separate speech credentials");
            Check(qwen.WithQwenAddress("https://other.invalid","qwen-test").QwenKey()=="","Qwen address binding");
            Check(!File.ReadAllText(settingsFile).Contains("fixture-q"),"protect Qwen credential");
            var qtransport=new SpeechTransport(other,"zh","fixture-q","qwen-test");
            using (var qclient=new HttpRecognizer(qwen,qtransport,Path.Combine(dir,"no-whisper")))
            {
                await qclient.Check(default);
                Check(await qclient.Transcribe([0,0],default)=="下一页" && qtransport.Posts==1,"Qwen HTTP independent");
            }
            foreach (var row in new[]{(local,gateway,"fixture-local"),(custom,other,(string?)null),(saved,other,"fixture-other")})
            {
                var transport=new SpeechTransport(row.Item2,row.Item1.Language,row.Item3);
                using var client=new HttpRecognizer(row.Item1,transport,dir);
                await client.Check(default);
                Check(await client.Transcribe([0,0,0],default)=="下一页" && transport.Posts==1,"one final transcript");
            }
        }
        finally { root.Delete(true); }
    }

    // Optional integration check. No capture device or desktop task is involved.
    internal static async Task QwenStopChecks()
    {
        using (var loading=new QwenLocal("zh"))
        using (var cancel=new CancellationTokenSource(450))
        {
            try
            {
                await loading.Check(cancel.Token).WaitAsync(TimeSpan.FromSeconds(8));
                throw new Exception("load was not interrupted");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        }
        Console.WriteLine("OK cancelled Qwen startup");
        using var running=new QwenLocal("zh");
        await running.Check(default);
        using var stop=new CancellationTokenSource();
        var work=running.Transcribe(new short[Segments.Rate*3],stop.Token);
        stop.CancelAfter(20);
        try
        {
            await work.WaitAsync(TimeSpan.FromSeconds(8));
            throw new Exception("late transcript");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Console.WriteLine("OK cancelled Qwen inference");
    }

    private static void SpeechLevelChecks()
    {
        var analyzer=new SpeechLevel();
        short[] quiet=Enumerable.Repeat((short)32,Segments.Frame).ToArray();
        float[] vad=new float[Segments.Frame];
        analyzer.Analyze(quiet,vad);
        Check(vad[0]==32*32/32768f && quiet.All(x=>x==32),"bounded VAD gain, preserve meter input");
        short[] loud=new short[Segments.Frame];
        loud[0]=short.MinValue;
        loud[1]=short.MaxValue;
        analyzer.Analyze(loud,vad);
        Check(vad[0]==-1f && vad[1]==32767/32768f,"no analysis clipping after quiet speech");
        for (int i=0;i<8;i++) analyzer.Analyze(quiet,vad);
        Check(vad[0]==32*32/32768f,"recover within lead buffer after a transient");
        analyzer.Analyze(loud,vad);
        analyzer.Reset();
        analyzer.Analyze(quiet,vad);
        Check(vad[0]==32*32/32768f,"no gain carryover across utterances");

        var original=(short[])loud.Clone();
        SpeechLevel.Normalize(loud);
        Check(loud.SequenceEqual(original),"normal and full-scale audio are unchanged");
        var silent=new short[1003];
        SpeechLevel.Normalize(silent);
        Check(silent.All(x=>x==0),"preserve silence and non-frame-aligned buffers");
        var weak=Enumerable.Repeat((short)256,Segments.Frame*20).ToArray();
        weak[0]=short.MinValue;
        weak[1]=short.MaxValue;
        weak[2]=-128;
        weak[3]=0;
        SpeechLevel.Normalize(weak);
        Check(weak[0]<-24576 && weak[1]>24576 && weak[0]==-weak[1],"soft limiter keeps sign");
        Check(weak[2]==-4096 && weak[3]==0 && weak[^1]==8192,"constant gain across quiet command despite click");
        SpeechLevel.Normalize(quiet);
        Check(quiet.All(x=>x==32*64),"phrase gain limit");
    }

    private static async Task SpeechChecks()
    {
        SpeechLevelChecks();
        ActivityChecks();
        var delivered=new List<short[]>();
        var frames=new CaptureFrames(delivered.Add);
        short[] source=Enumerable.Range(0,1024).Select(n=>(short)n).ToArray();
        frames.Add(source,0,99);
        frames.Add(source,99,490);
        frames.Add(source,589,source.Length-589);
        Check(delivered.Count==2 && delivered.SelectMany(f=>f).SequenceEqual(source),"partial buffers in order");
        var levels=new List<string>();
        var meter=new InputMonitor(levels.Add);
        var muted=new short[Segments.Frame];
        for(int i=0;i<148;i++) meter.Add(muted);
        Check(levels.Count(x=>x=="NO_SIGNAL")==1 && levels[0]=="LEVEL 0","digital silence");
        for (int i=0;i<4;i++) meter.Add(source);
        Check(levels[^1]=="SIGNAL" && levels[^2]!="LEVEL 0","restored microphone");
        await SpeechOptions();
        await QwenHttpChecks();
        Check(Dictate.Level(0)==0 && Dictate.Level(31)>0 && Dictate.Level(32768)==100 && Dictate.Level(1024) is >45 and <55,
            "test levels reflect quiet and full scale");
        for(int i=0;i<8;i++) meter.Add(source);
        for(int i=0;i<20;i++) meter.Add(muted);
        Check(levels.Count(x=>x=="NO_VOICE")==1,"audible burst without voice evidence reported once");
        for(int i=0;i<16;i++) meter.Add(source,true);
        for(int i=0;i<20;i++) meter.Add(muted);
        Check(levels.Count(x=>x=="NO_VOICE")==1,"no incorrect warning after speech");
        RecordingDevice[] inputs=[new("foo","mic",2),new("bar","mic",0)];
        Check(RecordingDevices.Resolve("foo",inputs)==2 && RecordingDevices.Resolve("",inputs)==uint.MaxValue,
            "use stable ID despite duplicate names and enumeration order");
        try { RecordingDevices.Resolve("missing",inputs); throw new Exception("missing device silently changed"); }
        catch (SpeechFault e) { Check(e.Message=="DEVICE","missing device error"); }
        short[] silence=new short[Segments.Frame], voice=new short[Segments.Frame];
        voice[0]=1;
        void Frames(Action<short[]> push,int count,bool speech)
        {
            for (int i=0;i<count;i++) push(speech?voice:silence);
        }
        void Say(Action<short[]> push)
        {
            Frames(push,10,true);
            Frames(push,Segments.EndFrames,false);
        }
        var chunks=new List<short[]>();
        int onsets=0,resets=0,longs=0;
        var gate=new Segments(()=>onsets++,chunks.Add,()=>resets++,()=>longs++);
        float Score(short[] block)=>block[0];
        void Push(short[] block)=>gate.Push(block,Score(block));
        Frames(Push,30,false);
        Frames(Push,3,true);
        Frames(Push,16,false);
        Check(onsets==0 && chunks.Count==0,"ignore short noise");
        Frames(Push,10,true);
        Frames(Push,10,false);
        Frames(Push,9,true);
        Frames(Push,14,false);
        Check(onsets==1 && chunks.Count==0,"hold short gaps and incomplete tail");
        Push(silence);
        Check(chunks.Count==1 && chunks[0].Length==(10+10+10+9+8)*Segments.Frame && resets==1,
            "pre-roll and tail, no split in short gap");
        var encoded=Wave.Encode(chunks[0]);
        Check(BitConverter.ToInt32(encoded,24)==16000 && BitConverter.ToInt16(encoded,22)==1 &&
              BitConverter.ToInt32(encoded,40)==chunks[0].Length*2 && encoded.Length==chunks[0].Length*2+44,
              "mono PCM header");
        Frames(Push,2000,true);
        Frames(Push,20,false);
        Check(longs==1 && chunks.Count==1 && resets==2,"discard whole overlong phrase");
        Say(Push);
        Check(chunks.Count==2 && resets==3,"recover after overlong phrase");

        Frames(Push,3,true);
        Frames(Push,2,false);
        Frames(Push,2,true);
        Frames(Push,15,false);
        Check(chunks.Count==3,"bridge short low-energy onset gaps");
        int normalized=0;
        await Dictate.Stream((push,_)=>Say(push), Score,()=>{},(segment,_)=>
        {
            normalized=segment[0];
            return Task.FromResult("ok");
        },_=>{},default);
        Check(normalized==64 && voice[0]==1,"only the worker-owned segment is normalized");
        for (int i=0;i<30;i++) gate.Push(silence,.18f);
        Check(chunks.Count==3 && onsets==4,"low scores alone cannot trigger");
        for (int i=0;i<15;i++) gate.Push(voice,i%2==0?.38f:.22f);
        Frames(Push,15,false);
        Check(chunks.Count==4,"sustained weak interrupted speech");
        var messages=new ConcurrentQueue<string>();
        int calls=0;
        var blocked=new TaskCompletionSource<string>();
        var run=Dictate.Stream((push,_)=>{ Say(push); Say(push); Say(push); },
            Score,()=>{},(_,_)=> ++calls switch {
                1=>blocked.Task, 2=>Task.FromResult(" "), _=>Task.FromResult("second")
            },messages.Enqueue,default);
        string[] Events()=>messages.Where(s=>!s.StartsWith("TRANSCRIBING ")).ToArray();
        Check(Events().SequenceEqual(["READY","VOICE","VOICE","VOICE"]),"capture independent of blocked Whisper");
        blocked.SetResult("first");
        await run.WaitAsync(TimeSpan.FromSeconds(2));
        Check(calls==3 && Events().SequenceEqual(["READY","VOICE","VOICE","VOICE","TEXT first","EMPTY","TEXT second"]),
              "ordered final phrases, ignore empty result");

        while (messages.TryDequeue(out _)) { }
        calls=0;
        await Dictate.Stream((push,_)=>{ Say(push); Say(push); },Score,()=>{},(_,_)=>++calls==1
            ? Lost() : Task.FromResult("next"),
            messages.Enqueue,default);
        Check(messages.Count(s=>s=="RETRY")==1 && messages.Last()=="TEXT next" && calls==2,
            "transient failure keeps listening without replay");

        using var stop=new CancellationTokenSource();
        var late=new TaskCompletionSource<string>();
        var writing=new Signal();
        while (messages.TryDequeue(out _)) { }
        run=Dictate.Stream((push,_)=>{ Say(push); Say(push); },Score,()=>{},(_,_)=>
        {
            writing.TrySetResult();
            return late.Task;
        },messages.Enqueue,stop.Token);
        await writing.Task.WaitAsync(TimeSpan.FromSeconds(2));
        stop.Cancel();
        late.SetResult("late");
        await run.WaitAsync(TimeSpan.FromSeconds(2));
        Check(Events().SequenceEqual(["READY","VOICE","VOICE"]),"drop results in flight and queued after cancel");

        while (messages.TryDequeue(out _)) { }
        try
        {
            await Dictate.Stream((push,_)=>{ for (int i=0;i<6;i++) Say(push); },
                Score,()=>{},async (_,token)=>{ await Task.Delay(-1,token); return "late"; },
                messages.Enqueue,default).WaitAsync(TimeSpan.FromSeconds(2));
            throw new Exception("unbounded backlog");
        }
        catch (SpeechFault e) { Check(e.Message=="BUSY" && !messages.Any(s=>s.StartsWith("TEXT ")),"bounded queue"); }
        while (messages.TryDequeue(out _)) { }
        await Dictate.Stream((push,_)=>Frames(push,10,true),Score,()=>{},(_,_)=>Task.FromResult("incomplete"),
            messages.Enqueue,default);
        Check(messages.SequenceEqual(["READY","VOICE"]),"do not submit partial speech on close");
    }
}
