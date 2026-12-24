using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ACEDive;

// 一次回复连做几步：解析、逐步核对、中途停下，以及等画面稳定的判断。不截真实桌面，也不发送输入。
internal static partial class Tests
{
    static Step Parsed(string json,bool guide=false)=>Step.Parse(json,1200,800,guide);

    static void PlanChecks()
    {
        var login=Parsed("""
            {"label":"登录","steps":[{"action":"click","x":600,"y":400},{"action":"type","text":"ann"},
            {"action":"key","key":"Tab"},{"action":"wait","ms":300},{"action":"scroll","x":5,"y":6,"delta":-4}]}
            """);
        Check(login is { Action:"click",Label:"登录",Then.Count:4 } && login.Then[1].Value=="Tab" &&
              login.Then[2].Delta==300 && login.Then[3].Delta==-4,"several steps in one reply");
        // 单步写法和以前一样能用，动作不写说明也行。
        Check(Parsed("""{"action":"click","x":1,"y":2}""") is { Then.Count:0,Label:"" },"single step");
        // 动作做完之前说的“完成”不算数，要看过新画面才算。
        Check(Parsed("""{"steps":[{"action":"click","x":1,"y":2},{"action":"done","text":"好了"}]}""") is { Action:"click",Then.Count:0 },"early done is dropped");
        // 没有动作时，说过的话加上结束就是完整的回答，不必再问一次模型。
        var chat=Parsed("""{"steps":[{"action":"say","text":"第一句"},{"action":"say","text":"第二句"},{"action":"done","label":"聊天"}]}""");
        Check(chat is { Action:"done",Value:"第一句\n第二句",Then.Count:0 },"spoken answer");
        // 只指路时一次只给一处。
        Check(Parsed("""{"label":"看","steps":[{"action":"click","x":1,"y":2},{"action":"click","x":3,"y":4}]}""",true)
              is { Action:"point",Then.Count:0 },"guide shows one place");
        // 回复里的换行保留。位置写错了也不丢掉文字。
        var words=Parsed("""{"action":"done","text":"第一行\r\n第二行","x":30,"y":40}""");
        Check(words.Value=="第一行\n第二行" && words.Place==new Point(30,40) && words.Target==null,"text with a place");
        Check(Parsed("""{"action":"ask","text":"哪一份？","x":9000,"y":40}""").Place==null,"bad place keeps the words");
        Reject(()=>Parsed("""{"steps":[]}"""));
        Reject(()=>Parsed("""{"label":"a","label":"b","steps":[{"action":"key","key":"Tab"}]}"""));
        Reject(()=>Parsed("{\"steps\":["+string.Join(",",Enumerable.Repeat("""{"action":"key","key":"Tab"}""",Step.MaxSteps+1))+"]}"));
        // 一步写错，整条都不执行，不会只做前半截。
        Reject(()=>Parsed("""{"steps":[{"action":"click","x":1,"y":2},{"action":"key","key":"Hyper"}]}"""));

        static string Down(string key)=>string.Join(",",Input.Build(new Step("key","",null,default,key,0),null!)
            .Select(k=>k.Key+((k.KeyFlags&2)!=0?"↑":"↓")+((k.KeyFlags&1)!=0?"e":"")));
        Check(Down("Enter")=="13↓,13↑","plain key");
        Check(Down("Ctrl+Shift+a")=="17↓,16↓,65↓,65↑,16↑,17↑","modifiers cover the key");
        Check(Down("Win")=="91↓e,91↑e" && Down("Alt+Left")=="18↓,37↓e,37↑e,18↑","Win and arrows are extended keys");
        foreach (string bad in new[]{"","A","Ctrl","Ctrl+","+A","Ctrl+Ctrl+A","A+Ctrl","F13","Shell"}) Check(Keys.Read(bad)==null,"not a key: "+bad);
        // 组合键只送达一半时，松开所有还按着的键。
        var batch=Input.Build(new Step("key","",null,default,"Ctrl+Shift+A",0),null!);
        for (int sent=0; sent<=batch.Length; sent++)
        {
            var up=Input.Release(batch,sent);
            Check(up.Length==Math.Min(sent,batch.Length-sent) && up.All(k=>(k.KeyFlags&2)!=0),"nothing stays pressed after "+sent);
        }
        CalmChecks();
        long time=0;
        var talk=new Talk(()=>time);
        foreach (string s in new[]{"一","二","三","四"}) talk.Add(s,"答"+s);
        Check(talk.Recall().Count()==3 && talk.Recall().Last().Contains("答四"),"recent exchanges only");
        time=11*60*1000;
        Check(!talk.Recall().Any(),"old exchanges expire");
    }

    static void CalmChecks()
    {
        static byte[] Page(byte shade,int moving=0)
        {
            var p=new byte[160*90*4];
            for (int i=0; i<p.Length; i++) p[i]=shade;
            for (int i=0; i<moving*4; i++) p[i]=(byte)(255-shade);
            return p;
        }
        // 每 60 毫秒看一次，返回什么时候认为画面稳定了。
        static long Settled(Calm calm,Func<long,byte[]?> look)
        {
            calm.Begin();
            for (long t=0; ; t+=60) if (calm.Add(look(t),t)) return t;
        }
        Check(Settled(new Calm(),_=>Page(200))==120,"still page");
        // 先出空框架，再填内容：不能停在空框架上。
        Check(Settled(new Calm(),t=>Page(t<60?(byte)10:t<330?(byte)100:(byte)200)) is >=600 and <=720,"skeleton first");
        // 转圈的小图标不算在变。
        Check(Settled(new Calm(),t=>Page(200,t/60%2==0?40:0))==120,"spinner");
        // 一直在放视频：第一次等到上限，之后不再每步都等满。
        var video=new Calm();
        Func<long,byte[]?> playing=t=>Page((byte)(t/60*70%256));
        Check(Settled(video,playing)==Calm.Patience && Settled(video,playing)<=240,"endless motion");
        Check(Settled(video,_=>Page(9))==120 && Settled(video,playing)==Calm.Patience,"patience returns once the motion ends");
    }

    static Step Several(params Step[] steps)=>steps[0] with { Then=steps.Skip(1).ToArray() };

    static async Task BatchChecks()
    {
        // 填表：点输入框、打字、回车，一次请求做完，再看一次画面确认。
        await Goes("一次做三步",new Scene(),2,[Several(Center,TypeText,PressEnter)],3);
        // 自己的点击打开了新窗口，后面的文字和按键跟着进新窗口。
        var opens=new Scene();
        opens.OnSent=s=>{ if (s.Clicks) opens.Owner=new(9,8,"dialog",""); };
        await Goes("自己打开的窗口里继续打字",opens,2,[Several(Center,TypeText,PressEnter)],3);
        // 但后面的点击坐标是按旧画面定的，不能点进新窗口：剩下的不做，重新看。
        var covered=new Scene();
        covered.OnSent=s=>{ if (s.Clicks) covered.Owner=new(9,8,"dialog",""); };
        await Goes("新窗口挡住后面的点击",covered,2,[Several(Center,ClickAt(300,300),PressEnter)],1);
        Check(covered.Histories[1].Contains("NOT sent") && covered.Histories[1].Contains("点击 (600,400)") &&
              !covered.Histories[1].Contains("(300,300)"),"模型要知道做了哪些、没做哪些");
        // 填完字后按钮从灰变蓝：同一个按钮，照点。
        var enabled=new Scene();
        enabled.Paint=(g,_)=>{ using var b=new SolidBrush(enabled.Sent.Count<1 ? Color.Gainsboro : Color.RoyalBlue); g.FillRectangle(b,Scene.Spot.X-60,Scene.Spot.Y-20,120,40); };
        await Goes("按钮由灰变蓝",enabled,2,[Several(TypeText,Center)],2);
        // 同一位置的按钮不见了：不点。
        var gone=new Scene();
        gone.Paint=(g,_)=>{ if (gone.Sent.Count>=1) g.Clear(Color.White); };
        await Goes("按钮消失后不点空白",gone,2,[Several(TypeText,Center)],1);
        // 模型思考时按钮自己换了颜色，中间没有我们的动作：不放行，按原规则重看。
        var recolored=new Scene();
        recolored.Paint=(g,n)=>{ using var b=new SolidBrush(n<2 ? Color.Gainsboro : Color.RoyalBlue); g.FillRectangle(b,Scene.Spot.X-60,Scene.Spot.Y-20,120,40); };
        await Goes("第一步仍按像素核对",recolored,3,[Center,Center]);
        // 做到一半用户动了：立刻停，后面的不发。
        var user=new Scene();
        user.OnSent=_=>user.Input++;
        user.Reading=n=>{ if (n==3) user.Input++; };
        Check((await Play(user,false,Several(Center,TypeText,PressEnter))).Contains("让出") && user.Sent.Count==1,"中途接管");
        // 中途说的话交给界面，不占用动作，也不结束任务。
        var talks=new Scene();
        var said=new List<string>();
        talks.Said=said.Add;
        await Goes("边做边说",talks,2,[Several(Parsed("""{"action":"say","text":"开始填写"}"""),Center,PressEnter)],2);
        Check(said.SequenceEqual(["开始填写"]) && talks.Histories[1].Contains("开始填写"),"spoken once and remembered");
        await StallChecks();
    }

    // 第一次一直没有回音：到点后重发一次，用第二次的回答。
    sealed class Silent(int stalls) : HttpMessageHandler
    {
        internal int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if (++Calls<=stalls) await Task.Delay(-1,token);
            return new(HttpStatusCode.OK) { Content=new StringContent(JsonSerializer.Serialize(new { output_text=Sample })) };
        }
    }

    static async Task StallChecks()
    {
        var frame=new Frame(100,100,[1]);
        var direct=new Silent(1);
        using var stop=new CancellationTokenSource(400);
        // 自己配置的模型可能本来就慢，不替用户重发。
        try { await new Vision(new HttpClient(direct)) { Patience=TimeSpan.FromMilliseconds(50) }.Next(Fake,"t","",true,frame,stop.Token); throw new Exception("not cancelled"); }
        catch (OperationCanceledException) { }
        Check(direct.Calls==1,"saved models are asked once");
    }
}
