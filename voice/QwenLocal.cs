using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace ACEDive.Speech;

internal sealed class QwenLocal(string language) : IRecognizer
{
    private readonly Process worker=new();
    private bool running;

    public async Task Check(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string script=Path.Combine(AppContext.BaseDirectory,"qwen_worker.py");
        if (!SpeechSettings.QwenInstalled || !File.Exists(script)) throw new SpeechFault("QWEN_MISSING");
        var info=new ProcessStartInfo(SpeechSettings.QwenPython)
        {
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=SpeechSettings.QwenHome,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8,StandardInputEncoding=new UTF8Encoding(false)
        };
        foreach (string arg in new[]{"-I","-B","-X","utf8",script,SpeechSettings.QwenWeights})
            info.ArgumentList.Add(arg);
        worker.StartInfo=info;
        if (!worker.Start()) throw new SpeechFault("QWEN");
        running=true;
        worker.BeginErrorReadLine();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        using var cancel=limit.Token.Register(Stop);
        JsonElement ready;
        try { ready=await Read(limit.Token); }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        token.ThrowIfCancellationRequested();
        if (!ready.TryGetProperty("ready",out var ok) || ok.ValueKind!=JsonValueKind.True)
            throw new SpeechFault("QWEN");
    }

    // Dictate.Stream has one consumer, so only one request can own the pipe.
    public Task<string> Transcribe(short[] samples,CancellationToken token)=>Transcribe(samples,language,token);

    internal bool Alive=>running && !worker.HasExited;
    internal async Task<string> Transcribe(short[] samples,string lang,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        using var cancel=limit.Token.Register(Stop);
        try
        {
            int length=checked(samples.Length*2);
            var frame=new byte[length+5];
            BinaryPrimitives.WriteInt32LittleEndian(frame,length);
            frame[4]=lang switch { "zh"=>1, "en"=>2, "auto"=>0, _=>throw new SpeechFault("SETTINGS") };
            Buffer.BlockCopy(samples,0,frame,5,length);
            Stream input=worker.StandardInput.BaseStream;
            await input.WriteAsync(frame,limit.Token);
            await input.FlushAsync(limit.Token);
            var reply=await Read(limit.Token);
            token.ThrowIfCancellationRequested();
            if (!reply.TryGetProperty("text",out var text)) throw new SpeechFault("QWEN");
            return (text.GetString() ?? "").Replace('\r',' ').Replace('\n',' ').Replace('\0',' ').Trim();
        }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        catch (SpeechFault) { throw; }
        catch (Exception) { throw new SpeechFault("QWEN"); }
    }

    private async Task<JsonElement> Read(CancellationToken token)
    {
        var line=await worker.StandardOutput.ReadLineAsync(token);
        if (line==null) throw new SpeechFault("QWEN");
        var message=JsonSerializer.Deserialize<JsonElement>(line);
        if (message.TryGetProperty("error",out var code))
            throw new SpeechFault(code.GetString()=="CUDA" ? "CUDA" : "QWEN");
        return message;
    }

    private void Stop()
    {
        if (!running) return;
        try { if (!worker.HasExited) worker.Kill(entireProcessTree:true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
    }

    public void Dispose()
    {
        Stop();
        worker.Dispose();
        running=false;
    }
}
