using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ACEDive;
using ACEDive.QwenServer;
using ACEDive.Speech;
using Microsoft.Win32;

// .NET Framework 4.5 缺的东西由 core 自己补。这里检查补上的部分和以前用的 .NET 8 行为一致。
internal static partial class Tests
{
    static async Task FoundationChecks()
    {
        JsonChecks();
        OldFileChecks();
        SystemChecks();
        ProxyChecks();
        await Task.WhenAll(ChildChecks(),ServerChecks());
    }

    static void JsonChecks()
    {
        // 场景：模型回复或设置文件写坏了。期望：整份拒绝，绝不猜着修。
        foreach (string bad in new[]{"","{","{\"a\":1,}","[1,]","[1 2]","{\"a\" 1}","{a:1}","'a'","nul","truex","01","-","1.",".5","+1","1e","0x1",
            "\"\\x\"","\"\\u12g4\"","\"a","\"a\nb\"","\"\\ud800\"","\"\\udc00\\ud800\"","{} {}","// c\n1","NaN",new string('[',70)+new string(']',70)})
            try { JsonDocument.Parse(bad); throw new Exception("accepted "+bad); }
            catch (JsonException) { Interlocked.Increment(ref assertions); }
        var root=JsonDocument.Parse(" { \"n\" : [ 0, -7, 1.0, 1e2, 2147483648 ], \"s\" : \"\\u4e2d\\n\\\"\\/\\ud83d\\ude00\", \"d\" : 1, \"d\" : 2, \"x\" : null, \"t\" : true } ").RootElement;
        var numbers=root.GetProperty("n");
        // 场景：坐标写成 1.0 或 1e2。期望：不算整数，和以前一样拒绝，不四舍五入。
        Check(numbers[0].GetInt32()==0 && numbers[1].GetInt32()==-7 && !numbers[2].TryGetInt32(out _) && !numbers[3].TryGetInt32(out _) &&
            !numbers[4].TryGetInt32(out _) && numbers[4].TryGetInt64(out long wide) && wide==2147483648,"whole numbers only");
        Check(root.GetProperty("s").GetString()=="中\n\"/😀" && root.GetProperty("x").GetString()==null,"text");
        // 重名字段要看得到，Step.Parse 靠它拒绝自相矛盾的指令。
        Check(root.EnumerateObject().Count(p=>p.Name=="d")==2 && root.GetProperty("d").GetInt32()==2,"duplicates stay visible");
        try { root.GetProperty("s").TryGetInt32(out _); throw new Exception("text read as a number"); }
        catch (InvalidOperationException) { assertions++; }
        // 带 BOM 的设置文件照样能读，不是 UTF-8 的拒绝。
        Check(JsonDocument.Parse(new MemoryStream([0xef,0xbb,0xbf,(byte)'1'])).RootElement.GetInt32()==1,"BOM");
        try { JsonDocument.Parse([(byte)'"',0xff,(byte)'"']); throw new Exception("not UTF-8"); }
        catch (JsonException) { assertions++; }
        // 场景：插件设置页按 UTF-8 读结果行，而窗口程序的控制台编码不确定。期望：输出只有 ASCII。
        string text=JsonSerializer.Serialize(new { ok=true,message="已登录 \"😀\"\t",items=new object?[]{1,2L,null,"a\\b"},map=new Dictionary<string,object> { ["k"]=root } });
        Check(text.All(c=>c is >= ' ' and < (char)127),"plain ASCII: "+text);
        var again=JsonDocument.Parse(text).RootElement;
        Check(again.GetProperty("message").GetString()=="已登录 \"😀\"\t" && again.GetProperty("items").ToString()=="[1,2,null,\"a\\\\b\"]" &&
            again.GetProperty("map").GetProperty("k").GetProperty("n").GetArrayLength()==5,"round trip");
    }

    static void OldFileChecks()
    {
        // 场景：从 0.7.1 升级。期望：登录、偏好和语音设置原样沿用。内容照 0.7.1 实际写出的格式，
        // 多出来的 VisionModels 是它顺带写出的，读的时候跳过。
        var login=JsonSerializer.Deserialize<Login>(Encoding.UTF8.GetBytes("""
            {"Access":"acd_x","Refresh":"acr_y","Expires":"2027-01-08T03:04:05.1234567+00:00","User":"\u6D4B\u8BD5","Preferred":"aurora","Models":[{"Id":"aurora","Vision":true},{"Id":"grok","Vision":false}],"VisionModels":["aurora"]}
            """))!;
        Check(login.Access=="acd_x" && login.Refresh=="acr_y" && login.User=="测试" && login.Preferred=="aurora" &&
            login.Expires==new DateTimeOffset(2027,1,8,3,4,5,TimeSpan.Zero).AddTicks(1234567) && login.VisionModels.SequenceEqual(["aurora"]),"old login");
        var same=JsonSerializer.Deserialize<Login>(JsonSerializer.SerializeToUtf8Bytes(login))!;
        Check(same.Expires==login.Expires && same.Models!.SequenceEqual(login.Models!),"login round trip");
        Check(JsonSerializer.Deserialize<Preferences>(Encoding.UTF8.GetBytes("""{"Model":"m","ConfiguredDefault":"d","OnlyGuide":true,"Instructions":"\u4E00\n\u4E8C"}"""))
            ==new Preferences("m","d",true,"一\n二"),"old preferences");
        Check(JsonSerializer.Deserialize<SpeechSettings>(Encoding.UTF8.GetBytes("""{"Language":"zh","DeviceId":"{0.0.1}.x","DeviceName":"\u9EA6","Endpoint":"","ProtectedKey":"","Engine":"qwen-http","QwenEndpoint":"http://127.0.0.1:8766/v1/audio/transcriptions","QwenModel":"Qwen/Qwen3-ASR-1.7B","QwenProtectedKey":""}"""))
            ==new SpeechSettings(DeviceId:"{0.0.1}.x",DeviceName:"麦",Engine:"qwen-http"),"old speech settings");
        // 类型对不上就当成读不懂，不要半信半疑地用。
        foreach (string bad in new[]{"""{"Model":1}""","""{"Model":"m","OnlyGuide":"yes"}""","[]","3"})
            try { JsonSerializer.Deserialize<Preferences>(Encoding.UTF8.GetBytes(bad)); throw new Exception("accepted "+bad); }
            catch (JsonException) { assertions++; }

        // 换掉旧文件要么成功要么保留原样，不留下临时文件。
        var folder=TempFolder();
        try
        {
            string file=Path.Combine(folder.FullName,"new","a.json");
            Files.Store(file,[1]);
            Files.Store(file,[2,3]);
            Check(File.ReadAllBytes(file).SequenceEqual(new byte[]{2,3}),"replace");
            using (new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.None))
                try { Files.Store(file,[9]); throw new Exception("replaced an open file"); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            Check(File.ReadAllBytes(file).Length==2 && Directory.GetFiles(Path.GetDirectoryName(file)!).Length==1,"keep the old file, no leftovers");
        }
        finally { folder.Delete(true); }
    }

    static void SystemChecks()
    {
        // 场景：没有兼容声明的程序会被告知系统是 Windows 8。期望：拿到真实版本，否则截图排除和指针会悄悄关掉。
        int build=int.Parse((string)Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion","CurrentBuildNumber","0")!);
        Check(Os.AtLeast(6,1,0) && !Os.AtLeast(99,0,0) && Os.AtLeast(10,0,19041)==build>=19041,"real Windows version");
        Check((ServicePointManager.SecurityProtocol&SecurityProtocolType.Tls12)!=0,"TLS 1.2 is not on by default in 4.5");
        // 录音用的 WinMM 结构按 32 位和 64 位各有固定大小，错了会写坏内存。这里不打开麦克风。
        static int Size(Type owner,string name)=>Marshal.SizeOf(owner.GetNestedType(name,System.Reflection.BindingFlags.NonPublic)!);
        bool wide=IntPtr.Size==8;
        Check(Size(typeof(Microphone),"Format")==18 && Size(typeof(Microphone),"Header")==(wide?48:32) &&
            Size(typeof(RecordingDevices),"Caps")==80 && Size(typeof(Child),"Startup")==(wide?112:72),"native layouts");
        long before=Clock.Now;
        Thread.Sleep(30);
        Check(Clock.Now-before is >=15 and <2000,"clock");
        foreach (var (path,full) in new[]{(@"C:\a",true),("c:/a",true),(@"\\s\a",true),("C:a",false),(@"\a",false),("a",false),("",false),("1:\\a",false)})
            Check(Files.Absolute(path)==full,"absolute path: "+path);
        Check(Secure.Same("ab","ab") && !Secure.Same("ab","ac") && !Secure.Same("ab","abc") && Secure.Random(32).Length==32,"compare secrets");
        Check(Convert.ToBase64String(Secure.Sha256(Encoding.ASCII.GetBytes("abc")))=="ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0=","SHA-256");
        Check(new[]{1,2,3,4}.TakeLast(3).Append(9).Prepend(0).SequenceEqual([0,2,3,4,9]) && Num.Bits(0x7f01)==8,"sequences");
    }

    static void ProxyChecks()
    {
        static EnvironmentProxy? Read(params string[] rows)=>EnvironmentProxy.Read(name=>
            rows.FirstOrDefault(r=>r.StartsWith(name+"=",StringComparison.OrdinalIgnoreCase))?.Substring(name.Length+1));
        // 没设代理变量时沿用 Windows 的代理设置。SOCKS 用不了，同样沿用。
        Check(Read()==null && Read("HTTPS_PROXY= ")==null && Read("ALL_PROXY=socks5://127.0.0.1:1")==null,"Windows settings remain");
        var proxy=Read("https_proxy=http://me:p%40ss@10.0.0.1:8080","no_proxy=.corp, exact.test")!;
        var target=new Uri("https://acecode.cc/a");
        Check(!proxy.IsBypassed(target) && proxy.GetProxy(target).AbsoluteUri=="http://10.0.0.1:8080/" &&
            proxy.Credentials is NetworkCredential { UserName:"me",Password:"p@ss" },"proxy with a login");
        Check(proxy.IsBypassed(new Uri("https://x.corp")) && proxy.IsBypassed(new Uri("https://exact.test")) && !proxy.IsBypassed(new Uri("https://not-exact.test")) &&
            proxy.IsBypassed(new Uri("https://127.0.0.1:9")) && proxy.IsBypassed(new Uri("http://acecode.cc")),"direct addresses");
        Check(!Read("ALL_PROXY=10.0.0.1:3128")!.IsBypassed(new Uri("http://a.test")),"address without a scheme");
    }

    [DllImport("shell32",CharSet=CharSet.Unicode)] private static extern nint CommandLineToArgvW(string line,out int count);
    [DllImport("kernel32")] private static extern nint LocalFree(nint memory);

    // 由 ChildChecks 启动的子进程：报告收到了什么。
    static int ChildMain(string[] args)
    {
        using var output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)) { AutoFlush=true };
        if (args[0]=="--child-windows") return ChildWindows(output);
        if (args[0]=="--child-wait") { Thread.Sleep(20000); return 0; }
        if (args[0]=="--child-parent")
        {
            using var inner=Process.Start(new ProcessStartInfo(typeof(Tests).Assembly.Location,"--child-wait") { UseShellExecute=false,CreateNoWindow=true })!;
            output.WriteLine(inner.Id);
            Thread.Sleep(20000);
            return 0;
        }
        int first=Console.OpenStandardInput().ReadByte();
        output.WriteLine(JsonSerializer.Serialize(new { args=args.Skip(1).ToArray(),first,names=Environment.GetEnvironmentVariables().Keys.Cast<string>().ToArray() }));
        return 7;
    }

    static async Task ChildChecks()
    {
        string exe=typeof(Tests).Assembly.Location,here=Path.GetDirectoryName(exe)!;
        string[] tricky=["plain","有 空格","","a\"b",@"C:\x y\",@"\\s\\""q",@"tail\"];
        nint list=CommandLineToArgvW("x "+string.Join(" ",tricky.Select(Child.Quote)),out int count);
        var read=Enumerable.Range(1,count-1).Select(i=>Marshal.PtrToStringUni(Marshal.ReadIntPtr(list,i*IntPtr.Size))!).ToArray();
        LocalFree(list);
        Check(read.SequenceEqual(tricky),"quoting: "+string.Join("|",read));

        // 期望：参数原样到达，环境只有给出的几项（不能带上视觉模型的密钥），输入的第一个字节就是发出的那个。
        var environment=new Dictionary<string,string> { ["SystemRoot"]=Environment.GetEnvironmentVariable("SystemRoot")!,["Given"]="值=1" };
        using (var child=Child.Start(exe,["--child",..tricky],here,environment:environment))
        {
            child.Input!.WriteByte(5);
            child.Input.Flush();
            var answer=JsonDocument.Parse((await child.Output!.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)))!).RootElement;
            Check(answer.GetProperty("args").EnumerateArray().Select(a=>a.GetString()!).SequenceEqual(tricky) && answer.GetProperty("first").GetInt32()==5,"arguments and input arrive unchanged");
            var names=answer.GetProperty("names").EnumerateArray().Select(n=>n.GetString()!).ToArray();
            Check(names.Contains("Given") && !names.Contains("PATH",StringComparer.OrdinalIgnoreCase),"only the given environment: "+string.Join(",",names));
            Check(child.Wait(3000) && child.ExitCode==7,"exit code");
        }

        // 停止时连同它启动的进程一起结束。Python 环境的启动器会再开一个真正的解释器。
        using (var child=Child.Start(exe,["--child-parent"],here))
        {
            using var inner=Process.GetProcessById(int.Parse((await child.Output!.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)))!));
            child.Kill();
            Check(child.Wait(3000) && inner.WaitForExit(3000),"the whole family ends");
        }

        // 场景：常驻的服务由插件进程启动。期望：它不占着插件进程的管道，否则宿主一直等不到结束。
        using var held=new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.In,HandleInheritability.Inheritable);
        var lasting=Child.Start(exe,["--child-wait"],here,pipes:false);
        var piped=Child.Start(exe,["--child-wait"],here);
        try
        {
            held.DisposeLocalCopyOfClientHandle();
            Check(await Task.Run(()=>held.ReadByte()).WaitAsync(TimeSpan.FromSeconds(3))==-1,"no stray handles in either kind of child");
        }
        finally
        {
            lasting.Kill();
            piped.Kill();
            lasting.Dispose();
            piped.Dispose();
        }
        try { Child.Start(Path.Combine(here,"missing.exe"),[],here); throw new Exception("started nothing"); }
        catch (System.ComponentModel.Win32Exception) { assertions++; }
    }

    static async Task ServerChecks()
    {
        int calls=0;
        var server=QwenApi.Create(0,()=>true,(pcm,lang,_)=>{ calls++; return Task.FromResult(lang+pcm.Length); });
        server.Start();
        try
        {
            // 直接写原始报文，返回状态码和正文。
            async Task<(int Status,string Text)> Raw(string head,byte[]? body=null)
            {
                using var client=new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback,server.Url.Port);
                var stream=client.GetStream();
                byte[] start=Encoding.ASCII.GetBytes(head.Replace("\n","\r\n")+"\r\n\r\n");
                await stream.WriteAsync(start,0,start.Length);
                if (body!=null) await stream.WriteAsync(body,0,body.Length);
                string all=await new StreamReader(stream).ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(8));
                return (int.Parse(all.Split(' ')[1]),all);
            }
            const string local="\nHost: 127.0.0.1", post="POST /v1/audio/transcriptions HTTP/1.1"+local;
            Check((await Raw("GET /health HTTP/1.1"+local)).Status==200,"loopback");
            // 网页借一个指向本机的域名也不能访问。
            Check((await Raw("GET /health HTTP/1.1\nHost: evil.test")).Status==403 && (await Raw("GET /health HTTP/1.1")).Status==403,"other host names");
            Check((await Raw("GET /nothing HTTP/1.1"+local)).Status==404 && (await Raw("DELETE /health HTTP/1.1"+local)).Status==405,"unknown routes");
            Check((await Raw("nonsense")).Status==400 && (await Raw(post+"\nContent-Length: 1\nContent-Length: 2")).Status==400 &&
                (await Raw(post+"\nContent-Length: 2\nTransfer-Encoding: chunked")).Status==400,"ambiguous requests");
            Check((await Raw("GET / HTTP/1.1"+local+"\nX: "+new string('a',20000))).Status==431,"long headers");
            Check((await Raw(post+"\nContent-Length: 3000000")).Status==413,"too large");
            Check((await Raw(post+"\nContent-Type: text/plain\nContent-Length: 2",[1,2])).Status==415,"other content");

            byte[] Body(string file)=>Encoding.ASCII.GetBytes("--b\r\nContent-Disposition: form-data; name=\"model\"\r\n\r\n"+QwenService.Model+
                "\r\n--b\r\nContent-Disposition: form-data; name=language\r\n\r\n\r\n--b\r\nContent-Disposition: form-data; name=\""+file+"\"; filename=\"a;b.wav\"\r\nContent-Type: audio/wav\r\n\r\n")
                .Concat(Wave.Encode(new short[600])).Concat(Encoding.ASCII.GetBytes("\r\n--b--\r\n")).ToArray();
            byte[] good=Body("file");
            string type="\nContent-Type: multipart/form-data; boundary=\"b\"";
            // curl 发较大的表单时先问一句能不能发，不回答它要多等一秒。
            var asked=await Raw(post+type+"\nExpect: 100-continue\nContent-Length: "+good.Length,good);
            Check(asked.Status==100 && asked.Text.Contains("HTTP/1.1 200 OK") && asked.Text.EndsWith("{\"text\":\"auto600\"}"),"curl style upload: "+asked.Text);
            // 分块发送的客户端。块的边界落在表单中间。
            byte[] Chunk(int from,int n)=>Encoding.ASCII.GetBytes(n.ToString("x")+"\r\n").Concat(good.Skip(from).Take(n)).Concat(new byte[]{13,10}).ToArray();
            var parts=Chunk(0,77).Concat(Chunk(77,good.Length-77)).Concat(Encoding.ASCII.GetBytes("0\r\n\r\n")).ToArray();
            Check((await Raw(post+type+"\nTransfer-Encoding: chunked",parts)).Text.EndsWith("{\"text\":\"auto600\"}") && calls==2,"chunked upload");
            byte[] wrong=Body("other"),cut=good.Take(good.Length-8).ToArray();
            Check((await Raw(post+type+"\nContent-Length: "+wrong.Length,wrong)).Status==400 && (await Raw(post+type+"\nContent-Length: "+cut.Length,cut)).Status==400 && calls==2,"broken forms");
            // 端口已被占用要能认出来，不能两个服务抢同一个端口。
            var second=new LocalHttp(server.Url.Port,1,_=>Task.FromResult(new Response(200)));
            try { second.Start(); throw new Exception("shared a port"); }
            catch (SocketException) { assertions++; }
        }
        finally
        {
            server.Stop();
            await server.Stopped.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}
