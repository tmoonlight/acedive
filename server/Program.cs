using System.Net.Sockets;
using ACEDive.Speech;

namespace ACEDive.QwenServer;

internal static class Program
{
    private static int Main()
    {
        Web.Prepare();
        return Serve(QwenService.Port,QwenService.StopName,QwenService.ReadyName).GetAwaiter().GetResult();
    }

    // Tests pass their own port and names, so they never meet the service in use.
    internal static async Task<int> Serve(int port,string stopName,string readyName)
    {
        using var stop=new EventWaitHandle(false,EventResetMode.ManualReset,stopName,out bool created);
        if (!created) return 2;
        using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,readyName);
        using var engine=new QwenLocal("auto");
        var server=QwenApi.Create(port,()=>ready.WaitOne(0) && engine.Alive,engine.Transcribe);
        var shutdown=ThreadPool.RegisterWaitForSingleObject(stop,(_,_)=>server.Stop(),null,Timeout.Infinite,true);
        try
        {
            // Reserve the loopback port before committing GPU memory.
            try { server.Start(); }
            catch (SocketException) { return 3; }
            await engine.Check(server.Stopping);
            ready.Set();
            using var watch=new Timer(_=>
            {
                if (!engine.Alive) server.Stop();
            },null,1000,1000);
            // An answer that never finishes must not keep the program alive.
            await Task.WhenAny(server.Stopped,Task.Delay(Timeout.Infinite,server.Stopping).ContinueWith(_=>Task.Delay(5000)).Unwrap());
            return 0;
        }
        catch (OperationCanceledException) when (stop.WaitOne(0)) { return 0; }
        catch (Exception) { return 1; }
        finally
        {
            ready.Reset();
            shutdown.Unregister(null);
        }
    }
}
