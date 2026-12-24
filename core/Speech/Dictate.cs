using System.Net.Http;

namespace ACEDive.Speech;

internal static class Dictate
{
    internal static async Task<int> Run(string[] args)
    {
        // Not Console.Out: its encoding depends on the console, and there may be none.
        using var output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)) { AutoFlush=true,NewLine="\n" };
        // Two threads report: one listens, the other transcribes.
        void Print(string line) { lock (output) output.WriteLine(line); }
        bool live=args is [] or ["--meter"];
        string[] files=args switch
        {
            ["--wave",var path]=>[path],
            ["--wave",var source,"--language","zh" or "en" or "auto"]=>[source],
            ["--waves","qwen" or "whisper",_,..]=>args.Skip(2).ToArray(),
            _=>[]
        };
        if (!live && files.Length==0) return 2;
        using var stop=new CancellationTokenSource();
        if (live)
        {
            // The parent owns the input pipe for the entire voice session.
            new Thread(()=>
            {
                // Only the end of the pipe counts. Stray bytes are not a stop signal.
                try { using var input=Console.OpenStandardInput(); while (input.ReadByte()>=0) { } }
                catch (IOException) { }
                try { stop.Cancel(); } catch (ObjectDisposedException) { }
            }) { IsBackground=true }.Start();
        }

        string error="CONFIG";
        try
        {
            // Replays use local engines only, never the user's custom server.
            var settings=live ? SpeechSettings.Load() : new SpeechSettings(
                Language:args is ["--wave",_,"--language",var lang]?lang:"zh",
                Engine:args[0]=="--waves"?args[1]:"");
            error="VAD";
            using var vad=Silero.Open();
            bool qwen=settings.EffectiveEngine=="qwen";
            error=qwen?"QWEN":settings.EffectiveEngine=="qwen-http"?"QWEN_HTTP":"OFFLINE";
            using IRecognizer engine=qwen ? new QwenLocal(settings.Language) : new HttpRecognizer(settings);
            await engine.Check(stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            if (!live)
            {
                error="WAV";
                foreach (var file in files)
                {
                    vad.Reset();
                    await Stream((receive,token)=>Wave.Replay(file,receive,token),
                        vad.Score,vad.Reset,engine.Transcribe,Print,stop.Token);
                }
                return 0;
            }
            error="MIC";
            await Stream((receive,token)=>
            {
                Microphone.Capture(settings.DeviceId,receive,token);
            },vad.Score,vad.Reset,engine.Transcribe,Print,stop.Token,meter:args is ["--meter"]);
            return 0;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 0; }
        catch (SpeechFault fault) { error=fault.Message; }
        catch (Exception) { }
        Print("ERROR "+error);
        return 1;
    }

    // Peak indicator, mapped from -60 to 0 dBFS. Shared by test and live listening.
    internal static int Level(int peak)=>peak<=2 ? 0 :
        Num.Clamp((int)Math.Round(100+100.0/3*Math.Log10(peak/32768.0)),8,100);

    internal static async Task Stream(Action<Action<short[]>,CancellationToken> capture,
        Func<short[],float> score,Action reset,Func<short[],CancellationToken,Task<string>> recognize,
        Action<string> emit,CancellationToken cancellation,bool meter=false)
    {
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var token=lifetime.Token;
        var queue=new Inbox<short[]>(3);
        void Send(string line)
        {
            token.ThrowIfCancellationRequested();
            emit(line);
        }
        var segments=new Segments(()=>Send("VOICE"),samples=>
        {
            if (!queue.TryAdd(samples)) throw new SpeechFault("BUSY");
        },reset,()=>Send("LONG"));
        var monitor=meter ? new InputMonitor(Send) : null;
        bool ready=false;
        void Receive(short[] block)
        {
            token.ThrowIfCancellationRequested();
            float probability=score(block);
            if (!ready) { Send("READY"); ready=true; }
            segments.Push(block,probability);
            monitor?.Add(block,segments.Speaking);
        }

        async Task Consume()
        {
            try
            {
                while (await queue.Take(token) is { Any:true,Item:var samples })
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        Send("TRANSCRIBING "+samples.Length*1000/Segments.Rate);
                        SpeechLevel.Normalize(samples);
                        token.ThrowIfCancellationRequested();
                        var text=await recognize(samples,token);
                        Send(string.IsNullOrWhiteSpace(text) ? "EMPTY" : "TEXT "+text);
                    }
                    catch (Exception e) when (!token.IsCancellationRequested &&
                        e is HttpRequestException or OperationCanceledException or JsonException)
                    {
                        // A timeout loses this phrase only. Never retry an old command.
                        Send("RETRY");
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (SpeechFault) { lifetime.Cancel(); throw; }
            catch (Exception) { lifetime.Cancel(); throw new SpeechFault("RECOGNIZE"); }
        }

        var consumer=Consume();
        try { capture(Receive,token); }
        catch { lifetime.Cancel(); throw; }
        finally
        {
            queue.Close();
            await consumer;
        }
    }
}
