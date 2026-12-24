namespace ACEDive.Speech;

internal sealed class QwenLocal(string language) : IRecognizer
{
    private Child? worker;

    public async Task Check(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string script=Files.Beside("qwen_worker.py");
        if (!SpeechSettings.QwenInstalled || !File.Exists(script)) throw new SpeechFault("QWEN_MISSING");
        worker=Child.Start(SpeechSettings.QwenPython,["-I","-B","-X","utf8",script,SpeechSettings.QwenWeights],SpeechSettings.QwenHome);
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

    internal bool Alive=>worker is { Exited: false };
    internal async Task<string> Transcribe(short[] samples,string lang,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        using var cancel=limit.Token.Register(Stop);
        try
        {
            // Length as little endian, language code, samples.
            int length=checked(samples.Length*2);
            var frame=new byte[length+5];
            BitConverter.GetBytes(length).CopyTo(frame,0);
            frame[4]=lang switch { "zh"=>1, "en"=>2, "auto"=>0, _=>throw new SpeechFault("SETTINGS") };
            Buffer.BlockCopy(samples,0,frame,5,length);
            var input=worker!.Input!;
            await input.WriteAsync(frame,0,frame.Length,limit.Token);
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

    // Cancelling kills the worker, which ends the read.
    private async Task<JsonElement> Read(CancellationToken token)
    {
        string? line=await worker!.Output!.ReadLineAsync();
        token.ThrowIfCancellationRequested();
        if (line==null) throw new SpeechFault("QWEN");
        using var message=JsonDocument.Parse(line);
        if (message.RootElement.TryGetProperty("error",out var code))
            throw new SpeechFault(code.GetString()=="CUDA" ? "CUDA" : "QWEN");
        return message.RootElement;
    }

    private void Stop()=>worker?.Kill();

    public void Dispose()
    {
        Stop();
        worker?.Dispose();
        worker=null;
    }
}
