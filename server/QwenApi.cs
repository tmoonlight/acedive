using System.Net;
using ACEDive.Speech;
using Microsoft.AspNetCore.Http.Features;

namespace ACEDive.QwenServer;

internal static class QwenApi
{
    private const int MaxBytes=2*1024*1024;
    // Only a local inference delegate is supplied. There is no HTTP upstream.
    internal static WebApplication Create(int port,Func<bool> ready,
        Func<short[],string,CancellationToken,Task<string>> transcribe)
    {
        var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args=[] });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options=>
        {
            options.Listen(IPAddress.Loopback,port);
            options.Limits.MaxRequestBodySize=MaxBytes;
            options.Limits.MaxConcurrentConnections=16;
        });
        builder.Services.Configure<FormOptions>(options=>
        {
            options.MemoryBufferThreshold=MaxBytes;
            options.MultipartBodyLengthLimit=MaxBytes;
            options.ValueCountLimit=10;
            options.ValueLengthLimit=1024;
        });
        var app=builder.Build();
        var serial=new SemaphoreSlim(1,1);
        app.Lifetime.ApplicationStopped.Register(serial.Dispose);
        app.Use(async (context,next)=>
        {
            if (context.Request.Host.Host is not ("127.0.0.1" or "localhost") ||
                context.Request.Headers.ContainsKey("Origin"))
            {
                context.Response.StatusCode=403;
                return;
            }
            await next();
        });
        var status=new ServiceStatus();
        IResult Status(HttpContext context)=>status.Page(context,ready());
        app.MapGet("/",Status);
        app.MapGet("/v1/audio/transcriptions",Status);
        app.MapGet("/health",()=>ready()
            ? Results.Ok(new { status="ok",service="ACEDive.Qwen",model=QwenService.Model })
            : Results.StatusCode(503));
        app.MapGet("/v1/models",()=>Results.Ok(new { @object="list",data=new[]{new { id=QwenService.Model,@object="model" }} }));
        app.MapPost("/v1/audio/transcriptions",Handle);

        async Task<IResult> Handle(HttpRequest request)
        {
            if (!ready()) return Results.StatusCode(503);
            if (request.ContentType?.StartsWith("multipart/form-data",StringComparison.OrdinalIgnoreCase)!=true)
                return Results.StatusCode(415);
            if (!await serial.WaitAsync(0,request.HttpContext.RequestAborted)) return Results.StatusCode(429);
            try
            {
                var form=await request.ReadFormAsync(request.HttpContext.RequestAborted);
                if (form["model"].ToString()!=QwenService.Model) return Results.BadRequest(new {error="model"});
                string language=form["language"].ToString() switch
                {
                    "zh" or "Chinese"=>"zh","en" or "English"=>"en","" or "auto"=>"auto",_=>""
                };
                if (language=="" || form["response_format"].ToString() is not ("" or "json"))
                    return Results.BadRequest(new {error="format"});
                if (form.Files.Count!=1 || form.Files["file"] is not IFormFile audio)
                    return Results.BadRequest(new {error="file"});
                using var stream=audio.OpenReadStream();
                var samples=Wave.Decode(stream);
                request.HttpContext.RequestAborted.ThrowIfCancellationRequested();
                // Drain a started result even on client disconnect. A newer
                // request must never consume the previous reply on the pipe.
                status.Begin();
                string text=await transcribe(samples,language,app.Lifetime.ApplicationStopping);
                status.End(!string.IsNullOrWhiteSpace(text));
                return Results.Ok(new { text });
            }
            catch (Exception e) when (e is EndOfStreamException or InvalidDataException or SpeechFault {Message:"WAV"})
            {
                return Results.BadRequest(new { error="expected mono 16kHz PCM16 WAV" });
            }
            catch (SpeechFault)
            {
                app.Lifetime.StopApplication();
                return Results.StatusCode(503);
            }
            finally { serial.Release(); }
        }
        return app;
    }
}
