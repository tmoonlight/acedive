using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ACEDive;

internal sealed record Target(nint Handle, uint Pid, string WindowClass, string Title)
{
    public override string ToString() => Title;
}

internal sealed record View(Target Owner, Rectangle Bounds, nint Focus, Frame Image, long ObservedAt)
{
    public Rectangle OwnerBounds { get; init; } = Bounds;
    public IReadOnlyDictionary<nint,Surface> Surfaces { get; init; } = new Dictionary<nint,Surface>();
    public Hit? Probe { get; init; }
    public Point Location(Step step) => Image.Map(step.Target ?? throw new DiveError("缺少操作位置"), Bounds);

    // Everything here is recoverable: nothing has been sent, so the runner may
    // look again and ask the model. It never re-aims or re-types by itself.
    public Drift Compare(View now, Step step)
    {
        if (Bounds != now.Bounds) throw new DiveError("屏幕已切换");
        // An app may open, close or move a window while the model is thinking.
        if (Owner != now.Owner || OwnerBounds != now.OwnerBounds ||
            Clock.Since(ObservedAt) > TimeSpan.FromSeconds(90)) return Drift.Place;
        if (step.Target is Point spot)
            return Picture.SameSpot(Image,now.Image,spot) ? Drift.None : Drift.Picture;
        if (!step.Writes) return Drift.None;
        if (Focus != now.Focus) return Drift.Place;
        return Picture.SameScene(Image,now.Image,Image.Locate(OwnerBounds,Bounds)) ? Drift.None : Drift.Picture;
    }

    // For the timing record: which of the checks above said no.
    internal string Why(View now,Drift drift) => drift switch
    {
        Drift.None => "ok",
        Drift.Picture => "picture",
        _ when Owner!=now.Owner => "window",
        _ when OwnerBounds!=now.OwnerBounds => "moved",
        _ when Focus!=now.Focus => "focus",
        _ => "late"
    };

    // The single verdict before input, shared with the offline scenarios. The
    // caller vetoes user input separately, after the live state was sampled.
    internal static Drift Check(View seen,View fresh,Step step,bool confirmed,Func<Live> sample)
    {
        var drift=seen.Compare(fresh,step);
        if (drift==Drift.Place || (drift==Drift.Picture && !confirmed)) return drift;
        var live=sample();
        bool holds=live.Foreground && live.OwnerBounds==seen.OwnerBounds &&
            (step.Target==null ? live.Focus==fresh.Focus
                               : live.Hit is Hit hit && seen.Matches(hit) && fresh.Matches(hit));
        return holds ? Drift.None : Drift.Place;
    }

    internal bool Matches(Hit live)
    {
        if (live.Handle==0 || live.Surface is not Surface surface ||
            !Bounds.Contains(live.Position) || !surface.Bounds.Contains(live.Position)) return false;
        // A direct sample at this pixel takes precedence over enumeration.
        // Shell popups may be missing from EnumWindows. Never backfill a past
        // observation with information obtained at dispatch.
        if (Probe is Hit seen && seen.Position==live.Position && seen!=live) return false;
        return Surfaces.TryGetValue(live.Handle,out var recorded)
            ? recorded==surface
            : Probe is Hit probe && probe.Handle==live.Handle && probe.Surface==surface;
    }
}

// Place: another window, focus or geometry. Picture: same place, different pixels.
// Only the latter can be settled by the model choosing the same step again.
internal enum Drift { None, Picture, Place }

internal readonly record struct Live(bool Foreground,Rectangle? OwnerBounds,nint Focus,Hit? Hit);

internal readonly record struct Surface(uint Pid, Rectangle Bounds);

internal readonly record struct Hit(Point Position, nint Handle, Surface? Surface);

internal static class Desktop
{
    internal static readonly uint Own=(uint)Process.GetCurrentProcess().Id;
    private delegate bool EnumProc(nint window,nint data);
    [DllImport("user32")] private static extern bool EnumWindows(EnumProc callback,nint data);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int L,T,R,B; }
    [StructLayout(LayoutKind.Sequential)] private struct GuiInfo
    {
        public int Bytes, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Rect CaretRect;
    }
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size, Time; }


    [DllImport("user32")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32")] private static extern int ReleaseDC(nint hwnd,nint dc);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32")] private static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32")] private static extern nint GetLastActivePopup(nint hwnd);
    [DllImport("user32")] private static extern nint GetShellWindow();
    [DllImport("user32")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("dwmapi")] private static extern int DwmFlush();
    [DllImport("user32")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiInfo info);
    [DllImport("user32")] private static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("user32")] internal static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32")] private static extern bool SetWindowDisplayAffinity(nint hwnd,uint affinity);
    [DllImport("user32")] internal static extern bool GetCursorPos(out Point point);
    [DllImport("user32")] internal static extern nint WindowFromPoint(Point point);
    [DllImport("user32")] internal static extern nint GetAncestor(nint hwnd, uint mode);
    [DllImport("user32")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] internal static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32")] internal static extern int SetWindowLongW(nint hwnd, int index, int value);
    [DllImport("user32")] internal static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32", CharSet=CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder text, int max);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);

    private static string Class(nint hwnd)
    {
        var s = new StringBuilder(260);
        GetClassName(hwnd, s, s.Capacity);
        return s.ToString();
    }

    internal static Target? ExternalTarget(nint h)
    {
        if (h == 0 || GetWindowThreadProcessId(h, out uint pid) == 0 || pid == Own)
            return null;
        return new Target(h, pid, Class(h), "");
    }

    internal static Target Front() => ExternalTarget(GetForegroundWindow())
        ?? throw new Unsettled("请切回桌面后重试");

    // Null while Windows is handing the foreground from one window to another.
    internal static (nint,Rectangle)? Stage()
    {
        nint h=GetForegroundWindow();
        return h!=0 && GetWindowRect(h,out var r) ? (h,Rectangle.FromLTRB(r.L,r.T,r.R,r.B)) : null;
    }

    internal static Live Sample(View seen,Step step)
    {
        Rectangle? bounds=null;
        try { bounds=Bounds(seen.Owner); }
        catch (Unsettled) { }
        return new Live(Foreground(seen.Owner),bounds,
            step.Target==null ? Focus(seen.Owner) : 0,
            step.Target==null ? null : HitAt(seen.Location(step)));
    }

    internal static void ReturnFocus(nint panel,Target? previous)
    {
        // Hand off once on submit. Never reactivate a task window on a later
        // frame after the user has selected a different application.
        if (GetForegroundWindow()!=panel) return;
        // What had the focus before is often gone by the time a sentence is typed:
        // the search box, the Alt+Tab list, a window on another virtual desktop.
        nint next=previous!=null && Takes(previous) ? previous.Handle : Underneath();
        if (next!=0 && GetForegroundWindow()==panel) SetForegroundWindow(next);
    }

    private static bool Takes(Target target) => Shown(target.Handle) && IsWindowEnabled(target.Handle) &&
        Same(target) && target.WindowClass is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd");

    // The application the user sees as the current one, or the desktop. A window
    // pinned on top is always first in this order, so it counts only without others.
    private static nint Underneath()
    {
        const int pinned=8, clickThrough=0x20, tool=0x80, taskbar=0x40000, noFocus=0x8000000;
        nint found=0,above=0;
        bool Fits(nint h) => Shown(h) && IsWindowEnabled(h) && ExternalTarget(h)!=null && GetWindowRect(h,out var r) && r.R>r.L && r.B>r.T;
        EnumWindows((h,_)=>{
            int style=GetWindowLongW(h,-20);
            if ((style&(clickThrough|noFocus))!=0 || (style&(tool|taskbar))==tool || !Fits(h)) return true;
            // Its owner and dialogs share one place. Take the one used last.
            nint last=GetLastActivePopup(GetAncestor(h,3));
            if (!Fits(last)) last=h;
            if ((style&pinned)==0) { found=last; return false; }
            if (above==0) above=last;
            return true;
        },0);
        return found!=0 ? found : above!=0 ? above : GetShellWindow();
    }

    // Cloaked windows count as visible although nothing of them is on the screen.
    private static bool Shown(nint h) => IsWindowVisible(h) && !IsIconic(h) &&
        (DwmGetWindowAttribute(h,14,out int cloaked,4)!=0 || cloaked==0);

    private static bool Same(Target target) => GetWindowThreadProcessId(target.Handle,out uint pid)!=0 &&
        pid==target.Pid && Class(target.Handle)==target.WindowClass;

    public static Rectangle Bounds(Target target)
    {
        var h = target.Handle;
        if (!GetWindowRect(h, out var r) || !Shown(h) || !Same(target))
            throw new Unsettled("前台窗口已变更，请重试");
        var bounds = Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
        return bounds;
    }

    internal static Rectangle SurfaceBounds(nint h) =>
        GetWindowRect(h,out var r) ? Rectangle.FromLTRB(r.L,r.T,r.R,r.B) : Rectangle.Empty;

    public static bool Foreground(Target window) => GetForegroundWindow() == window.Handle;

    public static Surface? SurfaceAt(nint h)
    {
        if (h==0 || !IsWindowVisible(h) || IsIconic(h) || !GetWindowRect(h,out var r) ||
            GetWindowThreadProcessId(h,out uint pid)==0 || pid==Own) return null;
        return new Surface(pid,Rectangle.FromLTRB(r.L,r.T,r.R,r.B));
    }

    internal static Hit HitAt(Point point)
    {
        nint root=GetAncestor(WindowFromPoint(point),2);
        return new Hit(point,root,SurfaceAt(root));
    }

    internal static Dictionary<nint,Surface> VisibleSurfaces(Rectangle screen)
    {
        var map = new Dictionary<nint,Surface>();
        EnumWindows((h,_)=>{
            if (SurfaceAt(h) is Surface s && screen.IntersectsWith(s.Bounds))
                map[h]=s;
            return true;
        },0);
        return map;
    }

    public static nint Focus(Target window)
    {
        var info = new GuiInfo { Bytes = Marshal.SizeOf(typeof(GuiInfo)) };
        uint thread = GetWindowThreadProcessId(window.Handle, out _);
        if (thread == 0 || !GetGUIThreadInfo(thread, ref info) || info.Focus == 0 ||
            GetAncestor(info.Focus, 2) != window.Handle) return 0;
        if (Class(info.Focus).Contains("Edit", StringComparison.OrdinalIgnoreCase) &&
            (GetWindowLongW(info.Focus, -16) & 0x20) != 0)
            throw new DiveError("焦点在密码框，请先移开");
        return info.Focus;
    }

    public static uint InputTime()
    {
        var input = new LastInput { Size = 8 };
        if (!GetLastInputInfo(ref input)) throw new DiveError("无法核对输入状态");
        return input.Time;
    }

    private const uint ExcludeFromCapture=0x11;
    // Our own windows that must not show up in a screenshot, besides the panel.
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<nint,bool> Hidden=new();
    private static readonly object captureLock=new();

    [DllImport("gdi32")] private static extern bool StretchBlt(nint target,int x,int y,int width,int height,
        nint source,int fromX,int fromY,int fromWidth,int fromHeight,uint operation);

    // A coarse copy that is only compared with the next one and never sent. The
    // panel animates while it waits, so its area is blanked.
    internal static byte[]? Glance(nint panel)
    {
        const int w=160,h=90;
        if (Stage() is not (_,Rectangle area) || area.Width<=0 || area.Height<=0) return null;
        using var image=new Bitmap(w,h,PixelFormat.Format32bppRgb);
        using (var graphics=Graphics.FromImage(image))
        {
            nint screen=GetDC(0), target=graphics.GetHdc();
            try { StretchBlt(target,0,0,w,h,screen,area.Left,area.Top,area.Width,area.Height,0xcc0020); }
            finally { graphics.ReleaseHdc(target); ReleaseDC(0,screen); }
            foreach (nint own in Hidden.Keys.Append(panel)) if (GetWindowRect(own,out var r))
                graphics.FillRectangle(Brushes.Gray,Rectangle.FromLTRB((r.L-area.Left)*w/area.Width-1,(r.T-area.Top)*h/area.Height-1,
                    (r.R-area.Left)*w/area.Width+2,(r.B-area.Top)*h/area.Height+2));
        }
        var data=image.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
        try
        {
            var pixels=new byte[w*h*4];
            Marshal.Copy(data.Scan0,pixels,0,pixels.Length);
            return pixels;
        }
        finally { image.UnlockBits(data); }
    }

    internal static Frame Snapshot(Rectangle rect,nint panel)
    {
        if (rect.Width < 64 || rect.Height < 48 || (long)rect.Width*rect.Height > 36000000)
            throw new DiveError("屏幕尺寸不可用");
        using var image = new Bitmap(rect.Width,rect.Height,PixelFormat.Format32bppRgb);
        // A cancelled worker may still be copying pixels when the next task
        // starts. Scope the exclusion to that copy, never to model latency.
        using (var graphics = Graphics.FromImage(image))
        lock (captureLock)
        {
            bool able=Os.AtLeast(10,0,19041);
            var excluded=new List<nint>();
            var covered=new List<nint>();
            foreach (nint own in Hidden.Keys.Append(panel))
                (able && SetWindowDisplayAffinity(own,ExcludeFromCapture) ? excluded : covered).Add(own);
            try
            {
                DwmFlush();
                graphics.CopyFromScreen(rect.Location,Point.Empty,rect.Size,CopyPixelOperation.SourceCopy);
                // Older compositors: cover only our windows in the memory copy.
                foreach (nint own in covered)
                {
                    if (GetWindowRect(own,out var r))
                        graphics.FillRectangle(Brushes.LightGray,r.L-rect.Left,r.T-rect.Top,r.R-r.L,r.B-r.T);
                    else if (own==panel) throw new DiveError("浮窗已关闭");
                }
            }
            finally
            {
                foreach (nint own in excluded) SetWindowDisplayAffinity(own,0);
            }
        }
        return Frame.Encode(image);
    }
}

internal readonly record struct Display(nint Monitor,Rectangle Area)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Info
    {
        internal int Size, Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags;
    }
    [DllImport("user32")] private static extern nint MonitorFromPoint(Point point, uint fallback);
    [DllImport("user32")] private static extern bool GetMonitorInfoW(nint h,ref Info info);
    public static Display AtPointer()
    {
        if (!Desktop.GetCursorPos(out var point)) throw new DiveError("无法定位屏幕");
        return Read(MonitorFromPoint(point,0));
    }
    private static Display Read(nint monitor)
    {
        var info = new Info { Size=Marshal.SizeOf(typeof(Info)) };
        if (monitor==0 || !GetMonitorInfoW(monitor,ref info)) throw new DiveError("屏幕不可用");
        return new Display(monitor,Rectangle.FromLTRB(info.Left,info.Top,info.Right,info.Bottom));
    }
    public bool Connected => this == Read(Monitor);
}

internal interface IScreenSession
{
    uint InputTime();
    Display Current();
    bool Connected(Display display);
    Task<View> Read(Display display,CancellationToken token,Point? inspect=null);
    // Wait for windows opened or closed by the last action to stop moving.
    Task Settle(CancellationToken token);
    // Then wait for the page inside to finish drawing, before it is sent to the model.
    Task Still(CancellationToken token);
    // None means delivered. Anything else expired before any input was sent.
    // Confirmed: the model chose this step twice in a row, on two fresh images.
    // User input and delivery failures throw.
    Drift TrySend(View previous,View fresh,Step step,uint input,bool confirmed,CancellationToken token);
    // ACEDive's own pointer: on its way to the next target, and put away.
    void Aim(Point target);
    void Rest();
}

internal sealed class ScreenSession(nint panel) : IScreenSession
{
    public uint InputTime() => Desktop.InputTime();
    public Display Current() => Display.AtPointer();
    public bool Connected(Display display) => display.Connected;
    // The panel may cover a valid target in the underlying image. Pass only
    // that hit test / gesture through it, on the UI thread, never while waiting.
    internal T ThroughPanel<T>(Point p,Func<T> action)
    {
        if (Desktop.GetAncestor(Desktop.WindowFromPoint(p),2)!=panel) return action();
        const int exStyle=-20, transparent=0x20;
        int style=Desktop.GetWindowLongW(panel,exStyle);
        Desktop.SetWindowLongW(panel,exStyle,style|transparent);
        try { return action(); }
        finally { Desktop.SetWindowLongW(panel,exStyle,style); }
    }

    private readonly Calm calm=new();
    public async Task Still(CancellationToken token)
    {
        long start=Clock.Now;
        calm.Begin();
        while (!calm.Add(await Task.Run(()=>Desktop.Glance(panel),token),Clock.Now-start))
            await Task.Delay(60,token);
    }

    // Moving content never settles, so watch the foreground window, not pixels.
    public async Task Settle(CancellationToken token)
    {
        long now=Clock.Now, since=now, end=now+1200;
        var last=Desktop.Stage();
        while (now<end)
        {
            await Task.Delay(45,token);
            now=Clock.Now;
            var stage=Desktop.Stage();
            if (stage==null || stage!=last) { last=stage; since=now; }
            else if (now-since>=120) return;
        }
    }

    public async Task<View> Read(Display display,CancellationToken token,Point? inspect=null)
    {
        long end=Clock.Now+1500;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Hit? probe = inspect is Point p && display.Area.Contains(p)
                ? ThroughPanel(p,()=>Desktop.HitAt(p)) : null;
            try { return await Task.Run(()=>Capture(display,token,probe),token); }
            // A window changed hands during the copy. Nothing was observed yet.
            catch (Unsettled) when (Clock.Now<end) { }
            await Task.Delay(90,token);
        }
    }

    private View Capture(Display display,CancellationToken token,Hit? probe)
    {
        token.ThrowIfCancellationRequested();
        if (!display.Connected) throw new DiveError("屏幕已改变，请重新发送");
        var owner = Desktop.Front();
        var bounds = Desktop.Bounds(owner);
        var focus = Desktop.Focus(owner);
        var surfaces = Desktop.VisibleSurfaces(display.Area);
        var image = Desktop.Snapshot(display.Area,panel);
        token.ThrowIfCancellationRequested();
        if (!display.Connected || !Desktop.Foreground(owner) || Desktop.Bounds(owner)!=bounds || Desktop.Focus(owner)!=focus)
            throw new Unsettled("画面已切换，请重新发送");
        return new View(owner,display.Area,focus,image,Stopwatch.GetTimestamp()) { OwnerBounds=bounds,Surfaces=surfaces,Probe=probe };
    }

    public Drift TrySend(View previous,View fresh,Step step,uint input,bool confirmed,CancellationToken token)
    {
        Drift Send()=>Input.TrySendChecked(previous,fresh,step,input,confirmed,token);
        if (step.Target==null) return Send();
        var place=previous.Location(step);
        var drift=ThroughPanel(place,Send);
        if (drift==Drift.None)
        {
            if (step.Clicks) pointer.Press(place);
            else pointer.Arrive(place);
        }
        return drift;
    }

    private readonly Pointer pointer=new();
    public void Aim(Point target)=>pointer.Glide(target);
    public void Rest()=>pointer.Hide();
}
