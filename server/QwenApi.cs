using ACEDive.Speech;

namespace ACEDive.QwenServer;

internal static class QwenApi
{
    private const int MaxBytes=2*1024*1024;
    private const string Route="/v1/audio/transcriptions";

    // Only a local inference delegate is supplied. There is no HTTP upstream.
    internal static LocalHttp Create(int port,Func<bool> ready,
        Func<short[],string,CancellationToken,Task<string>> transcribe)
    {
        var serial=new SemaphoreSlim(1,1);
        var status=new ServiceStatus();
        LocalHttp server=null!;
        return server=new LocalHttp(port,MaxBytes,async request=>
        {
            // A web page must not reach this service, neither directly nor through a
            // name that points here.
            string host=request.Header("Host").Split(':')[0].ToLowerInvariant();
            if (host is not ("127.0.0.1" or "localhost") || request.Has("Origin")) return new Response(403);
            switch (request.Method,request.Path)
            {
                case ("GET","/"):
                case ("GET",Route): return status.Page(ready());
                case ("GET","/health"):
                    return ready() ? Response.Json(new { status="ok",service="ACEDive.Qwen",model=QwenService.Model }) : new Response(503);
                case ("GET","/v1/models"):
                    return Response.Json(new { @object="list",data=new[]{new { id=QwenService.Model,@object="model" }} });
                case ("POST",Route): return await Handle(request).ConfigureAwait(false);
                default: return new Response(request.Path is "/" or "/health" or "/v1/models" or Route ? 405 : 404);
            }
        });

        static Response Refuse(string reason)=>Response.Json(new { error=reason },400);

        async Task<Response> Handle(Request request)
        {
            if (!ready()) return new Response(503);
            string type=request.Header("Content-Type");
            if (!type.StartsWith("multipart/form-data",StringComparison.OrdinalIgnoreCase)) return new Response(415);
            if (!await serial.WaitAsync(0).ConfigureAwait(false)) return new Response(429);
            try
            {
                var form=Form.Parse(type,request.Body);
                if (form["model"]!=QwenService.Model) return Refuse("model");
                string language=form["language"] switch
                {
                    "zh" or "Chinese"=>"zh","en" or "English"=>"en","" or "auto"=>"auto",_=>""
                };
                if (language=="" || form["response_format"] is not ("" or "json")) return Refuse("format");
                if (form.File("file") is not { } audio) return Refuse("file");
                var samples=Wave.Decode(new MemoryStream(audio));
                // Drain a started result even on client disconnect. A newer
                // request must never consume the previous reply on the pipe.
                status.Begin();
                string text=await transcribe(samples,language,server.Stopping).ConfigureAwait(false);
                status.End(!string.IsNullOrWhiteSpace(text));
                return Response.Json(new { text });
            }
            catch (Exception e) when (e is EndOfStreamException or InvalidDataException or SpeechFault {Message:"WAV"})
            {
                return Refuse("expected mono 16kHz PCM16 WAV");
            }
            catch (Exception e) when (e is SpeechFault or OperationCanceledException)
            {
                server.Stop();
                return new Response(503);
            }
            finally { serial.Release(); }
        }
    }
}
