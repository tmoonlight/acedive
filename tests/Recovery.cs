using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Drawing;
using ACEDive;

internal static partial class Tests
{
    static void HitChecks(View original,Step click)
    {
        var monitor=new Rectangle(-1920,-180,1920,1080);
        var view=original with { Bounds=monitor };
        var p=view.Location(click);
        var shell=new Surface(5,monitor);
        var desktop=new Hit(p,22,shell);
        var taskbar=new Hit(new Point(-1440,873),23,new Surface(5,new(-1920,840,1920,60)));
        var popup=new Hit(p,24,new Surface(5,new(p.X-60,p.Y-80,220,120)));
        var visible=new Dictionary<nint,Surface> { [22]=shell, [23]=taskbar.Surface!.Value };
        view=view with { Surfaces=visible };
        Check(view.Matches(desktop) && view.Matches(taskbar),"desktop and taskbar on scaled negative display");
        Check(!view.Matches(popup),"missing initial popup cannot be inferred from live hit");
        var probed=view with { Probe=popup };
        Check(probed.Matches(popup),"direct popup sampled in observation");
        Check(!probed.Matches(desktop),"popup vanished over desktop");
        Check(!probed.Matches(popup with { Handle=0 }),"bad handle");
        Check(!probed.Matches(popup with { Surface=null }),"self or inaccessible window");
        Check(!probed.Matches(popup with { Surface=new Surface(6,popup.Surface!.Value.Bounds) }),"changed process");
        Check(!probed.Matches(popup with { Surface=new Surface(5,new(p.X,p.Y,40,40)) }),"popup moved");
        Check(!view.Matches(taskbar with { Position=p }),"outside taskbar");
        Check(!(view with { Probe=desktop }).Matches(popup),"popup appeared");
        Check(view.Compare(view with { OwnerBounds=new(50,30,80,80) },click)==Drift.Place,"geometry invalidates coordinate");
    }

    // The popup has no EnumWindows entry. Only the extra point probe can
    // observe it. A new model response must choose the actual dispatch point.
    sealed class PopupScenario : Plain, IScreenSession, IBrain
    {
        internal readonly List<Point?> Probes=[];
        internal readonly List<string> History=[];
        internal readonly List<Point> Delivered=[];
        internal bool Unstable, ChangeOwner, Partial;
        internal uint Input;
        internal Action? OnRetry;
        public Display Current()=>new(1,new(-800,0,800,600));
        public uint InputTime()=>Input;
        public bool Connected(Display display)=>display==Current();

        Hit Popup(Point p)=>new(p,Unstable ? 42+Probes.Count : 42,new Surface(5,Current().Area));
        public Task<View> Read(Display display,CancellationToken token,Point? inspect=null)
        {
            token.ThrowIfCancellationRequested();
            Probes.Add(inspect);
            var owner=new Target(ChangeOwner && Probes.Count>=3 ? 9 : 1,3,"fixture","");
            var frame=new Frame(100,100,[]);
            return Task.FromResult(new View(owner,display.Area,4,frame,Stopwatch.GetTimestamp()) {
                Probe=inspect is Point p ? Popup(p) : null
            });
        }
        public Drift TrySend(View before,View fresh,Step step,uint input,bool confirmed,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var hit=Popup(before.Location(step));
            var drift=View.Check(before,fresh,step,confirmed,()=>new(true,before.OwnerBounds,4,hit));
            if (drift!=Drift.None) return drift;
            Delivered.Add(hit.Position);
            if (Partial) throw new DiveError("partial");
            return Drift.None;
        }
        public Task<Step> Next(Model model,string goal,string history,bool guide,Frame frame,CancellationToken token)
        {
            Check(goal=="test" && !guide,"preserve goal");
            History.Add(history);
            return Task.FromResult(Delivered.Count>0
                ? new Step("done","done",null,default,"",0)
                : new Step("click","chosen",new Point(History.Count==1?10:70,60),default,"",0));
        }
        internal Task<(View View,Step Step)> Execute(Mission m)
            => new Runner(this,this).Run(m,"test",
                (phase,_)=>{ if(phase=="relocating") OnRetry?.Invoke(); },m.Cancel.Token);
    }

    static async Task RecoveryChecks()
    {
        var popup=new PopupScenario();
        using (var m=new Mission(Fake,popup.Current(),false))
        {
            m.History.Add("Executed: previous");
            var result=await popup.Execute(m);
            Check(result.Step.Action=="done" && m.Requests==3 && popup.Probes.Count==5,"one replan, one follow-up");
            Check(popup.Probes[0]==null && popup.Probes[1]==new Point(-716,363) &&
                  popup.Probes[2]==popup.Probes[1] && popup.Probes[4]==null,"re-probe lost target only for recovery");
            Check(popup.Delivered.Count==1 && popup.Delivered[0]==new Point(-236,363),"never inject the old coordinate");
            Check(popup.History[1].Contains("previous") && popup.History[1].Contains("NOT sent") &&
                  !popup.History[1].Contains("chosen") && m.History.Count==2,"no false completion in history");
        }
        var moving=new PopupScenario { Unstable=true };
        using (var m=new Mission(Fake,moving.Current(),false))
        {
            var paused=await moving.Execute(m);
            Check(paused.Step.Action=="paused" && m.Requests==1+Runner.MaxReplans &&
                  moving.Delivered.Count==0 && moving.Probes.Count==6 && m.History.Count==0,"bounded pause without clicks");
            moving.Unstable=false;
            var resumed=await moving.Execute(m);
            Check(resumed.Step.Action=="done" && moving.Delivered.Count==1,"resume after stabilization");
        }
        // 重新定位期间前台又换了一次窗口：没有用户输入，也没发出过动作，应按新画面继续。
        var switched=new PopupScenario { ChangeOwner=true };
        using (var m=new Mission(Fake,switched.Current(),false))
        {
            var result=await switched.Execute(m);
            Check(result.Step.Action=="done" && switched.Delivered.Count==1 && switched.Delivered[0]==new Point(-236,363),
                "app window opened while relocating");
        }
        foreach (var variant in new[]{"takeover","cancel","partial","budget"})
        {
            var test=new PopupScenario();
            using var m=new Mission(Fake,test.Current(),false);
            switch (variant)
            {
                case "takeover": test.OnRetry=()=>test.Input++; break;
                case "cancel": test.OnRetry=m.Cancel.Cancel; break;
                case "partial": test.Partial=true; break;
                case "budget": m.Requests=Runner.Budget-1; break;
            }
            try { await test.Execute(m); throw new Exception("unexpected continuation: "+variant); }
            catch (OperationCanceledException) when (variant=="cancel") { Check(m.Cancel.IsCancellationRequested,"cancelled"); }
            catch (DiveError ex) when (variant!="cancel")
            {
                Check(variant switch {
                    "takeover"=>ex.Message.Contains("让出"),
                    "budget"=>m.Requests==Runner.Budget && ex.Message.Contains("上限"),
                    "partial"=>ex.Message=="partial",
                    _=>false
                },"wrong failure: "+variant);
            }
            Check(test.History.Count==(variant=="partial"?2:1) && test.Delivered.Count==(variant=="partial"?1:0) &&
                  m.History.Count==0,"no extra requests or duplicate delivery: "+variant);
        }
    }
}
