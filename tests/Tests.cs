using System;
using System.Diagnostics;
using System.Globalization;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ACEDive;

internal static partial class Tests
{
    static int assertions;

    // 旧框架没有不带结果的 TaskCompletionSource。
    sealed class Signal : TaskCompletionSource<bool> { internal bool TrySetResult()=>TrySetResult(true); }

    static DirectoryInfo TempFolder(string prefix="ACEDive-")=>
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),prefix+Guid.NewGuid().ToString("N")));

    // 合成画面不需要等待，也没有指针。
    abstract class Plain
    {
        public virtual Task Settle(CancellationToken token)=>Task.FromResult(true);
        public virtual Task Still(CancellationToken token)=>Task.FromResult(true);
        public virtual void Aim(System.Drawing.Point target) { }
        public virtual void Rest() { }
    }
    static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception(reason);
        Interlocked.Increment(ref assertions);
    }
    static void Reject(Action call)
    {
        try { call(); }
        catch (Exception e) when (e is DiveError or JsonException) { assertions++; return; }
        throw new Exception("expected rejection");
    }

    private const string Sample = """{"action":"point","x":48,"y":53,"label":"选择窗口"}""";
    private static readonly Model Fake = Profiles.Connect("unit","fake","https://desktop.invalid/v1","responses","fixture-only");
    sealed class Transport(bool responses, string expectedId = "fake") : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var route = responses ? "responses" : "chat/completions";
            Check(request.RequestUri!.AbsolutePath == "/v1/"+route,"API route");
            Check(request.Headers.Authorization?.Parameter=="fixture-only","authorization");
            var text = await request.Content!.ReadAsStringAsync(token);
            Check(!text.Contains("fixture-only"),"key in payload");
            using var doc = JsonDocument.Parse(text);
            Check(doc.RootElement.GetProperty("model").GetString() == expectedId,"wrong model sent");
            var blocks = responses ? doc.RootElement.GetProperty("input")[0].GetProperty("content")
                : doc.RootElement.GetProperty("messages")[1].GetProperty("content");
            var url = responses ? blocks[1].GetProperty("image_url") : blocks[1].GetProperty("image_url").GetProperty("url");
            Check(url.GetString()!.StartsWith("data:image/png;base64,"),"Missing image");
            var data = responses
                ? JsonSerializer.Serialize(new { model=expectedId, output=new[]{new {content=new[]{new {type="output_text",text=Sample}}}}})
                : JsonSerializer.Serialize(new { model=expectedId, choices=new[]{new {message=new{content=Sample}}}});
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(data)};
        }
    }

    private const string Annotate="""
        {"action":"annotate","label":"导出说明","seconds":15,"items":[
          {"kind":"text","x":36,"y":35,"text":"先找到要导出的项目报表","size":20},
          {"kind":"text","x":36,"y":110,"text":"选择蓝色的导出按钮","size":20},
          {"kind":"ellipse","x":282,"y":213,"x2":526,"y2":298,"color":"red"},
          {"kind":"arrow","x":234,"y":157,"x2":348,"y2":227,"color":"blue"},
          {"kind":"line","x":57,"y":169,"x2":205,"y2":169,"color":"orange"},
          {"kind":"stroke","points":[[54,275],[100,248],[134,260],[175,215]],"color":"green"},
          {"kind":"rect","x":23,"y":200,"x2":210,"y2":300,"color":"purple"}
        ]}
        """;

    static async Task Unit()
    {
        foreach (string name in new[]{"zh","zh-CN","zh-TW"})
            Check(Panel.ComposerPlaceholder(CultureInfo.GetCultureInfo(name))=="使用ACEDive控制电脑","Chinese composer: "+name);
        foreach (string name in new[]{"en-US","en-GB","ja-JP"})
            Check(Panel.ComposerPlaceholder(CultureInfo.GetCultureInfo(name))=="Control your PC with ACEDive","English composer: "+name);
        Check(Marshal.SizeOf(typeof(Input.Native))==(Environment.Is64BitProcess?40:28),"INPUT layout");
        var frame = new Frame(100,100,[1]);
        Check(Step.Parse(Annotate,540,340,true) is {Marks.Count:7,Seconds:15,Writes:false},"multiple marks");
        Reject(()=>Step.Parse(Annotate.Replace("526","560"),540,340,true));
        Reject(()=>Step.Parse(Annotate.Replace("stroke","unknown"),540,340,true));
        Reject(()=>Step.Parse(Annotate.Replace("275","-1"),540,340,true));
        Reject(()=>Step.Parse(Annotate.Replace("300","340"),540,340,true));
        var follow=new FollowClick(new Rectangle(-60,0,40,40),true);
        Check(!follow.Update(false,new(-50,20)),"held button must not advance");
        Check(!follow.Update(true,new(0,20)) && !follow.Update(false,new(-50,20)),"outside click");
        Check(!follow.Update(true,new(-50,20)) && follow.Update(false,new(-50,20)),"marked click");
        const string terra = "gpt-6.1-terra";
        Check(Profiles.TerraId == terra,"unexpected Terra default");
        static object Route(string name,string id,string vendor="acemodel") => new {
            name,model=id,models_dev_provider_id=vendor,provider="openai",api_protocol="responses",
            base_url="https://desktop.invalid/v1",api_key="fixture-only"
        };
        static Model Select(params object[] rows)
        {
            using var doc = JsonSerializer.SerializeToDocument(new {saved_models=rows});
            return Profiles.ResolveSaved(doc, terra);
        }
        var older=Route("legacy", "gpt-5.6-terra");
        var resolved=Select(older);
        Check(resolved.Id==terra && resolved.Name==terra && resolved.Responses,"must reuse connection only");
        Check(Select(older,Route("saved",terra)).Id==terra,"Terra by wire ID");
        Check(Select(Route(terra,"other")).Id==terra,"pin model ID even for misleading aliases");
        Reject(()=>Select(older,Route("second","gpt-5.6-terra")));
        Reject(()=>Select(Route("other","gpt-5.6-terra","other")));
        Reject(()=>Vision.VerifyTerra(null));
        Reject(()=>Vision.VerifyTerra("gpt-5.6-terra"));
        Reject(()=>Vision.VerifyTerra("gpt-6.1-terra-other"));
        Vision.VerifyTerra("gpt-6.1-terra-2026-12-14");
        using (var client = new HttpClient(new Transport(true, terra)))
            Check((await new Vision(client).Next(resolved,"task","",true,frame,default)).Action=="point","Terra transport");
        Check(frame.Map(new(50,50),new(-400,20,200,300))==new System.Drawing.Point(-299,171),"DPI / negative monitor");
        Reject(()=>frame.Map(new(100,50),new(0,0,10,10)));
        Check(!Step.Parse(Sample.Replace("point","click"),100,100,true).Writes,"guide input");
        Reject(()=>Step.Parse(Sample.Replace("48","-1"),100,100,true));
        Reject(()=>Step.Parse(Sample.Replace("48","100"),100,100,true));
        Reject(()=>Step.Parse(Sample.Replace("48","1.1"),100,100,true));
        Reject(()=>Step.Parse(Sample.Replace("point","shell"),100,100,false));
        Reject(()=>Step.Parse(Sample.Replace("\"y\":53","\"x\":2,\"y\":53"),100,100,false));
        Reject(()=>Step.Parse("""{"action":"type","label":"input","text":"line\nnext"}""",100,100,false));
        Reject(()=>Step.Parse("""{"action":"key","label":"key","key":"Enter"}""",100,100,true));
        Reject(()=>Profiles.Connect("t","t","https://key@unit.invalid/v1","responses",""));
        Reject(()=>Profiles.Connect("t","t","http://example.invalid/v1","responses",""));
        Reject(()=>Profiles.Connect("t","t","http://example.invalid/v1?key=foo","responses",""));
        Check(Profiles.Connect("t","t","https://test.invalid/alt/responses","chat_completions","").Responses,"native URL");
        string? oldEndpoint = Environment.GetEnvironmentVariable("ACECODE_PLUGIN_OPTION_ENDPOINT");
        string? oldKey = Environment.GetEnvironmentVariable("ACECODE_PLUGIN_OPTION_APIKEY");
        try
        {
            Environment.SetEnvironmentVariable("ACECODE_PLUGIN_OPTION_ENDPOINT","http://127.0.0.1:7700/v1");
            Environment.SetEnvironmentVariable("ACECODE_PLUGIN_OPTION_APIKEY",null);
            Check(Profiles.Resolve(terra).Key=="","unsafe saved key reuse");
        }
        finally
        {
            Environment.SetEnvironmentVariable("ACECODE_PLUGIN_OPTION_ENDPOINT",oldEndpoint);
            Environment.SetEnvironmentVariable("ACECODE_PLUGIN_OPTION_APIKEY",oldKey);
        }
        foreach(bool r in new[]{true,false})
        {
            using var http = new HttpClient(new Transport(r));
            var profile = Profiles.Connect("unit","fake","https://desktop.invalid/v1",r?"responses":"chat_completions","fixture-only");
            var a = await new Vision(http).Next(profile,"task","",true,frame,default);
            Check(a.Target is {X:48,Y:53},"target");
        }
        PlanChecks();
        var view = new View(new Target(1,2,"Test","Test"),new Rectangle(0,0,100,100),2,frame, Stopwatch.GetTimestamp());
        var click = Step.Parse(Sample.Replace("point","click"),100,100,false);
        Reject(()=>view.Compare(view with {Bounds=new Rectangle(2,0,100,100)},click));
        Check(view.Compare(view with {Owner=view.Owner with { Pid=3 }},click)==Drift.Place,"another window needs a new look");
        var type = Step.Parse("""{"action":"type","label":"文字","text":"测试"}""",100,100,false);
        Check(view.Compare(view with {Focus=3},type)==Drift.Place,"moved focus needs a new look");
        Check(view.Compare(view with {Focus=3},click)==Drift.None,"focus is irrelevant to a click");
        HitChecks(view,click);
        await RecoveryChecks();
        await Task.WhenAll(FalseStopChecks(),AccountChecks(),PointerChecks(),BatchChecks(),FoundationChecks());
        await SpeechChecks();
        Check(Input.Build(type,view).Length==4,"Unicode input");
        using var img = new Bitmap(100,100);
        var first = Frame.Encode(img);
        using(var g=Graphics.FromImage(img))g.FillRectangle(System.Drawing.Brushes.White,45,50,6,6);
        Check(!Picture.SameSpot(first,Frame.Encode(img),click.Target!.Value),"changed target");
        Check(Picture.SameSpot(first,first,click.Target!.Value),"identical target");
        Check(MarkerBounds.Find(first,new(45,52))==null,"blank image");
        using(var g=Graphics.FromImage(img))
        {
            g.FillRectangle(System.Drawing.Brushes.RoyalBlue,13,37,74,34);
            g.FillRectangle(System.Drawing.Brushes.White,44,48,9,9);
        }
        Check(MarkerBounds.Find(Frame.Encode(img),new(48,52))==new Rectangle(13,37,74,34),"button bounds");
        var notification = await Mcp.Handle("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", _ => throw new Exception());
        Check(notification==null,"notification must be silent");
        Check((await Mcp.Handle("{",_=>throw new Exception()))!.Contains("-32700"),"bad JSON");
        Console.WriteLine($"OK {assertions} assertions");
    }

    sealed class FakeBrain : IBrain
    {
        internal int Calls;
        internal string History="";
        internal bool Delay;
        internal bool Cancelled;
        internal Action? Response;
        internal bool IgnoreCancellation;
        public async Task<Step> Next(Model model, string goal, string history, bool guide, Frame frame, CancellationToken token)
        {
            Calls++;
            History=history;
            if (Delay)
            {
                if (IgnoreCancellation) await Task.Delay(650);
                else try { await Task.Delay(10000,token); }
                catch (OperationCanceledException) { Cancelled=true; throw; }
            }
            Response?.Invoke();
            if (goal=="聊天") return Step.Parse("""{"action":"done","label":"聊聊今天","text":"今天是个适合写代码的日子。\n你想从哪里开始？"}""",frame.Width,frame.Height,guide);
            if (goal=="提问") return Step.Parse("""{"action":"ask","label":"选择文件","text":"要打开哪一份？","x":40,"y":60}""",frame.Width,frame.Height,guide);
            if (goal=="circle") return Step.Parse(Annotate,frame.Width,frame.Height,guide);
            if (goal=="自动任务" && Calls==2) return new Step("key","下一项",null,default,"Tab",0);
            if ((goal=="画面变化" && Calls==2) || (goal=="持续变化" && Calls<=3))
                return new Step("click","新位置",new(frame.Width/(Calls+1),frame.Height/2),default,"",0);
            if (Calls>=2) return new Step("done","完成",null,default,"",0);
            return new Step(goal=="指路"?"point":"click","选择蓝色按钮",new(frame.Width/2,frame.Height/2),new(130,42),"",0);
        }
    }

    static void Save(Window window,string file)
    {
        const double scale=1.5;
        var target=new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth*scale),(int)Math.Ceiling(window.ActualHeight*scale),
                                         96*scale,96*scale,PixelFormats.Pbgra32);
        target.Render(window);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        using var stream=File.Create(file);
        encoder.Save(stream);
    }

    static void SaveComposite(Window fixture, Window overlay, string folder,string name="live-guide.png")
    {
        var layer = new DrawingVisual();
        var rect = new Rect(0,0,fixture.ActualWidth,fixture.ActualHeight);
        using (var dc=layer.RenderOpen())
        {
            dc.DrawRectangle(new VisualBrush(fixture),null,rect);
            dc.DrawRectangle(new VisualBrush(overlay),null,rect);
        }
        var image = new RenderTargetBitmap((int)rect.Width*2,(int)rect.Height*2,192,192,PixelFormats.Pbgra32);
        image.Render(layer);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var f=File.Create(Path.Combine(folder,name));
        encoder.Save(f);
    }

    sealed class MoveAfterFirst(IBrain brain,Action<Step> move) : IBrain
    {
        bool moved;
        public async Task<Step> Next(Model model,string goal,string history,bool guide,Frame frame,CancellationToken token)
        {
            var result=await brain.Next(model,goal,history,guide,frame,token);
            if (!moved)
            {
                moved=true;
                move(result);
                await Task.Delay(180,token);
            }
            return result;
        }
    }

    static async Task Live(string folder,bool recovery)
    {
        Directory.CreateDirectory(folder);
        // Only this code-created sample window is ever captured. Never enumerate user windows.
        var fixture = new Window { Width=580,Height=340, Left=32,Top=50,WindowStartupLocation=WindowStartupLocation.Manual,
            WindowStyle=WindowStyle.None,Background=System.Windows.Media.Brushes.White, Title="ACEDive demo"};
        fixture.Content=System.Windows.Markup.XamlReader.Parse("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Background="#F0F5FB" TextElement.FontFamily="Microsoft YaHei UI">
              <Border VerticalAlignment="Top" Background="#142D50" Padding="24,15">
                <DockPanel>
                  <TextBlock Text="ACEDive" FontFamily="Segoe UI" FontWeight="Bold" Foreground="White" FontSize="18"/>
                  <TextBlock Text="演示窗口" Foreground="#C7E4FF" HorizontalAlignment="Right" FontSize="13" VerticalAlignment="Center"/>
                </DockPanel>
              </Border>
              <Border Margin="24,80,24,24" Background="White" CornerRadius="14" Padding="24">
                <StackPanel>
                  <TextBlock Text="项目报表" Foreground="#132947" FontSize="20" FontWeight="SemiBold"/>
                  <TextBlock Text="最近 30 天" Foreground="#50647D" FontSize="13" Margin="0,7,0,22"/>
                  <Grid>
                    <StackPanel Orientation="Horizontal" VerticalAlignment="Bottom">
                      <Border Height="28" Width="20" Background="#BAE9FA" VerticalAlignment="Bottom"/>
                      <Border Height="42" Width="20" Margin="8,0" Background="#83CCF8" VerticalAlignment="Bottom"/>
                      <Border Height="36" Width="20" Background="#BAE9FA" VerticalAlignment="Bottom"/>
                      <Border Height="58" Width="20" Margin="8,0" Background="#83CCF8" VerticalAlignment="Bottom"/>
                      <Border Height="68" Width="20" Background="#4CA4FC" VerticalAlignment="Bottom"/>
                    </StackPanel>
                    <StackPanel Orientation="Horizontal" HorizontalAlignment="Right" VerticalAlignment="Center">
                      <Border Background="#EDF3FB" CornerRadius="9" Padding="17,10" Margin="0,0,12,0">
                        <TextBlock Text="预览" Foreground="#243952" FontSize="14"/>
                      </Border>
                      <Border Name="ExportTarget" Background="#1867DC" CornerRadius="9" Padding="22,10">
                        <TextBlock Text="导出报表" Foreground="White" FontSize="14" FontWeight="SemiBold"/>
                      </Border>
                    </StackPanel>
                  </Grid>
                </StackPanel>
              </Border>
            </Grid>
            """);
        fixture.Show();
        await Task.Delay(300);
        var handle=new WindowInteropHelper(fixture).Handle;
        var kind=new System.Text.StringBuilder(256);
        GetClassName(handle,kind,kind.Capacity);
        var window=new Target(handle,Desktop.Own,kind.ToString(),fixture.Title);
        var session=new FixtureSession(window);
        var shot=await session.Read(session.Current(),default);
        using var http=Web.CreateHttp();
        var profile=Profiles.Resolve(Profiles.DefaultName);
        Check(profile.Id=="gpt-6.1-terra","Expected gpt-6.1-terra");
        if (recovery)
        {
            var control=(System.Windows.Controls.Border)System.Windows.LogicalTreeHelper.FindLogicalNode(
                (DependencyObject)fixture.Content,"ExportTarget");
            bool OnButton(Step action) => action.Action=="click" && action.Target is {} pos &&
                new Rect(control.TranslatePoint(default,fixture),control.RenderSize).Contains(new System.Windows.Point(
                    pos.X*fixture.ActualWidth/shot.Image.Width,pos.Y*fixture.ActualHeight/shot.Image.Height));
            var moving=new MoveAfterFirst(new Vision(http),first=>{
                Check(OnButton(first),"initial location missed");
                ((FrameworkElement)control.Parent).Margin=new Thickness(0,0,155,0);
                fixture.UpdateLayout();
                Check(!OnButton(first),"old coordinate still valid");
                Console.WriteLine("Terra: initial target confirmed, moved button by 155 DIP before dispatch");
            });
            session.OnSend=action=>{
                Check(OnButton(action),"wrong click after move");
                ((System.Windows.Controls.TextBlock)control.Child).Text="已导出";
                control.Background=System.Windows.Media.Brushes.SeaGreen;
            };
            using var task=new Mission(profile,session.Current(),false);
            var end=await new Runner(session,moving).Run(task,
                "点击一次导出报表按钮，看到按钮变为已导出时即完成。",(_,_)=>{},task.Cancel.Token);
            Check(end.Step.Action=="done" && session.Sent==1 && task.Requests==3,"replan failed");
            Console.WriteLine($"{profile.Id} moved target -> replan -> single simulated click -> done, {task.Requests} requests");
            fixture.Close();
            return;
        }
        var start=Stopwatch.StartNew();
        var step=await new Vision(http).Next(profile,"请用 point 框出导出报表按钮，告诉我该点哪里。","",true,shot.Image,default);
        Check(step.Target!=null && step.Action=="point","Expected a pointer");
        var p=step.Target!.Value;
        double x=p.X*fixture.ActualWidth/shot.Image.Width, y=p.Y*fixture.ActualHeight/shot.Image.Height;
        Console.WriteLine($"{profile.Id} verified, synthetic UI {shot.Image.Width}x{shot.Image.Height}, predicted DIP ({x:F0},{y:F0}), {start.Elapsed.TotalSeconds:F1}s");
        var button=(System.Windows.Controls.Border)System.Windows.LogicalTreeHelper.FindLogicalNode((DependencyObject)fixture.Content,"ExportTarget");
        var at=button.TranslatePoint(default, fixture);
        Check(new Rect(at,button.RenderSize).Contains(new System.Windows.Point(x,y)),"missed export button");
        var overlay=new Overlay(shot,step);
        overlay.Display();
        await Task.Delay(350);
        SaveComposite(fixture,overlay,folder);
        overlay.Close();
        var drawing=await new Vision(http).Next(profile,
            "在图上同时画三个标注，用红色椭圆圈出导出报表按钮、画蓝色箭头指向它，在报表上方留白写一条文字「在这里导出报表」。请用 annotate。","",false,shot.Image,default);
        Check(drawing.Action=="annotate" && drawing.Marks.Count>=3,"missing marks");
        Console.WriteLine("Terra markings: "+string.Join(",",System.Linq.Enumerable.Select(drawing.Marks,m=>m.Kind)));
        var marked=new Overlay(shot,drawing);
        marked.Display();
        await Task.Delay(220);
        SaveComposite(fixture,marked,folder,"live-annotations.png");
        marked.Close();
        session.OnSend=action=>
        {
            Check(action.Action=="click" && action.Target!=null,"expected a click");
            var loc=action.Target!.Value;
            Check(new Rect(at,button.RenderSize).Contains(new System.Windows.Point(
                loc.X*fixture.ActualWidth/shot.Image.Width,loc.Y*fixture.ActualHeight/shot.Image.Height)),"wrong click");
            ((System.Windows.Controls.TextBlock)button.Child).Text="已导出";
            button.Background=System.Windows.Media.Brushes.SeaGreen;
        };
        using var mission=new Mission(profile,session.Current(),false);
        var result=await new Runner(session,new Vision(http)).Run(mission,
            "点击一次导出报表按钮，看到按钮变为已导出时即完成。",(_,_)=>{},mission.Cancel.Token);
        Check(result.Step.Action=="done" && session.Sent==1 && mission.Requests==2,"unexpected execution loop");
        Console.WriteLine("Terra: click -> updated fixture -> done");
        fixture.Close();
        Console.WriteLine("OK live synthetic window");
    }

    sealed class FixtureMic : IDictation
    {
        readonly Signal end=new();
        internal readonly Signal Opened=new();
        internal Action? Ready,Started;
        internal Action<string>? Text,Status;
        internal bool Closed;
        public Task Listen(Action ready,Action started,Action<string> phrase,Action<string> warning)
        {
            Ready=ready;
            Started=started;
            Text=phrase;
            Status=warning;
            Opened.TrySetResult();
            return end.Task;
        }
        public void Fail() => end.TrySetException(new DiveError("测试启动失败"));
        public void Dispose() { Closed=true; end.TrySetResult(); }
    }

    // The test runner need not own the OS foreground. Read only the synthetic HWND,
    // and substitute a counted sink for OS input. Production checks have no test mode.
    sealed class FixtureSession(Target fixture) : Plain, IScreenSession
    {
        internal int Sent,Reads;
        internal uint Input;
        internal bool Changed;
        internal string? Lost;
        public Action<Step>? OnSend;
        public uint InputTime()=>Input;
        public Display Current()=>new(fixture.Handle,Desktop.Bounds(fixture));
        public bool Connected(Display display)=>Current()==display;
        public Task<View> Read(Display display,CancellationToken token,System.Drawing.Point? inspect=null)
        {
            Check(display==Current() && fixture.Pid==Desktop.Own,"unexpected capture");
            if (Lost!=null) throw new DiveError(Lost);
            Reads++;
            var r = display.Area;
            using var image = new Bitmap(r.Width,r.Height,System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            using(var graphics=Graphics.FromImage(image))
            {
                var dc=graphics.GetHdc();
                try { Check(PrintWindow(fixture.Handle,dc,2),"fixture capture"); }
                finally { graphics.ReleaseHdc(dc); }
                if (Changed) graphics.Clear(System.Drawing.Color.Red);
            }
            return Task.FromResult(new View(fixture,r,fixture.Handle,Frame.Encode(image),Stopwatch.GetTimestamp()));
        }
        public Drift TrySend(View previous,View fresh,Step step,uint input,bool confirmed,CancellationToken token)
        {
            var drift=previous.Compare(fresh,step);
            if (drift==Drift.Place || (drift==Drift.Picture && !confirmed)) return drift;
            token.ThrowIfCancellationRequested();
            OnSend?.Invoke(step);
            Sent++;
            return Drift.None;
        }
    }
    [DllImport("user32")] private static extern bool PrintWindow(nint h,nint dc,uint flags);

    [DllImport("user32")] private static extern bool GetWindowDisplayAffinity(nint hwnd,out uint flags);

    static async Task CheckCapture(Panel panel,Window fixture,Target target)
    {
        var handle=new WindowInteropHelper(panel).Handle;
        var back=new WindowInteropHelper(fixture).Handle;
        var at=fixture.PointToScreen(new System.Windows.Point(55,55));
        Check(Desktop.SetWindowPos(handle,-1,(int)at.X,(int)at.Y,0,0,0x11),"move panel over test window");
        await Task.Delay(150);
        var center=panel.PointToScreen(new System.Windows.Point(119,28));
        var p=new System.Drawing.Point((int)center.X,(int)center.Y);
        var area=new Rectangle(p.X-40,p.Y-25,80,50);
        var session=new ScreenSession(handle);
        Check(Desktop.WindowFromPoint(p)==handle,"panel is visible above fixture");
        Check(session.ThroughPanel(p,()=>Desktop.WindowFromPoint(p))==back,"target below panel is reachable");
        Check(Desktop.WindowFromPoint(p)==handle,"restore interactive panel");
        // Sample only a small white patch inside the dedicated test window.
        Check(Desktop.Bounds(target).Contains(area),
              "test sample stays within fixture");
        var frame=await Task.Run(()=>Desktop.Snapshot(area,handle));
        using var stream=new MemoryStream(frame.Png);
        using var pixels=new Bitmap(stream);
        var color=pixels.GetPixel(40,25);
        Check(color.R==255 && color.G==255 && color.B==255,"panel leaked into capture: "+color);
        Check(GetWindowDisplayAffinity(handle,out uint affinity) && affinity==0,"release capture exclusion");
        Check(Desktop.WindowFromPoint(p)==handle && panel.IsVisible,"capture must leave panel visible");
    }

    [DllImport("user32")] private static extern nint SendMessageW(nint h,uint message,nint a,ref System.Drawing.Rectangle rect);

    // 场景：小框被拖到缩放 150% 的屏幕，Windows 发来缩放变化的通知。
    // 期望：内容跟着放大，代码用来换算像素的比例也一起变。按 4.5 编译的程序在新版框架上默认不跟随，
    // 要靠 program.config 打开。运行库早于 4.6.2 时不支持，保持主屏比例。
    static async Task CheckScale(Panel panel)
    {
        if (typeof(VisualTreeHelper).GetMethod("GetDpi")==null) { Console.WriteLine("SKIP per-monitor scale: old runtime"); return; }
        var handle=new WindowInteropHelper(panel).Handle;
        double normal=Dpi.Of(panel);
        var home=Desktop.SurfaceBounds(handle);
        async Task Change(double scale)
        {
            int dpi=(int)Math.Round(96*scale);
            // RECT 是左上右下，借 Rectangle 的四个整数传。
            var rect=new Rectangle(home.Left,home.Top,home.Left+(int)(267*scale),home.Top+(int)(64*scale));
            SendMessageW(handle,0x2e0,dpi<<16|dpi,ref rect);
            await Task.Delay(120);
        }
        double bigger=normal+.5;
        await Change(bigger);
        var grown=Desktop.SurfaceBounds(handle);
        double seen=Dpi.Of(panel),width=panel.ActualWidth;
        await Change(normal);
        Check(Math.Abs(seen-bigger)<.01 && Math.Abs(grown.Width-267*bigger)<=2 && Math.Abs(width-267)<1,$"scale {normal} -> {seen}, {grown.Width} px, {width} units");
        Check(Math.Abs(Dpi.Of(panel)-normal)<.01 && Math.Abs(Desktop.SurfaceBounds(handle).Width-home.Width)<=1,"back to the first screen");
    }

    static async Task CheckMenuPosition(Panel panel,FrameworkElement source)
    {
        var click=source.TranslatePoint(new System.Windows.Point(source.ActualWidth/2,source.ActualHeight/2),panel);
        var expected=panel.PointToScreen(click);
        var menu=panel.ShowSettings(click);
        try
        {
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            // The popup is positioned before the menu finishes its slide animation.
            var popup=(FrameworkElement)PresentationSource.FromVisual(menu)!.RootVisual!;
            var start=popup.PointToScreen(default);
            var end=popup.PointToScreen(new(popup.ActualWidth,popup.ActualHeight));
            Check(Math.Min(Math.Abs(start.X-expected.X),Math.Abs(end.X-expected.X))<=1 &&
                  Math.Min(Math.Abs(start.Y-expected.Y),Math.Abs(end.Y-expected.Y))<=1,
                  $"{source.Name} click {expected}, menu {start} to {end}");
        }
        finally { menu.IsOpen=false; }
    }

    static void CheckRims(Panel panel,bool voice)
    {
        var box=voice?panel.VoicePill:panel.Composer;
        var rim=voice?panel.VoiceRim:panel.ComposerRim;
        double w=box.ActualWidth,h=box.ActualHeight;
        DependencyObject? Hit(double x,double y) => panel.InputHitTest(
            box.TranslatePoint(new System.Windows.Point(x,y),panel)) as DependencyObject;
        foreach(var (x,y) in new[]{(0d,h/2),(w,h/2),(voice?h*.55:w/2,0d),(w/2,h),(h*.15,h*.15),(w-h*.15,h*.85)})
            Check(Hit(x,y)==rim,$"rim not draggable at {x},{y} voice={voice}");
        Check(Hit(0,0)!=rim && Hit(w/2,h/2)!=rim,"pill corners and center");
        Check(rim.Cursor==System.Windows.Input.Cursors.SizeAll,"missing move cursor");
        static bool Contains(FrameworkElement e,DependencyObject? hit)=>hit!=null && (e==hit || e.IsAncestorOf(hit));
        if (voice)
        {
            Check(Contains(panel.VoiceStop,Hit(w-15,h/2)),"stop must still work");
            Check(Contains(panel.Logo,Hit(w/2,0)) && panel.Logo.Cursor==System.Windows.Input.Cursors.SizeAll,
                "logo overlap remains draggable");
        }
        else
        {
            Check(Contains(panel.Goal,Hit(w/2,h/2)),"cannot select text");
            Check(Contains(panel.Go,Hit(w-17,h/2)),"microphone must still work");
        }
    }

    // Opt-in only. Exercise the OS move loop on our own isolated test panel.
    [DllImport("user32")] private static extern bool SetCursorPos(int x,int y);
    [DllImport("user32")] private static extern uint SendInput(uint count,Input.Native[] events,int size);

    static async Task CheckDrag(Panel panel,string folder)
    {
        var handle=new WindowInteropHelper(panel).Handle;
        var before=panel.PointToScreen(default);
        var edge=panel.Composer.PointToScreen(new System.Windows.Point(90,1));
        int x=(int)edge.X,y=(int)edge.Y;
        Check(Desktop.GetCursorPos(out var old) && Desktop.GetAsyncKeyState(1)>=0 &&
              Desktop.WindowFromPoint(new(x,y))==handle,"test panel must own the drag point");
        try
        {
            Check(SetCursorPos(x,y),"position pointer");
            for (int i=0;i<60 && !panel.ComposerLight.IsVisible;i++) await Task.Delay(25);
            panel.UpdateLayout();
            Desktop.GetCursorPos(out var cursor);
            var local=System.Windows.Input.Mouse.GetPosition(panel.Composer);
            Check(panel.ComposerRim.IsMouseOver && panel.ComposerLight.IsVisible,
                $"border highlight: over={panel.ComposerRim.IsMouseOver} light={panel.ComposerLight.Visibility} " +
                $"panel={panel.IsMouseOver} offset={cursor.X-x},{cursor.Y-y} own={Desktop.WindowFromPoint(cursor)==handle} " +
                $"mouse={local} element={System.Windows.Input.Mouse.DirectlyOver?.GetType().Name}");
            Save(panel,Path.Combine(folder,"border-hover.png"));
            await Task.Run(()=>
            {
                static bool Button(uint flags) =>
                    SendInput(1,[new Input.Native { Flags=flags }],Marshal.SizeOf(typeof(Input.Native)))==1;
                if (!Desktop.GetCursorPos(out var now) || now.X!=x || now.Y!=y ||
                    Desktop.WindowFromPoint(now)!=handle || Desktop.GetAsyncKeyState(1)<0 || !Button(2))
                    throw new Exception("drag target changed");
                try
                {
                    Thread.Sleep(120);
                    SetCursorPos(x+16,y+10);
                    Thread.Sleep(90);
                    SetCursorPos(x+48,y+32);
                    Thread.Sleep(120);
                }
                finally { if (!Button(4)) throw new Exception("failed to release test drag"); }
            });
            await Task.Delay(200);
            var after=panel.PointToScreen(default);
            Check(Math.Abs(after.X-before.X-48)<2 && Math.Abs(after.Y-before.Y-32)<2,
                $"window did not follow drag: {after-before}");
            var center=panel.Composer.PointToScreen(new System.Windows.Point(90,17));
            SetCursorPos((int)center.X,(int)center.Y);
            await Task.Delay(150);
            Check(!panel.ComposerLight.IsVisible && panel.Goal.IsMouseOver,"cursor returns to editor");
        }
        finally
        {
            if (Desktop.GetCursorPos(out var last) && Desktop.WindowFromPoint(last)==handle)
                SetCursorPos(old.X,old.Y);
        }
    }

    static async Task Ui(string folder,string? sample,bool drag)
    {
        Directory.CreateDirectory(folder);
        var fixture = new Window { Title="ACEDive test only", Width=540,Height=340, Left=42,Top=52,WindowStartupLocation=WindowStartupLocation.Manual,
            WindowStyle=WindowStyle.None,Background=System.Windows.Media.Brushes.White };
        var button = new System.Windows.Controls.Button {Content="Test target",Width=130,Height=42,Background=System.Windows.Media.Brushes.DodgerBlue};
        int clicks=0;
        button.Click += (_,_) => clicks++;
        fixture.Content=button;
        fixture.Show();
        var h=new WindowInteropHelper(fixture).Handle;
        var kind=new System.Text.StringBuilder(256);
        GetClassName(h,kind,kind.Capacity);
        var target=new Target(h,Desktop.Own,kind.ToString(),fixture.Title);
        var fake=new FakeBrain();
        var session=new FixtureSession(target);
        var mic=new FixtureMic();
        var panel=new Panel(fake,"",session,()=>mic);
        Check(panel.ModelName=="gpt-6.1-terra","wrong default panel model");
        panel.Show();
        await Task.Delay(300);
        var culture=CultureInfo.CurrentUICulture;
        string placeholder=Panel.ComposerPlaceholder(culture);
        Check(panel.Hint.Text==placeholder && panel.MicGlyph.IsVisible && !panel.SendGlyph.IsVisible,"idle");
        Check(System.Windows.Automation.AutomationProperties.GetName(panel.Goal)==placeholder,"initial accessible composer name");
        try
        {
            foreach (string name in new[]{"zh-CN","en-US"})
            {
                Thread.CurrentThread.CurrentUICulture=CultureInfo.GetCultureInfo(name);
                panel.Stop();
                string expected=Panel.ComposerPlaceholder(CultureInfo.CurrentUICulture);
                Check(panel.Hint.Text==expected && System.Windows.Automation.AutomationProperties.GetName(panel.Goal)==expected,
                    "localized reset: "+name);
                panel.OpenDraft("");
                Check(panel.Hint.Text==expected,"localized reopen: "+name);
                panel.UpdateLayout();
                var hint=panel.Hint;
                var text=new FormattedText(hint.Text,CultureInfo.CurrentUICulture,hint.FlowDirection,
                    new Typeface(hint.FontFamily,hint.FontStyle,hint.FontWeight,hint.FontStretch),hint.FontSize,
                    hint.Foreground);
                Check(text.WidthIncludingTrailingWhitespace<=hint.ActualWidth,"untrimmed composer: "+name);
                Save(panel,Path.Combine(folder,"panel-"+name+".png"));
            }
        }
        finally
        {
            Thread.CurrentThread.CurrentUICulture=culture;
            panel.OpenDraft("");
        }
        Check(session.Reads==0 && fake.Calls==0,"never capture on startup");
        Save(panel,Path.Combine(folder,"panel.png"));
        int hidden=0;
        panel.IsVisibleChanged+=(_,_)=>{ if(!panel.IsVisible) hidden++; };
        if (screen) await CheckCapture(panel,fixture,target);
        var corner=fixture.PointToScreen(new System.Windows.Point(20,190));
        if (screen) await CheckPointerWindow(h,new Rectangle((int)corner.X,(int)corner.Y,320,240));
        CheckRims(panel,false);
        await CheckScale(panel);
        await CheckMenuPosition(panel,panel.Goal);
        if (drag) await CheckDrag(panel,folder);
        var panelHandle=new WindowInteropHelper(panel).Handle;
        var foreground=Desktop.GetForegroundWindow();
        if (drag) Check(foreground==panelHandle,"test panel has input focus");
        Desktop.ReturnFocus(panelHandle,target);
        if (foreground==panelHandle)
            Check(Desktop.Foreground(target) && panel.IsVisible,"hand back focus without hiding");
        else
            Check(Desktop.GetForegroundWindow()==foreground && panel.IsVisible,"do not steal focus");
        Console.WriteLine(foreground==panelHandle ? "focus returned" : "background focus unchanged");
        void ClickMic() => panel.Go.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        var cancelled=mic;
        ClickMic();
        await cancelled.Opened.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Check(panel.State=="starting_voice" && panel.Active && !panel.Listening,"not ready yet");
        Check(panel.Composer.IsVisible && !panel.Voice.IsVisible && Math.Abs(panel.ActualHeight-64)<1,"keep original composer");
        Check(panel.LoadingGlyph.IsVisible && !panel.MicGlyph.IsVisible && !panel.StopGlyph.IsVisible &&
              !panel.SendGlyph.IsVisible,"one inline spinner");
        double angle=panel.LoadingRotation.Angle;
        await Task.Delay(145);
        Check(panel.LoadingRotation.HasAnimatedProperties && panel.LoadingRotation.Angle!=angle,"spinner rotates");
        Save(panel,Path.Combine(folder,"loading.png"));
        cancelled.Text!("忽略启动期间的语音");
        Check(session.Reads==0 && fake.Calls==0 && panel.State=="starting_voice","ignore early transcription");
        ClickMic();
        Check(cancelled.Closed && !panel.Active && !panel.LoadingRotation.HasAnimatedProperties &&
              panel.MicGlyph.IsVisible && panel.Composer.IsVisible,"second click cancels");
        mic=new FixtureMic();
        var failing=panel.Listen();
        await mic.Opened.Task.WaitAsync(TimeSpan.FromSeconds(3));
        cancelled.Ready!();
        Check(panel.LoadingGlyph.IsVisible && !panel.Voice.IsVisible,"ignore previous ready while restarting");
        mic.Fail();
        await failing;
        Check(!panel.Active && panel.MicGlyph.IsVisible && !panel.Voice.IsVisible &&
              panel.Hint.Text=="测试启动失败","failed start does not show badge");
        mic=new FixtureMic();
        var typing=panel.Listen();
        await mic.Opened.Task.WaitAsync(TimeSpan.FromSeconds(3));
        panel.Goal.Text="保留输入";
        await typing;
        mic.Ready!();
        Check(mic.Closed && panel.Goal.Text=="保留输入" && panel.SendGlyph.IsVisible && !panel.Voice.IsVisible,
            "typing cancels startup without losing text");
        mic=new FixtureMic();
        panel.Goal.Text="请指出蓝色按钮";
        Check(panel.SendGlyph.IsVisible && !panel.MicGlyph.IsVisible,"send affordance");
        panel.Goal.Clear();
        panel.PreviewGuide();
        await Task.Delay(120);
        panel.Stop();
        Check(fake.Calls==0 && session.Reads==0,"offline preview");
        await CheckAccountMenu(panel,folder);
        fixture.Topmost=true;
        await Task.Delay(180);
        panel.Goal.Text="指路";
        bool placeholderFlash=false;
        panel.Hint.IsVisibleChanged+=(_,_)=>{
            if (panel.Hint.IsVisible && panel.Hint.Text==placeholder) placeholderFlash=true;
        };
        var enter=new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(panel),Environment.TickCount,System.Windows.Input.Key.Enter)
            { RoutedEvent=UIElement.PreviewKeyDownEvent };
        panel.Goal.RaiseEvent(enter);
        Check(enter.Handled && !placeholderFlash && panel.Hint.Text=="指路" && panel.StopGlyph.IsVisible,
              $"direct transition from Enter to task: handled={enter.Handled}, flash={placeholderFlash}, hint={panel.Hint.Text}, stop={panel.StopGlyph.IsVisible}, state={panel.State}");
        await Until(()=>panel.State=="guiding","guide: "+panel.Hint.Text);
        await Task.Delay(150);
        var overlay=System.Linq.Enumerable.Single(System.Linq.Enumerable.OfType<Overlay>(Application.Current.Windows));
        Check(Desktop.GetForegroundWindow()!=overlay.Handle,"overlay took focus");
        var location=fixture.PointToScreen(new System.Windows.Point(280,181));
        Check(Desktop.WindowFromPoint(new((int)location.X,(int)location.Y))==h,"overlay not click-through");
        Save(overlay,Path.Combine(folder,"marker.png"));
        await panel.Continue();
        Check(panel.State=="done" && clicks==0 && session.Sent==0,"guide/done");
        fake.Calls=0;
        await panel.Submit("自动任务");
        Check(session.Sent==2 && panel.State=="done" && fake.Calls==3,"expected unattended loop: "+panel.Hint.Text);
        fake.Calls=0;
        fake.Response=()=>session.Changed=true;
        await panel.Submit("画面变化");
        Check(session.Sent==3 && panel.State=="done" && fake.Calls==3,"replanned stale frame");
        fake.Calls=0;
        fake.Response=()=>session.Changed=!session.Changed;
        await panel.Submit("持续变化");
        Check(session.Sent==3 && panel.Active && panel.State=="paused" && fake.Calls==3 &&
              panel.IsVisible && panel.Hint.Text.Contains("回车继续"),"pause after two retries");
        fake.Response=null;
        await panel.Continue();
        Check(panel.State=="done" && fake.Calls==4 && session.Sent==3,"continue preserved goal");
        session.Changed=false;
        fake.Calls=0;
        // 场景：打完一段话回车，还没问到模型就失败。回归：提示“请重试”，但打的字已经清掉，只能重打。
        // 期望：先看到原因，提示消失后原话回到输入框。提示显示约 4.2 秒。
        session.Lost="暂时看不到屏幕";
        await panel.Submit(" 帮我整理这段话 ");
        Check(panel.State=="stopped" && fake.Calls==0 && panel.Hint.Text=="暂时看不到屏幕" && panel.Goal.Text=="","先显示失败原因");
        await Task.Delay(4500);
        Check(panel.Goal.Text=="帮我整理这段话" && panel.SendGlyph.IsVisible && !panel.Active,"没发出去的话回到输入框: "+panel.Goal.Text);
        // 提示期间用户又动过输入框，就不再放回去，免得盖掉新写的内容或冒出不想要的旧话。
        await panel.Submit(panel.Goal.Text);
        panel.Goal.Text="新的";
        panel.Goal.Clear();
        await Task.Delay(4500);
        Check(panel.Goal.Text=="" && panel.Hint.Text==placeholder,"用户动过输入框后不再放回旧话: "+panel.Goal.Text);
        session.Lost=null;
        fake.Calls=0;
        await ReplyChecks(panel,fake,fixture,h,folder);
        fake.Calls=0;
        fake.Response=()=>session.Input++;
        await panel.Submit("用户接管");
        Check(session.Sent==3 && panel.State=="stopped","user input must veto action");
        fake.Response=null;
        fake.Calls=0;
        var listening=panel.Listen();
        await mic.Opened.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Check(panel.Composer.IsVisible && !panel.Badge.IsVisible && panel.LoadingGlyph.IsVisible,"wait for audio");
        mic.Ready!();
        await Task.Delay(150);
        Check(panel.Badge.IsVisible && panel.Listening, "ready reveals logo");
        Check(!panel.LoadingRotation.HasAnimatedProperties && !panel.LoadingGlyph.IsVisible,"ready stops spinner");
        // WPF snaps logical DIPs to physical pixels at fractional scaling.
        Check(Math.Abs(panel.ActualHeight-103)<1,$"unexpected badge height {panel.ActualHeight}");
        Check(panel.State=="listening" && !panel.Composer.IsVisible && panel.VoiceText.Text=="Listening","voice idle");
        CheckRims(panel,true);
        await CheckMenuPosition(panel,panel.Logo);
        panel.UpdateLevel(60);
        Check(panel.LevelCenter.Height>panel.LevelLeft.Height && panel.LevelLeft.Height>3,"voice meter visible");
        Save(panel,Path.Combine(folder,"listening.png"));
        panel.UpdateLevel(0);
        mic.Text!("circle");
        await Task.Delay(700);
        Check(panel.State=="annotating" && panel.Badge.Opacity==1,"voice work: "+panel.Hint.Text);
        mic.Ready!();
        Check(panel.State=="annotating" && panel.Badge.Opacity==1,"duplicate ready cannot reset work");
        Save(panel,Path.Combine(folder,"working.png"));
        var art=System.Linq.Enumerable.Single(System.Linq.Enumerable.OfType<Overlay>(Application.Current.Windows));
        Save(art,Path.Combine(folder,"drawings.png"));

        async Task Until(Func<bool> predicate,string description)
        {
            using var timeout=new CancellationTokenSource(3500);
            while (!predicate() && !timeout.IsCancellationRequested) await Task.Delay(25);
            Check(predicate(),description+" ("+panel.State+")");
        }

        int previousCalls=fake.Calls;
        mic.Started!();
        Check(panel.Listening && panel.State=="listening" && !art.IsVisible,"speech dismisses annotations");
        mic.Text!("  ");
        Check(fake.Calls==previousCalls && panel.State=="listening","empty phrase ignored");
        // No button or return key between final recognition results.
        if (sample==null) mic.Text!("第一句");
        else
        {
            using var replay=new Dictation(sample);
            string received="";
            int ready=0,active=0;
            await replay.Listen(()=>ready++,()=>{ active++; mic.Started!(); },
                text=>{ received=text; mic.Text!(text); },message=>Check(message=="识别中…","transcription state"));
            Check(ready==1 && active==1 && received.Contains("计算器"),"real Chinese speech pipe");
            Console.WriteLine("OK Silero -> local speech engine -> panel -> fixture task");
        }
        await Until(()=>panel.State=="listening" && fake.Calls==previousCalls+1,"first voice command completed");
        Check(panel.VoiceText.Text=="已完成" && panel.Listening,"retain outcome while the mic stays open");
        mic.Status!("");
        Check(panel.VoiceText.Text=="已完成","device recovery cannot erase the result");
        mic.Started!();
        Check(panel.VoiceText.Text=="正在听…","barge-in replaces the previous outcome");
        mic.Text!("第二句");
        await Until(()=>panel.State=="listening" && fake.Calls==previousCalls+2,"continuous voice command");
        Check(!mic.Closed && panel.VoiceText.Text=="已完成","same microphone after completion");
        for (int i=0;i<110 && panel.VoiceText.Text!="Listening";i++) await Task.Delay(50);
        Check(panel.Listening && panel.VoiceText.Text=="Listening","return to listening after showing outcome");

        fake.Delay=true;
        mic.Started!();
        mic.Text!("未完成");
        await Until(()=>panel.State=="thinking","old command in flight");
        mic.Started!();
        await Until(()=>fake.Cancelled && panel.State=="listening","speech onset interrupts before final text");
        fake.Delay=false;
        fake.Cancelled=false;
        fake.Response=()=>throw new DiveError("模型测试失败");
        mic.Text!("模拟失败");
        await Until(()=>panel.State=="listening" && panel.VoiceText.Text=="模型测试失败","recoverable error");
        fake.Response=null;
        mic.Started!();
        mic.Text!("再来一次");
        await Until(()=>panel.State=="listening" && fake.Calls==previousCalls+5,"command after error");
        Check(!mic.Closed && session.Sent==3,"no obsolete action sent");
        panel.Stop();
        await listening;
        Check(mic.Closed && !panel.Listening && panel.Composer.IsVisible,"release microphone");
        mic.Started!();
        mic.Text!("已停用");
        Check(!panel.Active,"ignore late speech");
        fake.Delay=true;
        var pending=panel.Submit("取消");
        await Task.Delay(450);
        panel.Stop();
        await pending;
        Check(fake.Cancelled && !panel.Active,"stop");
        fake.IgnoreCancellation=true;
        fake.Calls=0;
        pending=panel.Submit("迟到响应");
        await Task.Delay(320);
        panel.Stop();
        await pending;
        Check(session.Sent==3 && !panel.Active,"late input");
        Check(hidden==0,"panel vanished during observation or action review");
        panel.Close();
        fixture.Close();
        Console.WriteLine($"OK {assertions} window assertions");
    }

    [DllImport("user32", CharSet=CharSet.Unicode)] private static extern int GetClassName(nint h,System.Text.StringBuilder name,int size);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length>0 && args[0].StartsWith("--child")) return ChildMain(args);
        // 测试绝不读写用户真正的登录。真实模型检查除外，它用用户选好的配置。
        var accounts=TempFolder("ACEDive-account-");
        if (args is not [_, "--terra" or "--terra-recovery"])
            Account.Shared=new Account(new HttpClient(new Refusing()),accounts.FullName);
        try { return Execute(args); }
        finally { accounts.Delete(true); }
    }

    // 远程桌面最小化或断开时系统不提供画面，截屏一律失败。--no-screen 跳过要截屏的检查，
    // 只用来先跑其余部分，交付前必须在有画面时完整跑一遍。
    static bool screen=true;

    static int Execute(string[] args)
    {
        if (args.Contains("--no-screen"))
        {
            screen=false;
            args=args.Where(a=>a!="--no-screen").ToArray();
            Console.WriteLine("SKIP screen capture checks");
        }
        Web.Prepare();
        if (args.Length==0) { Unit().GetAwaiter().GetResult(); return 0; }
        if (args is ["--detector",var samples]) { ActivityReplay(samples); return 0; }
        if (args is ["--service",var phrase]) { QwenServiceChecks(phrase).GetAwaiter().GetResult(); return 0; }
        if (args is ["--qwen-stop"]) { QwenStopChecks().GetAwaiter().GetResult(); return 0; }
        if (args is ["--surfaces"]) return SurfaceProbe.Run();
        bool live=args.Length==2 && args[1] is "--terra" or "--terra-recovery";
        Environment.SetEnvironmentVariable("ACECODE_PLUGIN_OPTION_ENDPOINT",live ? null : "https://desktop.invalid/v1");
        Environment.SetEnvironmentVariable("ACECODE_PLUGIN_OPTION_MODEL",null);
        // A user's guide-only preference must not disable the simulated action
        // tests. Leave the live model tests on their configured profile.
        var isolated=live ? null : TempFolder("ACEDive-ui-");
        if (isolated!=null) Environment.SetEnvironmentVariable("ACECODE_PLUGIN_DATA",isolated.FullName);
        var app = new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_,_) =>
        {
            try { if(live) await Live(args[0],args[1]=="--terra-recovery"); else if (args is [_, "--settings"]) await SpeechWindowChecks(args[0]); else if (args is [_, "--focus"]) await FocusChecks(); else if (args is [_, "--pointer"]) { await RealPointerChecks(); Console.WriteLine("OK real pointer checks"); } else await Ui(args[0],args is [_, "--speech", var file] ? Path.GetFullPath(file) : null,args is [_, "--drag"]); app.Shutdown(); }
            catch (Exception e) { Console.Error.WriteLine(e); app.Shutdown(1); }
        };
        try { return app.Run(); }
        finally { isolated?.Delete(true); }
    }
}
