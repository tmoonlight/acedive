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
        Target? retryOwner=null;
        uint input=0;
        void CheckInput()
        {
            token.ThrowIfCancellationRequested();
            if (desktop.InputTime()!=input) throw new DiveError("已让出控制");
        }
        while (m.Requests<Budget)
        {
            token.ThrowIfCancellationRequested();
            if (!desktop.Connected(m.Display)) throw new DiveError("屏幕已切换");
            bool retry=replans>0;
            status(retry?"relocating":"observing",m.Requests);
            await Task.Delay(retry ? 300*replans : m.Requests==0 ? 140 : 280,token);
            if (retry) CheckInput();
            var shot=await desktop.Read(m.Display,token,inspect);
            token.ThrowIfCancellationRequested();
            if (retry)
            {
                CheckInput();
                if (shot.Owner!=retryOwner) throw new DiveError("前台窗口已切换");
            }
            else input=desktop.InputTime();
            status(retry?"relocating":"thinking",++m.Requests);
            string history=string.Join("\n",m.History.TakeLast(8));
            if (retry) history+="\nPrevious pointer action was NOT sent. The target changed.";
            var step=await brain.Next(m.Model,goal,history,m.Guide,shot.Image,token);
            token.ThrowIfCancellationRequested();
            if (!desktop.Connected(m.Display)) throw new DiveError("屏幕已切换");
            if (retry || step.Writes) CheckInput();
            if (step.Writes && m.Guide) throw new DiveError("仅指路模式不执行操作");
            if (step.Writes || step.Target != null)
            {
                Point? location=step.Target!=null ? shot.Location(step) : null;
                var fresh=await desktop.Read(m.Display,token,location);
                token.ThrowIfCancellationRequested();
                if (step.Writes)
                {
                    CheckInput();
                    if (!desktop.TrySend(shot,fresh,step,input,token))
                    {
                        // Only this path guarantees no input was sent. Never catch
                        // delivery errors or repeat a previous gesture.
                        CheckInput();
                        if (replans>=MaxReplans)
                        {
                            if (m.Requests>=Budget) break;
                            return (fresh,new Step("paused","目标仍在变化",null,default,"",0));
                        }
                        replans++;
                        retryOwner=shot.Owner;
                        inspect=location;
                        continue;
                    }
                    replans=0;
                    retryOwner=null;
                    inspect=null;
                    m.History.Add("Executed: "+step.Summary+" ("+step.Label+")");
                    continue;
                }
                if (!shot.IsCurrent(fresh,step)) throw new DiveError("画面已变化，请重新观察");
            }
            return (shot,step);
        }
        throw new DiveError("已到本次操作上限");
    }
}
