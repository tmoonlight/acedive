using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ACEDive;

// 账号登录回归：假账号服务按正式服务的规则换发令牌，用过的续期令牌再来一次就吊销整台设备。
// 不访问网络，不打开浏览器，不读写用户真正的登录。
internal static partial class Tests
{
    sealed class Refusing : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
            => throw new HttpRequestException("测试不允许访问网络");
    }

    sealed class AccountServer : HttpMessageHandler
    {
        internal readonly ConcurrentQueue<string> Log=new();
        internal string Access="",Refresh="",Challenge="",Redirect="",Code="",Answer=Sample;
        internal readonly HashSet<string> Spent=[];
        internal bool Offline,Revoked,RefuseAlways;
        internal int Renewals,Delay,Stalls;
        internal HttpStatusCode ModelStatus=HttpStatusCode.OK;
        private int serial;
        internal string Models="""[{"id":"aurora","vision":false},{"id":"gpt-6-luna"},{"id":"gpt-image-2"},{"id":"grok-4.7","vision":false},{"id":"seer","vision":true}]""";

        private static string Secret(string prefix,int n)=>prefix+Convert.ToBase64String(SHA256.HashData(BitConverter.GetBytes(n))).TrimEnd('=').Replace('+','-').Replace('/','_');
        private static HttpResponseMessage Reply(HttpStatusCode code,string body="")=>new(code) { Content=new StringContent(body) };
        private HttpResponseMessage Issue()
        {
            Access=Secret("acd_",++serial);
            Refresh=Secret("acr_",++serial);
            return Reply(HttpStatusCode.OK,JsonSerializer.Serialize(new { access_token=Access,refresh_token=Refresh,expires_in=1296000 }));
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            string url=request.RequestUri!.AbsoluteUri;
            string bearer=request.Headers.Authorization?.Parameter ?? "";
            Log.Enqueue(url+" "+bearer);
            string text=request.Content==null ? "{}" : await request.Content.ReadAsStringAsync(CancellationToken.None);
            if (Delay>0) await Task.Delay(Delay,CancellationToken.None);
            if (Offline) throw new HttpRequestException("offline");
            using var doc=JsonDocument.Parse(text);
            string Field(string name)=>doc.RootElement.TryGetProperty(name,out var v) ? v.ToString() : "";
            bool stall=false;
            lock (Spent)
            {
                bool valid=!Revoked && !RefuseAlways && bearer!="" && bearer==Access;
                switch (url)
                {
                    case "https://acecode.cc/api/desktop/token" when Field("grant_type")=="authorization_code":
                        string proof=Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(Field("code_verifier"))))
                            .TrimEnd('=').Replace('+','-').Replace('/','_');
                        return Field("code")==Code && proof==Challenge && Field("redirect_uri")==Redirect
                            ? Issue() : Reply(HttpStatusCode.Unauthorized);
                    case "https://acecode.cc/api/desktop/token":
                        if (Spent.Contains(Field("refresh_token"))) Revoked=true;
                        if (Revoked || Field("refresh_token")!=Refresh) return Reply(HttpStatusCode.Unauthorized);
                        Spent.Add(Refresh);
                        Renewals++;
                        return Issue();
                    case "https://acecode.cc/api/desktop/profile":
                        return valid ? Reply(HttpStatusCode.OK,"{\"account\":{\"id\":7,\"username\":\"测试用户\",\"wallet_balance\":1},\"models\":"+
                            Models+",\"images\":{},\"default_model\":\"aurora\"}") : Reply(HttpStatusCode.Unauthorized);
                    case "https://acecode.cc/api/desktop/revoke":
                        return Reply(HttpStatusCode.NoContent);
                    case Account.Endpoint:
                        if (!valid) return Reply(HttpStatusCode.Unauthorized);
                        Check(doc.RootElement.GetProperty("prompt_cache_key").GetString()!.Length==32,"account cache key");
                        Check(doc.RootElement.GetProperty("reasoning").GetProperty("effort").GetString()=="low","explicit effort");
                        if (Stalls>0) { Stalls--; stall=true; break; }
                        return ModelStatus==HttpStatusCode.OK
                            ? Reply(HttpStatusCode.OK,JsonSerializer.Serialize(new { model="gpt-6-luna",status="completed",output=new object[]{
                                // 照正式服务的形状：推理模型的推理项在前，content 是 null。
                                new { type="reasoning",summary=Array.Empty<object>(),content=(object?)null,encrypted_content="x" },
                                new { type="message",role="assistant",status="completed",
                                    content=new[]{new {type="output_text",text=Answer,annotations=Array.Empty<object>()}} } }}))
                            : Reply(ModelStatus,"""{"error":{"message":"账户余额不足，请在用户中心充值后重试。"}}""");
                }
            }
            if (stall) await Task.Delay(-1,token);
            throw new Exception("令牌发往了不该去的地址: "+url);
        }

        // 代替浏览器：核对授权地址，再像正式网页那样跳回本机。
        internal void Browse(string url,string answer="ok")
        {
            var uri=new Uri(url);
            var query=System.Web.HttpUtility.ParseQueryString(uri.Query);
            Check(uri.GetLeftPart(UriPartial.Path)=="https://customers.acecode.cc/customerv2/desktop" &&
                  query["client_id"]=="acecode-desktop" && query["code_challenge_method"]=="S256" &&
                  query["state"]!.Length==43 && query["code_challenge"]!.Length==43,"authorization page");
            Challenge=query["code_challenge"]!;
            Redirect=query["redirect_uri"]!;
            Check(System.Text.RegularExpressions.Regex.IsMatch(Redirect,@"^http://127\.0\.0\.1:\d+/api/desktop/account/callback$"),"exact callback");
            Code="code-"+query["state"]![..8];
            _=Task.Run(async ()=>
            {
                var target=new Uri(Redirect);
                // 浏览器常会多开一条空连接，不能因此卡住真正的回调。
                using var idle=new TcpClient();
                await idle.ConnectAsync(IPAddress.Loopback,target.Port);
                using var http=new HttpClient();
                Check((await http.GetAsync(new Uri(target,"/favicon.ico"))).StatusCode==HttpStatusCode.NotFound,"icon");
                // 别的网页猜不到 state，伪造的回调不能完成登录。
                Check((await http.GetAsync(Redirect+"?state=forged&code=evil")).StatusCode==HttpStatusCode.NotFound,"forged state");
                await http.GetAsync(Redirect+"?state="+query["state"]+(answer=="ok" ? "&code="+Code : "&error=access_denied"));
            });
        }
    }

    sealed class AccountFixture : IDisposable
    {
        internal readonly AccountServer Server=new();
        internal readonly DirectoryInfo Folder=Directory.CreateTempSubdirectory("ACEDive-login-");
        internal DateTimeOffset Now=new(2026,12,23,0,0,0,TimeSpan.Zero);
        internal Account Open()=>new(new HttpClient(Server,false),Folder.FullName,()=>Now);
        internal async Task<Account> SignedIn()
        {
            var account=Open();
            await account.SignIn(url=>Server.Browse(url),Soon());
            return account;
        }
        public void Dispose()=>Folder.Delete(true);
    }

    // 右键菜单：未登录、登录中、已登录三种样子，以及登录后的提示。
    static async Task CheckAccountMenu(Panel panel,string folder)
    {
        using var f=new AccountFixture();
        var previous=Account.Shared;
        static string Name(object item)=>item is System.Windows.Controls.MenuItem { Header: var header }
            ? header as string ?? ((System.Windows.Controls.TextBlock)header).Text : "-";
        async Task<List<string>> Open(string file)
        {
            var menu=panel.ShowSettings();
            await Task.Delay(120);
            var models=(System.Windows.Controls.MenuItem)menu.Items[1]!;
            models.IsSubmenuOpen=true;
            await Task.Delay(250);
            Save(menu,Path.Combine(folder,file+".png"));
            if (models.Items[0] is System.Windows.Media.Visual row &&
                PresentationSource.FromVisual(row)?.RootVisual is System.Windows.FrameworkElement list)
                Save(list,Path.Combine(folder,file+"-models.png"));
            var names=menu.Items.Cast<object>().Select(Name).Concat(models.Items.Cast<object>().Select(Name)).ToList();
            menu.IsOpen=false;
            return names;
        }
        static void Save(System.Windows.FrameworkElement e,string file)
        {
            var image=new System.Windows.Media.Imaging.RenderTargetBitmap((int)(e.ActualWidth*2)+1,(int)(e.ActualHeight*2)+1,192,192,System.Windows.Media.PixelFormats.Pbgra32);
            image.Render(e);
            var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
            using var stream=File.Create(file);
            encoder.Save(stream);
        }
        try
        {
            Account.Shared=f.Open();
            Check((await Open("menu-signed-out")).Contains("登录 ACECode 账号"),"sign-in entry");
            string page="";
            var pending=panel.SignIn(url=>page=url);
            Check(page!="" && panel.Hint.Text=="请在浏览器中确认授权" &&
                  (await Open("menu-signing-in")).Contains("取消登录"),"waiting for the browser");
            f.Server.Browse(page);
            await pending;
            Check(panel.Hint.Text.StartsWith("已登录，使用 "),"signed in: "+panel.Hint.Text);
            var names=await Open("menu-signed-in");
            Check(names.Contains("测试用户") && names.Contains("aurora") && names.Contains("gpt-6-luna") &&
                  !names.Any(n=>n.Contains("(acecode")) && !names.Contains("grok-4.7"),"account models in the menu: "+string.Join(",",names));
            // 等待授权时可以取消，输入框恢复可用。
            var again=panel.SignIn(_=>{});
            ((System.Windows.Controls.MenuItem)panel.ShowSettings().Items[2]!).RaiseEvent(
                new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            await again;
            Check(panel.Hint.Text=="已取消登录" && !panel.Active,"cancel while waiting");
        }
        finally { Account.Shared=previous; }
        panel.Stop();
    }

    static async Task<string> Failing(Task work)
    {
        try { await work; return ""; }
        catch (DiveError e) { return e.Message; }
    }

    // 出错时几秒内失败，不等满十分钟的登录期限。
    static CancellationToken Soon()=>new CancellationTokenSource(TimeSpan.FromSeconds(6)).Token;

    static async Task AccountChecks()
    {
        // 任何一组先失败就立刻报出来，不等其它组。
        var groups=new List<Task> { SignInChecks(),RenewalChecks(),AccountRequestChecks() };
        while (groups.Count>0)
        {
            var done=await Task.WhenAny(groups).WaitAsync(TimeSpan.FromSeconds(20));
            groups.Remove(done);
            await done;
        }
    }

    static async Task SignInChecks()
    {
        using var f=new AccountFixture();
        var account=await f.SignedIn();
        var login=account.Current!;
        // 登录后立刻有用户名和模型。看不了图的 grok、只画图的 gpt-image 不列出来。
        Check(login.User=="测试用户" && login.Preferred=="aurora" &&
              login.VisionModels.SequenceEqual(["aurora","gpt-6-luna","seer"]),"account models");
        // 凭证加密存放，文件里搜不到原文。另开一个进程能直接接着用。
        byte[] stored=File.ReadAllBytes(Path.Combine(f.Folder.FullName,"account.dat"));
        Check(!Encoding.UTF8.GetString(stored).Contains(login.Refresh[4..20]) && f.Open().Current is { } again &&
              again.Refresh==login.Refresh && again.User==login.User && again.Expires==login.Expires,
            "encrypted and shared");
        // 重新登录要吊销旧设备，否则账号里会越积越多。
        string old=login.Refresh;
        await account.SignIn(url=>f.Server.Browse(url),Soon());
        Check(account.Current!.Refresh!=old && f.Server.Log.Count(l=>l.Contains("/revoke"))==1,"retire the previous device");
        // 在网页点取消：原来的登录保留。
        string kept=account.Current.Refresh;
        Check(await Failing(account.SignIn(url=>f.Server.Browse(url,"cancel"),Soon()))=="已取消登录" &&
              account.Current!.Refresh==kept,"cancelled in the browser");
        await account.SignOut();
        Check(account.Current==null && f.Server.Log.Count(l=>l.Contains("/revoke"))==2 &&
              await Failing(account.Token("",default))=="请先登录 ACECode 账号","sign out");
    }

    static async Task RenewalChecks()
    {
        // 令牌没过期就不续期。15 天后两个进程各有几个请求同时要，也只续一次，不触发重放吊销。
        using (var f=new AccountFixture())
        {
            var first=await f.SignedIn();
            var second=f.Open();
            await first.Token("",default);
            Check(f.Server.Renewals==0,"no early renewal");
            f.Now=f.Now.AddDays(15);
            f.Server.Delay=40;
            var tokens=await Task.WhenAll(Enumerable.Range(0,8).Select(i=>(i%2==0?first:second).Token("",default)));
            Check(f.Server.Renewals==1 && !f.Server.Revoked && tokens.All(t=>t==f.Server.Access),"one renewal across processes");
        }
        // 续期途中按停止：请求照样等完并存下新令牌。丢掉它的话，下次会用已作废的令牌，整台设备被吊销。
        using (var f=new AccountFixture())
        {
            var account=await f.SignedIn();
            f.Now=f.Now.AddDays(15);
            f.Server.Delay=150;
            using var stop=new CancellationTokenSource(30);
            try { await account.Token("",stop.Token); throw new Exception("expected cancellation"); }
            catch (OperationCanceledException) { }
            f.Server.Delay=0;
            string next=await account.Token("",default);
            // 等被停止的那次请求也走完，再看有没有把旧令牌发出去第二次。
            await Task.Delay(250);
            Check(next==f.Server.Access && f.Server.Renewals==1 && !f.Server.Revoked,"stop during renewal");
        }
        // 连不上不等于没登录。服务明确拒绝续期才清掉登录。
        using (var f=new AccountFixture())
        {
            var account=await f.SignedIn();
            f.Now=f.Now.AddDays(15);
            f.Server.Offline=true;
            Check((await Failing(account.Token("",default))).Contains("连不上") && account.Current!=null,"offline keeps the login");
            f.Server.Offline=false;
            f.Server.Revoked=true;
            Check((await Failing(account.Token("",default))).Contains("失效") && account.Current==null,"refused renewal signs out");
        }
    }

    static async Task AccountRequestChecks()
    {
        using var f=new AccountFixture();
        var previous=Account.Shared;
        try
        {
            Account.Shared=await f.SignedIn();
            using var http=new HttpClient(f.Server,false);
            var brain=new Vision(http);
            var frame=new Frame(100,100,[1]);
            string name=Profiles.AccountName("gpt-6-luna");
            var profile=Profiles.Resolve(name);
            Check(profile is { Account:true,Key:"",Responses:true,Id:"gpt-6-luna" } && Profiles.Label(name)=="gpt-6-luna" &&
                  Profiles.Names().Contains(name),"account profile");
            Check((await brain.Next(profile,"task","",true,frame,default)).Action=="point" && f.Server.Renewals==0,"account request");
            // 模型接口说令牌失效（例如在别处被换掉）：换新的重发一次，任务不中断。
            string stale=f.Server.Access;
            f.Server.Access="acd_replaced-elsewhere";
            Check((await brain.Next(profile,"task","",true,frame,default)).Action=="point" && f.Server.Renewals==1 && f.Server.Access!=stale,"renew and resend once");
            // 换了新的仍被拒：报错，不反复换。
            f.Server.RefuseAlways=true;
            int before=f.Server.Renewals;
            Check((await Failing(brain.Next(profile,"task","",true,frame,default))).Contains("401") && f.Server.Renewals==before+1,"no renewal loop");
            f.Server.RefuseAlways=false;
            // 服务一直不出声：到点重发一次，用第二次的回答。再不出声就不再重发。
            var hurried=new Vision(http) { Patience=TimeSpan.FromMilliseconds(120) };
            f.Server.Stalls=1;
            before=f.Server.Log.Count;
            Check((await hurried.Next(profile,"task","",true,frame,default)).Action=="point" && f.Server.Log.Count==before+2,"one resend");
            f.Server.Stalls=9;
            before=f.Server.Log.Count;
            using (var stop=new CancellationTokenSource(500))
                try { await hurried.Next(profile,"task","",true,frame,stop.Token); throw new Exception("not cancelled"); }
                catch (OperationCanceledException) { }
            Check(f.Server.Log.Count==before+2,"never more than one resend");
            f.Server.Stalls=0;
            // 余额不足直接显示服务给的原因。
            f.Server.ModelStatus=HttpStatusCode.PaymentRequired;
            Check((await Failing(brain.Next(profile,"task","",true,frame,default))).Contains("余额不足"),"balance message");
            // 普通模型的请求不带账号令牌，也不会去换令牌。
            using var other=new HttpClient(new Transport(true));
            before=f.Server.Renewals;
            await new Vision(other).Next(Fake,"task","",true,frame,default);
            Check(f.Server.Renewals==before,"saved models never touch the account");
            // 没有 Terra 时，登录后自动换到账号的默认模型并记住。已有能用的选择则不动。
            string? data=Environment.GetEnvironmentVariable("ACECODE_PLUGIN_DATA");
            string own=Path.Combine(f.Folder.FullName,"plugins","data","acedive");
            Directory.CreateDirectory(own);
            File.WriteAllText(Path.Combine(f.Folder.FullName,"config.json"),"""{"saved_models":[]}""");
            try
            {
                Environment.SetEnvironmentVariable("ACECODE_PLUGIN_DATA",own);
                var login=Account.Shared.Current!;
                Check(Preferences.Load().Model==Profiles.TerraId,"Terra by default");
                Reject(()=>Profiles.Resolve(Profiles.TerraId));
                Check(!Profiles.Names().Contains(Profiles.TerraId),"do not list a model that cannot run");
                Check(Preferences.UseAccount(login).Model==Profiles.AccountName("aurora") &&
                      Preferences.Load().Model==Profiles.AccountName("aurora"),"usable model after signing in");
                // 账号里有 6.1 Terra 时优先用它。
                var terra=login with { Models=[..login.Models!,new(Profiles.TerraId,true)] };
                (Preferences.Load() with { Model=Profiles.TerraId }).Save();
                Check(Preferences.UseAccount(terra).Model==Profiles.AccountName(Profiles.TerraId),"Terra from the account first");
                // 插件模式第一次打开时还没有自己的选择，默认就是 6.1 Terra。账号里有就直接用，菜单里不重复列出。
                string before2=f.Server.Models;
                f.Server.Models=before2.Replace("[{","[{\"id\":\"gpt-6.1-terra\"},{");
                await Account.Shared.Sync(default);
                Check(Profiles.Resolve(Profiles.TerraId) is { Account:true,Key:"" } fromAccount &&
                      fromAccount.Name==Profiles.AccountName(Profiles.TerraId),"default Terra comes from the account");
                Check(Profiles.Names().Count(n=>Profiles.Label(n)==Profiles.TerraId)==1,"list Terra once");
                // ACECode 里保存了可用的 Terra 时，仍用保存的那条，不动账号余额。
                File.WriteAllText(Path.Combine(f.Folder.FullName,"config.json"),"""
                    {"saved_models":[{"name":"mine","model":"gpt-6.1-terra","provider":"openai","api_protocol":"responses","base_url":"https://desktop.invalid/v1","api_key":"fixture-only"}]}
                    """);
                Check(Profiles.Resolve(Profiles.TerraId) is { Account:false,Key:"fixture-only" },"a saved Terra goes first");
                File.WriteAllText(Path.Combine(f.Folder.FullName,"config.json"),"""{"saved_models":[]}""");
                f.Server.Models=before2;
                await Account.Shared.Sync(default);
                (Preferences.Load() with { Model=name }).Save();
                Check(Preferences.UseAccount(login).Model==name,"keep a working choice");
            }
            finally { Environment.SetEnvironmentVariable("ACECODE_PLUGIN_DATA",data); }
            // 模型从账号里下架后，要求重新选择，不悄悄换成别的。
            Reject(()=>Profiles.Resolve(Profiles.AccountName("gone")));
            await Account.Shared.SignOut();
            Reject(()=>Profiles.Resolve(name));
            Check(!Profiles.Names().Contains(name),"signed out models disappear");
        }
        finally { Account.Shared=previous; }
    }
}
