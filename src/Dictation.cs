using System.Diagnostics;

namespace ACEDive;

internal interface IDictation : IDisposable
{
    Task Listen(Action ready,Action started,Action<string> phrase,Action<string> status);
}

// A dedicated helper owns WinMM, Silero state and the selected transcriber.
// No microphone is opened until the user presses the microphone glyph.
internal sealed class Dictation(string? waveFile=null,Action<int>? meter=null) : IDictation
{
    private Process? process;
    private bool stopped;

    public async Task Listen(Action ready,Action started,Action<string> phrase,Action<string> status)
    {
        var exe=Path.Combine(AppContext.BaseDirectory,"ACEDive.Speech.exe");
        var info=new ProcessStartInfo(exe) {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=new UTF8Encoding(false)
        };
        if (waveFile!=null)
        {
            info.ArgumentList.Add("--wave");
            info.ArgumentList.Add(waveFile);
        }
        else if (meter!=null) info.ArgumentList.Add("--meter");
        info.Environment.Clear();
        foreach (var key in new[]{"SystemRoot","WINDIR","TEMP","TMP","USERPROFILE","LOCALAPPDATA","APPDATA","ProgramData","PATH"})
            if (Environment.GetEnvironmentVariable(key) is string value) info.Environment[key]=value;
        using var child=new Process { StartInfo=info };
        if (!child.Start()) throw new DiveError("无法启动本地听写");
        process=child;
        try
        {
            // Never forward native diagnostics to the MCP stdio transport.
            child.BeginErrorReadLine();
            while (!stopped && await child.StandardOutput.ReadLineAsync() is string line)
            {
                if (stopped) break;
                if (line=="READY") ready();
                else if (line=="VOICE") started();
                else if (line.StartsWith("LEVEL ",StringComparison.Ordinal) && int.TryParse(line[6..],out int value))
                    meter?.Invoke(value);
                else if (line=="NO_VOICE") status("有声音，未识别到人声");
                else if (line=="NO_SIGNAL") status("麦克风无输入，请切换设备");
                else if (line=="SIGNAL") status("");
                else if (line.StartsWith("TRANSCRIBING ",StringComparison.Ordinal)) status("识别中…");
                else if (line=="EMPTY") status("没听清，请再说一次");
                else if (line=="LONG") status("单句过长，请分开说");
                else if (line=="RETRY") status("转写失败，请检查语音服务");
                else if (line.StartsWith("TEXT ",StringComparison.Ordinal)) phrase(line[5..]);
                else if (line.StartsWith("ERROR ",StringComparison.Ordinal))
                    throw new DiveError(line[6..] switch
                    {
                        "CONFIG"=>"未找到 WhisperLocal 配置",
                        "KEY"=>"请检查语音服务密钥",
                        "SETTINGS"=>"请检查语音设置",
                        "ADDRESS"=>"请检查语音模型地址",
                        "DEVICE"=>"录音设备不可用，请重新选择",
                        "FORMAT"=>"语音接口未返回 text",
                        "MODEL"=>"请检查语音模型 ID 和接口协议",
                        "QWEN_HTTP"=>"本机 Qwen HTTP 服务不可用",
                        "QWEN_PORT"=>"本机 Qwen 服务端口已被占用",
                        "QWEN_MISSING"=>"未安装 Qwen3-ASR 本地环境",
                        "CUDA"=>"Qwen3-ASR 无法使用 CUDA",
                        "QWEN"=>"Qwen3-ASR 加载或识别失败",
                        "OFFLINE"=>"请先启动 WhisperLocal",
                        "VAD"=>"无法加载本机 Silero VAD",
                        "MIC"=>"无法读取麦克风",
                        "BUSY"=>"语音队列已满，请重试",
                        _=>"语音转写失败"
                    });
            }
            if (!stopped && (waveFile==null || !child.WaitForExit(1000) || child.ExitCode!=0))
                throw new DiveError("本地语音进程已退出");
        }
        finally { Dispose(); }
    }

    public void Dispose()
    {
        stopped=true;
        var child=process;
        process=null;
        if (child==null) return;
        try { child.StandardInput.Close(); }
        catch (IOException) { }
        try { if (!child.HasExited && !child.WaitForExit(250)) child.Kill(entireProcessTree:true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
    }
}
