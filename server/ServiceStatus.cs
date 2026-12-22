using System.Diagnostics;
using ACEDive.Speech;

namespace ACEDive.QwenServer;

// The one transcription consumer publishes immutable snapshots. Audio and text
// never enter this object, including when a browser polls during inference.
internal sealed class ServiceStatus
{
    private sealed record Snapshot(long Received=0,long Completed=0,string Time="—",
        string Duration="—",string State="等待音频");
    private volatile Snapshot current=new();
    private long start;

    public void Begin()
    {
        start=Stopwatch.GetTimestamp();
        current=current with {Received=current.Received+1,Time=DateTime.Now.ToString("HH:mm:ss"),
            Duration="—",State="正在转写"};
    }

    public void End(bool hasText)
    {
        current=current with { Completed=current.Completed+(hasText ? 1 : 0),
            Duration=$"{Stopwatch.GetElapsedTime(start).TotalMilliseconds:0} ms",
            State=hasText ? "已转写" : "未识别到文字" };
    }

    public IResult Page(HttpContext context,bool ready)
    {
        var snapshot=current;
        var headers=context.Response.Headers;
        headers.CacheControl="no-store";
        headers["Content-Security-Policy"]="default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'";
        headers["Referrer-Policy"]="no-referrer";
        return Results.Content($$$"""
            <!doctype html>
            <html lang="zh-CN"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width,initial-scale=1">
            <meta http-equiv="refresh" content="3">
            <title>ACEDive · 语音服务</title>
            <style>
            *{box-sizing:border-box}
            body{margin:0;background:#f4f7fb;color:#18263a;font:15px "Segoe UI","Microsoft YaHei UI",sans-serif}
            main{width:min(560px,92%);margin:10vh auto}
            header,.brand,dl,footer{display:flex;align-items:center;justify-content:space-between}
            .brand{gap:10px;font-weight:600;font-size:18px}svg{width:32px;height:32px}
            .state{color:#156b52;background:#e2f5ee;border-radius:30px;padding:6px 13px}
            .loading{color:#87590d;background:#fff0d6}
            article{margin:20px 0;padding:26px;border-radius:22px;background:white;box-shadow:0 6px 26px #203e6410}
            h1{font-weight:600;font-size:24px;margin:0 0 26px}
            dl{gap:12px;margin:0 0 22px}
            dl div{flex:1;border-radius:14px;background:#f4f7fb;padding:18px}
            dt,footer,.row span{font-size:14px;color:#526580}
            dd{margin:4px 0 0;font-size:32px;font-weight:600;color:#115db8}
            .row{display:flex;align-items:baseline;justify-content:space-between;padding:11px 0;border-top:1px solid #edf1f6}
            article,dd{font-variant-numeric:tabular-nums}
            footer{font-size:13px;flex-wrap:wrap;gap:10px}
            </style></head><body><main>
            <header><div class="brand"><svg viewBox="0 0 32 32" aria-hidden="true">
            <rect width="32" height="32" rx="11" fill="#156fd7"/>
            <path d="M7 7 Q8 6 10 7 L25 14 Q27 16 24 17 L17 19 L14 26 Q12 28 11 24 Z" fill="white"/></svg>
            ACEDive</div><span class="state {{{(ready?"":"loading")}}}">{{{(ready?"服务就绪":"加载中")}}}</span></header>
            <article><h1>{{{QwenService.Model.Split('/')[^1]}}}</h1>
            <dl><div><dt>收到音频</dt><dd>{{{snapshot.Received}}}</dd></div>
            <div><dt>转出文字</dt><dd>{{{snapshot.Completed}}}</dd></div></dl>
            <div class="row"><span>最近一段</span>{{{snapshot.State}}}</div>
            <div class="row"><span>接收时间</span>{{{snapshot.Time}}}</div>
            <div class="row"><span>转写耗时</span>{{{snapshot.Duration}}}</div></article>
            <footer><code>POST /v1/audio/transcriptions</code><span>每 3 秒刷新</span></footer>
            </main></body></html>
            ""","text/html; charset=utf-8");
    }
}
