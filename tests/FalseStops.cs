using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ACEDive;

// 误停回归：用合成画面跑完整的任务循环。画面和窗口在“模型思考”期间变化，
// 检查该继续的继续、该停的停。不截真实桌面，也不发送输入。
// 发出前的判定直接调用正式代码的 View.Check，这里只提供窗口现状。
internal static partial class Tests
{
    sealed class Scene : Plain, IScreenSession, IBrain
    {
        internal static readonly Rectangle Area=new(0,0,1200,800);
        internal static readonly Point Spot=new(600,400);
        internal readonly List<Step> Sent=[];
        internal readonly List<string> Histories=[];
        internal readonly Queue<Step> Plan=new();
        internal int Reads,Asked;
        internal uint Input=7;
        internal nint Focus=4;
        internal Target Owner=new(1,3,"fixture","");
        // 每次截图时调用，参数是第几次截图。
        internal Action<Graphics,int>? Paint;
        // 模型思考期间发生的事，参数是第几次请求。
        internal Action<int>? Thinking;
        // 两次截图都做完、动作发出之前发生的事，参数是第几次尝试。
        internal Action<int>? Sending;
        // 动作送达之后发生的事。
        internal Action<Step>? OnSent;
        // 每次截图之前发生的事，参数是第几次截图。
        internal Action<int>? Reading;
        internal Action<string>? Said;
        private int attempts;

        public Display Current()=>new(1,Area);
        public uint InputTime()=>Input;
        public bool Connected(Display display)=>display==Current();
        private Surface Front=>new(Owner.Pid,Area);
        public Task<View> Read(Display display,CancellationToken token,Point? inspect=null)
        {
            Reads++;
            Reading?.Invoke(Reads);
            using var image=new Bitmap(Area.Width,Area.Height);
            using (var g=Graphics.FromImage(image))
            {
                g.Clear(Color.White);
                g.FillRectangle(Brushes.RoyalBlue,Spot.X-60,Spot.Y-20,120,40);
                Paint?.Invoke(g,Reads);
            }
            return Task.FromResult(new View(Owner,Area,Focus,Frame.Encode(image),Stopwatch.GetTimestamp()) {
                Surfaces=new Dictionary<nint,Surface> { [Owner.Handle]=Front }
            });
        }
        public Drift TrySend(View before,View fresh,Step step,uint input,bool confirmed,CancellationToken token)
        {
            Sending?.Invoke(++attempts);
            var drift=View.Check(before,fresh,step,confirmed,()=>new(Owner==before.Owner,Area,Focus,
                step.Target==null ? null : new Hit(before.Location(step),Owner.Handle,Front)));
            if (Input!=input) throw new DiveError("已让出控制");
            if (drift==Drift.None) { Sent.Add(step); OnSent?.Invoke(step); }
            return drift;
        }
        public Task<Step> Next(Model model,string goal,string history,bool guide,Frame frame,CancellationToken token)
        {
            Asked++;
            Histories.Add(history);
            Thinking?.Invoke(Asked);
            return Task.FromResult(Plan.Count>0 ? Plan.Dequeue() : Finished);
        }
    }

    static readonly Step Finished=new("done","完成",null,default,"",0);
    static Step ClickAt(int x,int y)=>new("click","点按钮",new Point(x,y),default,"",0);
    static readonly Step Center=ClickAt(Scene.Spot.X,Scene.Spot.Y);
    static readonly Step TypeText=new("type","输入",null,default,"测试",0);
    static readonly Step PressEnter=new("key","确认",null,default,"Enter",0);

    static async Task<string> Play(Scene scene,bool guide,params Step[] plan)
    {
        foreach (var step in plan) scene.Plan.Enqueue(step);
        using var mission=new Mission(Fake,scene.Current(),guide) { Say=(_,step)=>scene.Said?.Invoke(step.Value) };
        try
        {
            var result=await new Runner(scene,scene).Run(mission,"test",(_,_)=>{},mission.Cancel.Token);
            return result.Step.Action;
        }
        catch (DiveError e) { return e.Message; }
    }

    // 角落里放着视频：每次截图颜色都不同，约占屏幕 6%。
    static void Video(Graphics g,int frame)
    {
        using var brush=new SolidBrush(Color.FromArgb(frame*90%256,frame*50%256,frame*130%256));
        g.FillRectangle(brush,20,20,300,190);
    }

    // 各情形互不相关，并发跑。每个情形有自己的画面、窗口状态和计划。
    static Task FalseStopChecks()=>Task.WhenAll(
        AnimationChecks(),WindowChecks(),GuideChecks(),StaleTargetChecks(),TakeoverChecks());

    // 期望：任务做完，动作恰好发 sent 次，模型请求恰好 requests 次。
    static async Task Goes(string name,Scene scene,int requests,Step[] plan,int sent=1)
    {
        string end=await Play(scene,false,plan);
        Check(end=="done" && scene.Sent.Count==sent && scene.Asked==requests,
            $"{name}: 结果={end} 发出={scene.Sent.Count} 请求={scene.Asked}");
    }

    // 按钮自己有动画：隔一次截图就多一个橙色圆点。
    static void Pulse(Graphics g,int n)
    {
        if (n%2==0) g.FillEllipse(Brushes.Orange,Scene.Spot.X-15,Scene.Spot.Y-15,30,30);
    }

    // 画面在动，但目标没变。这几种在 0.5.1 上全部停住，一个动作也没发出去：
    // 旧规则比对整个屏幕，约 0.28% 的采样点变了就算目标变了。
    static Task AnimationChecks()=>Task.WhenAll(
        Goes("别处放视频时点击",new Scene { Paint=Video },2,[Center]),
        Goes("别处放视频时打字",new Scene { Paint=Video },2,[TypeText]),
        Goes("别处放视频时按键",new Scene { Paint=Video },2,[PressEnter]),
        // 输入框里的光标闪烁：两像素宽的竖线，不算目标变化。
        Goes("点击光标在闪的输入框",new Scene { Paint=(g,n)=>{
            if (n%2==0) g.FillRectangle(Brushes.White,Scene.Spot.X-4,Scene.Spot.Y-10,2,20); } },2,[Center]),
        // 重看一次后模型仍选同一处，就照点，不再要求像素相同。
        Goes("按钮自己在动",new Scene { Paint=Pulse },3,[Center,ClickAt(Scene.Spot.X+5,Scene.Spot.Y-4)]));

    // 窗口或焦点被应用自己改变，没有用户输入：看新画面重新决定。0.5.1 直接结束任务。
    static async Task WindowChecks()
    {
        // 上一步启动的应用在模型思考时弹出，旧坐标作废。
        var opening=new Scene();
        opening.Thinking=n=>{ if (n==1) opening.Owner=new(9,8,"opened",""); };
        var focus=new Scene();
        focus.Thinking=n=>{ if (n==1) focus.Focus=5; };
        // 第二次截图之后、发送之前的一瞬间才换窗口，0.5.1 会误报成用户操作。
        var late=new Scene();
        late.Sending=n=>{ if (n==1) late.Owner=new(9,8,"opened",""); };
        await Task.WhenAll(
            Goes("应用窗口刚打开",opening,3,[Center,ClickAt(200,300)]),
            Goes("应用自己移动焦点",focus,3,[TypeText,TypeText]),
            // 有的窗口不报告键盘焦点。前台窗口没换就可以发送。
            Goes("窗口不报告焦点",new Scene { Focus=0 },2,[PressEnter]),
            Goes("发送前一刻弹出窗口",late,3,[PressEnter,PressEnter]));
        Check(opening.Sent[0].Target==new Point(200,300) && opening.Histories[1].Contains("NOT sent"),"旧坐标不能点进新窗口");
    }

    // 指路不发送输入。0.5.1 在画面变化时直接结束，现在同样重看。
    static async Task GuideChecks()
    {
        var point=new Step("point","看这里",Scene.Spot,default,"",0);
        var guide=new Scene { Paint=Pulse };
        // 用户跟着指路移动鼠标不算接管。
        var follow=new Scene { Paint=Pulse };
        follow.Thinking=_=>follow.Input++;
        var ends=await Task.WhenAll(Play(guide,true,point,point),Play(follow,true,point,point));
        Check(ends[0]=="point" && guide.Asked==2,"指路目标有动画");
        Check(ends[1]=="point","指路时允许移动鼠标");
    }

    // 目标真的变了，仍然必须拦住。
    static async Task StaleTargetChecks()
    {
        // 目标处换成了别的内容：不点旧位置，按新位置点一次。
        var moved=new Scene();
        moved.Paint=(g,n)=>{ if (n>=2) { g.Clear(Color.White); g.FillRectangle(Brushes.RoyalBlue,140,280,120,40); } };
        // 列表行换了内容，点击处恰好是行内空白：旁边的文字变了也要重看。
        // 用像素字号，文字右端停在落点左侧二十多像素处，不受系统缩放影响。
        using var font=new Font("Microsoft YaHei",16,GraphicsUnit.Pixel);
        var row=new Scene();
        row.Paint=(g,n)=>{ g.Clear(Color.White); g.DrawString(n==1?"会议纪要":"删除全部",font,Brushes.Black,Scene.Spot.X-92,Scene.Spot.Y-10); };
        // “再次选中就照点”只针对画面在动。确认时窗口已经换了，仍要重看，不能点进新窗口。
        var swapped=new Scene { Paint=(g,n)=>{ if (n==1) Pulse(g,2); } };
        swapped.Thinking=n=>{ if (n==2) swapped.Owner=new(9,8,"opened",""); };
        // 前台窗口整个换了页面：先重看再打字，不盲打。
        var page=new Scene();
        page.Paint=(g,n)=>{ if (n==2) g.Clear(Color.Black); if (n>2) g.Clear(Color.Gray); };
        // 目标每次都在新位置：最多重试两次，然后暂停等用户，一次都不点。
        var running=new Scene();
        running.Paint=(g,n)=>g.Clear(n%2==0 ? Color.Red : Color.White);
        var paused=Play(running,false,ClickAt(100,100),ClickAt(300,300),ClickAt(500,500));
        var follows=Play(moved,false,Center,ClickAt(200,300));
        await Task.WhenAll(paused,follows,
            Goes("列表行内容被替换",row,3,[Center,Center]),
            Goes("再次确认时窗口已换",swapped,4,[Center,Center,Center]),
            Goes("打字前页面整个换掉",page,3,[TypeText,TypeText]));
        Check(await follows=="done" && moved.Sent.Single().Target==new Point(200,300),"目标移走后不点旧位置");
        Check(await paused=="paused" && running.Sent.Count==0 && running.Asked==1+Runner.MaxReplans,"一直在跑的目标应暂停");
    }

    // 用户动了输入设备：立即让出，不发送也不重试。
    static async Task TakeoverChecks()
    {
        var user=new Scene();
        user.Thinking=_=>user.Input++;
        // 用户切走窗口：窗口变化和输入同时出现时，以用户接管为准。
        var both=new Scene();
        both.Sending=_=>{ both.Owner=new(9,8,"other",""); both.Input++; };
        var ends=await Task.WhenAll(Play(user,false,Center),Play(both,false,PressEnter));
        Check(ends[0].Contains("让出") && user.Sent.Count==0 && user.Asked==1,"用户接管");
        Check(ends[1].Contains("让出") && both.Sent.Count==0 && both.Asked==1,"用户切换窗口");
    }
}
