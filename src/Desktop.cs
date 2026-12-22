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

    // Only stale pointer proposals are recoverable. A change of owner or
    // keyboard focus must never turn into a request to type in another window.
    public bool IsCurrent(View now, Step step)
    {
        if (Owner != now.Owner || Bounds != now.Bounds)
            throw new DiveError("窗口或位置已变化，请重新观察");
        if (step.Action is "key" or "type" && (Focus == 0 || Focus != now.Focus))
            throw new DiveError("输入焦点已变化，请重新观察");
        bool valid = OwnerBounds == now.OwnerBounds &&
            Stopwatch.GetElapsedTime(ObservedAt) <= TimeSpan.FromSeconds(90) &&
            SameContent(Image, now.Image, step.Target);
        if (!valid && step.Target == null) throw new DiveError("画面已变化，请重新观察");
        return valid;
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

    // Sample the whole window and every pixel near the intended hit. Ignore tiny raster noise.
    internal static bool SameContent(Frame before, Frame after, Point? hit)
    {
        if (before.Width != after.Width || before.Height != after.Height) return false;
        if (before.Png.AsSpan().SequenceEqual(after.Png)) return true;
        using var oldBytes = new MemoryStream(before.Png);
        using var newBytes = new MemoryStream(after.Png);
        using var oldImage = new Bitmap(oldBytes);
        using var newImage = new Bitmap(newBytes);
        bool Diff(int x, int y)
        {
            var a = oldImage.GetPixel(x, y);
            var b = newImage.GetPixel(x, y);
            return Math.Abs(a.R-b.R) + Math.Abs(a.G-b.G) + Math.Abs(a.B-b.B) > 48;
        }
        if (hit is Point p)
        {
            int changes = 0;
            for (int y = Math.Max(0,p.Y-18); y <= Math.Min(p.Y+18,before.Height-1); y++)
                for (int x = Math.Max(0,p.X-18); x <= Math.Min(p.X+18,before.Width-1); x++)
                    if (Diff(x,y) && ++changes > 8) return false;
        }
        int diff = 0, count = 0;
        for (int y = 0; y < before.Height; y += 6)
            for (int x = 0; x < before.Width; x += 6)
            {
                count++;
                if (Diff(x,y)) diff++;
            }
        return diff <= Math.Max(2, count / 350);
    }
}

internal readonly record struct Surface(uint Pid, Rectangle Bounds);

internal readonly record struct Hit(Point Position, nint Handle, Surface? Surface);

internal static class Desktop
{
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


    [DllImport("user32")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] private static extern bool IsIconic(nint hwnd);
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
        if (h == 0 || GetWindowThreadProcessId(h, out uint pid) == 0 || pid == Environment.ProcessId)
            return null;
        return new Target(h, pid, Class(h), "");
    }

    internal static Target Front() => ExternalTarget(GetForegroundWindow())
        ?? throw new DiveError("请切回桌面后重试");

    internal static void ReturnFocus(nint panel,Target? previous)
    {
        // Hand off once on submit. Never reactivate a task window on a later
        // frame after the user has selected a different application.
        if (GetForegroundWindow()!=panel || previous==null) return;
        Bounds(previous);
        if (GetForegroundWindow()==panel) SetForegroundWindow(previous.Handle);
    }

    public static Rectangle Bounds(Target target)
    {
        var h = target.Handle;
        if (!GetWindowRect(h, out var r) || !IsWindowVisible(h) || IsIconic(h) ||
            GetWindowThreadProcessId(h, out uint pid) == 0 || pid != target.Pid || Class(h) != target.WindowClass ||
            (DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0))
            throw new DiveError("前台窗口已变更，请重试");
        var bounds = Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
        return bounds;
    }

    public static bool Foreground(Target window) => GetForegroundWindow() == window.Handle;

    public static Surface? SurfaceAt(nint h)
    {
        if (h==0 || !IsWindowVisible(h) || IsIconic(h) || !GetWindowRect(h,out var r) ||
            GetWindowThreadProcessId(h,out uint pid)==0 || pid==Environment.ProcessId) return null;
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
        var info = new GuiInfo { Bytes = Marshal.SizeOf<GuiInfo>() };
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
    private static readonly object captureLock=new();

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
            bool excluded=OperatingSystem.IsWindowsVersionAtLeast(10,0,19041) &&
                SetWindowDisplayAffinity(panel,ExcludeFromCapture);
            try
            {
                DwmFlush();
                graphics.CopyFromScreen(rect.Location,Point.Empty,rect.Size,CopyPixelOperation.SourceCopy);
                if (!excluded)
                {
                    // Older compositors: cover only the panel in the memory copy.
                    if (!GetWindowRect(panel,out var r)) throw new DiveError("浮窗已关闭");
                    graphics.FillRectangle(Brushes.LightGray,r.L-rect.Left,r.T-rect.Top,r.R-r.L,r.B-r.T);
                }
            }
            finally
            {
                if (excluded) SetWindowDisplayAffinity(panel,0);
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
        var info = new Info { Size=Marshal.SizeOf<Info>() };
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
    // False means the proposal expired before any input. Delivery failures throw.
    bool TrySend(View previous,View fresh,Step step,uint input,CancellationToken token);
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

    public Task<View> Read(Display display,CancellationToken token,Point? inspect=null)
    {
        token.ThrowIfCancellationRequested();
        Hit? probe = inspect is Point p && display.Area.Contains(p)
            ? ThroughPanel(p,()=>Desktop.HitAt(p)) : null;
        return Task.Run(()=>Capture(display,token,probe),token);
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
            throw new DiveError("画面已切换，请重新发送");
        return new View(owner,display.Area,focus,image,Stopwatch.GetTimestamp()) { OwnerBounds=bounds,Surfaces=surfaces,Probe=probe };
    }

    public bool TrySend(View previous,View fresh,Step step,uint input,CancellationToken token)
    {
        bool Send()=>Input.TrySendChecked(previous,fresh,step,input,token);
        return step.Target!=null ? ThroughPanel(previous.Location(step),Send) : Send();
    }
}
