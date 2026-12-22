using System.Text;
using System.Threading.Channels;

namespace ACEDive.Speech;

internal static class Dictate
{
    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding=new UTF8Encoding(false);
        bool live=args is [] or ["--meter"];
        string[] files=args switch
        {
            ["--wave",var path]=>[path],
            ["--wave",var source,"--language","zh" or "en" or "auto"]=>[source],
            ["--waves","qwen" or "whisper",.. var list]=>list,
            _=>[]
        };
        if (!live && files.Length==0) return 2;
        using var stop=new CancellationTokenSource();
        if (live)
        {
            // The parent owns the input pipe for the entire voice session.
            new Thread(()=>
            {
                try { Console.OpenStandardInput().ReadByte(); }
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
                        vad.Score,vad.Reset,engine.Transcribe,Console.WriteLine,stop.Token);
                }
                return 0;
            }
            error="MIC";
            await Stream((receive,token)=>
            {
                Microphone.Capture(settings.DeviceId,receive,token);
            },vad.Score,vad.Reset,engine.Transcribe,Console.WriteLine,stop.Token,meter:args is ["--meter"]);
            return 0;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 0; }
        catch (SpeechFault fault) { error=fault.Message; }
        catch (Exception) { }
        Console.WriteLine("ERROR "+error);
        return 1;
    }

    // Peak indicator, mapped from -60 to 0 dBFS. Shared by test and live listening.
    internal static int Level(int peak)=>peak<=2 ? 0 :
        Math.Clamp((int)Math.Round(100+100.0/3*Math.Log10(peak/32768.0)),8,100);

    internal static async Task Stream(Action<Action<short[]>,CancellationToken> capture,
        Func<short[],float> score,Action reset,Func<short[],CancellationToken,Task<string>> recognize,
        Action<string> emit,CancellationToken cancellation,bool meter=false)
    {
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var token=lifetime.Token;
        var queue=Channel.CreateBounded<short[]>(new BoundedChannelOptions(3) { SingleReader=true,SingleWriter=true });
        void Send(string line)
        {
            token.ThrowIfCancellationRequested();
            emit(line);
        }
        var segments=new Segments(()=>Send("VOICE"),samples=>
        {
            if (!queue.Writer.TryWrite(samples)) throw new SpeechFault("BUSY");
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
                await foreach (var samples in queue.Reader.ReadAllAsync(token))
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
                        e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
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
            queue.Writer.TryComplete();
            await consumer;
        }
    }
}
