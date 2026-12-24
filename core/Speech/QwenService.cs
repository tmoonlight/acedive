namespace ACEDive.Speech;

internal static class QwenService
{
    internal const int Port=8766;
    internal const string Url="http://127.0.0.1:8766/v1/audio/transcriptions";
    internal const string Model="Qwen/Qwen3-ASR-1.7B";
    internal const string StopName=@"Local\ACEDive.Qwen.8766.Stop";
    internal const string ReadyName=@"Local\ACEDive.Qwen.8766.Ready";

    internal static bool Running
    {
        get
        {
            if (!EventWaitHandle.TryOpenExisting(ReadyName,out var ready)) return false;
            using (ready) return ready.WaitOne(0);
        }
    }

    internal static bool Exists
    {
        get
        {
            if (!EventWaitHandle.TryOpenExisting(StopName,out var stop)) return false;
            stop.Dispose();
            return true;
        }
    }

    internal static void Stop()
    {
        if (EventWaitHandle.TryOpenExisting(StopName,out var stop))
            using (stop) stop.Set();
    }

    internal static async Task Start(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Running) return;
        string path=Files.Beside("ACEDive.QwenServer.exe");
        if (!File.Exists(path) || !SpeechSettings.QwenInstalled) throw new SpeechFault("QWEN_MISSING");
        // It outlives this program, so it gets no pipes and no other handles.
        using var child=Exists ? null : Child.Start(path,[],AppDomain.CurrentDomain.BaseDirectory,pipes:false);
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            while (!Running)
            {
                if (child is {Exited:true} && (child.ExitCode!=2 || !Exists))
                    throw new SpeechFault(child.ExitCode==3 ? "QWEN_PORT" : "QWEN_HTTP");
                if (child==null && !Exists) throw new SpeechFault("QWEN_HTTP");
                await Task.Delay(125,limit.Token);
            }
        }
        catch (OperationCanceledException)
        {
            if (child is {Exited:false} && !Running) Stop();
            throw;
        }
    }
}
