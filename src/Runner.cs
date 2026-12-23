using System.Diagnostics;
using System.Drawing;

namespace ACEDive;

internal sealed class Mission(Model model, Display display, bool guide) : IDisposable
{
    public Model Model { get; } = model;
    public Display Display { get; } = display;
    public bool Guide { get; } = guide;
    public readonly List<string> History = [];
    public readonly CancellationTokenSource Cancel = new();
    public int Requests;
    // Words for the user while the task goes on.
    public Action<View,Step>? Say;
    public void Dispose()
    {
        Cancel.Cancel();
        Cancel.Dispose();
    }
}

// Only a down and up over the current mark can advance guidance. An unrelated
// click or a held button from before the mark was shown never starts a request.
internal sealed class FollowClick(Rectangle target, bool held)
{
    private bool down=held, armed;
    public bool Update(bool pressed,Point cursor)
    {
        if (pressed==down) return false;
        down=pressed;
        if (pressed)
        {
            armed=target.Contains(cursor);
            return false;
        }
        return armed && target.Contains(cursor);
    }

    public static FollowClick For(View view,Step step)
    {
        var p=view.Location(step);
        int w=Math.Max(40,step.Region.Width*view.Bounds.Width/view.Image.Width);
        int h=Math.Max(40,step.Region.Height*view.Bounds.Height/view.Image.Height);
        return new FollowClick(new Rectangle(p.X-w/2,p.Y-h/2,w,h),Desktop.GetAsyncKeyState(1)<0);
    }
}

internal sealed class Runner(IScreenSession desktop,IBrain brain)
{
    public const int Budget=20;
    internal const int MaxReplans=2;

    public async Task<(View View, Step Step)> Run(Mission m,string goal,
        Action<string,int> status, CancellationToken token)
    {
        int replans=0;
        Point? inspect=null;
        // The last proposal that expired before anything was sent or drawn.
        (Step Step,Target Owner,Drift Drift)? expired=null;
        uint input=0;
        void CheckInput()
        {
            token.ThrowIfCancellationRequested();
            if (desktop.InputTime()!=input) throw new DiveError("已让出控制");
        }
        async Task<View> Look(Point? at)
        {
            var view=await desktop.Read(m.Display,token,at);
            token.ThrowIfCancellationRequested();
            return view;
        }
        while (m.Requests<Budget)
        {
            token.ThrowIfCancellationRequested();
            if (!desktop.Connected(m.Display)) throw new DiveError("屏幕已切换");
            bool retry=replans>0;
            // Directions send nothing, so the user may move freely meanwhile.
            bool acting=expired?.Step.Writes==true;
            status(retry?"relocating":"observing",m.Requests);
            var clock=Stopwatch.StartNew();
            await Task.Delay(retry ? 300*replans : m.Requests==0 ? 140 : 80,token);
            if (m.Requests>0) await Task.WhenAll(desktop.Settle(token),desktop.Still(token));
            if (acting) CheckInput();
            long settled=clock.ElapsedMilliseconds;
            var shot=await Look(inspect);
            if (acting) CheckInput();
            else input=desktop.InputTime();
            long captured=clock.ElapsedMilliseconds;
            status(retry?"relocating":"thinking",++m.Requests);
            string history=string.Join("\n",m.History.TakeLast(16));
            if (retry) history+="\nThe previous action was NOT sent because the screen changed. Decide again from this image.";
            var step=await brain.Next(m.Model,goal,history,m.Guide,shot.Image,token);
            long answered=clock.ElapsedMilliseconds;
            void Log(string end,int sent) => Trace.Write(new {
                request=m.Requests,model=m.Model.Id,settle=settled,capture=captured-settled,ask=answered-captured,
                act=clock.ElapsedMilliseconds-answered,planned=string.Join(",",step.Then.Prepend(step).Select(s=>s.Action)),sent,end,retry
            });
            token.ThrowIfCancellationRequested();
            if (!desktop.Connected(m.Display)) throw new DiveError("屏幕已切换");
            if (acting || step.Writes) CheckInput();
            if (m.Guide && (step.Writes || step.Then.Count>0)) throw new DiveError("仅指路模式不执行操作");
            bool acts=step.Writes || step.Action is "wait" or "say";
            if (!acts && step.Target==null) { Log(step.Action,0); return (shot,step); }

            if (acts)
            {
                // Something that keeps moving, such as a playing video, never looks
                // the same twice. The same choice on a newer image settles it.
                bool confirmed=expired is { Drift: Drift.Picture } old && old.Owner==shot.Owner && step.Repeats(old.Step);
                var (sent,drift,why)=await Act(step,confirmed);
                Log(why,sent);
                if (drift==Drift.None || sent>0)
                {
                    replans=0;
                    expired=null;
                    inspect=null;
                    if (drift!=Drift.None)
                        m.History.Add("The screen changed after that. The remaining planned actions were NOT sent.");
                    continue;
                }
                expired=(step,shot.Owner,drift);
            }
            else
            {
                var fresh=await Look(shot.Location(step));
                var drift=shot.Compare(fresh,step);
                bool confirmed=expired is { Drift: Drift.Picture } old && old.Owner==shot.Owner && step.Repeats(old.Step);
                Log(shot.Why(fresh,drift),0);
                if (drift==Drift.None || (drift==Drift.Picture && confirmed)) return (shot,step);
                expired=(step,shot.Owner,drift);
            }
            if (replans>=MaxReplans)
            {
                if (m.Requests>=Budget) break;
                return (shot,new Step("paused","画面仍在变化",null,default,"",0));
            }
            replans++;
            inspect=step.Target!=null ? shot.Location(step) : null;

            // Runs the actions of one reply. Every one is checked again right before
            // it is sent, and the first that no longer fits ends the reply.
            async Task<(int Sent,Drift Drift,string Why)> Act(Step first,bool confirmed)
            {
                int sent=0;
                foreach (var next in first.Then.Prepend(first))
                {
                    if (sent>0)
                    {
                        // Our own input moves the clock as well. Anything after this is the user.
                        await Task.Delay(40,token);
                        input=desktop.InputTime();
                        await desktop.Settle(token);
                        CheckInput();
                    }
                    if (next.Action=="say")
                    {
                        m.Say?.Invoke(shot,next);
                        m.History.Add("Told the user: "+next.Value);
                        continue;
                    }
                    if (next.Action=="wait")
                    {
                        await Task.Delay(next.Delta,token);
                        CheckInput();
                        m.History.Add("Waited "+next.Delta+" ms");
                        continue;
                    }
                    if (next.Target!=null) desktop.Aim(shot.Location(next));
                    var fresh=await Look(next.Target!=null ? shot.Location(next) : null);
                    CheckInput();
                    // Coordinates belong to the image the model saw. Keys after our own
                    // action go to the window it opened, as the user sent nothing since.
                    var basis=next.Target!=null || sent==0 ? shot : fresh;
                    bool sure=sent==0 ? confirmed : next.Target is Point p && Picture.SameButton(shot.Image,fresh.Image,p) &&
                        Picture.SameScene(shot.Image,fresh.Image,shot.Image.Locate(shot.OwnerBounds,shot.Bounds));
                    var drift=desktop.TrySend(basis,fresh,next,input,sure,token);
                    if (drift!=Drift.None)
                    {
                        // Only this path guarantees that nothing was sent. Never catch
                        // delivery errors or repeat a previous gesture.
                        CheckInput();
                        return (sent,drift,basis.Why(fresh,drift));
                    }
                    sent++;
                    m.History.Add("Executed: "+next.Summary+(next.Label=="" ? "" : " ("+next.Label+")"));
                }
                return (sent,Drift.None,"ok");
            }
        }
        throw new DiveError("已到本次操作上限");
    }
}
