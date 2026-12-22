using ACEDive.Speech;
using ACEDive.QwenServer;

using var stop=new EventWaitHandle(false,EventResetMode.ManualReset,QwenService.StopName,out bool created);
if (!created) return 2;
using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,QwenService.ReadyName);
using var engine=new QwenLocal("auto");
await using var app=QwenApi.Create(QwenService.Port,()=>ready.WaitOne(0) && engine.Alive,engine.Transcribe);
var shutdown=ThreadPool.RegisterWaitForSingleObject(stop,(_,_)=>app.Lifetime.StopApplication(),
    null,Timeout.Infinite,true);
try
{
    // Reserve the loopback port before committing GPU memory.
    try { await app.StartAsync(); }
    catch (IOException) { return 3; }
    await engine.Check(app.Lifetime.ApplicationStopping);
    ready.Set();
    await using var watch=new Timer(_=>
    {
        if (!engine.Alive) app.Lifetime.StopApplication();
    },null,1000,1000);
    await app.WaitForShutdownAsync();
    return 0;
}
catch (OperationCanceledException) when (stop.WaitOne(0)) { return 0; }
catch (Exception) { return 1; }
finally
{
    ready.Reset();
    shutdown.Unregister(null);
}
