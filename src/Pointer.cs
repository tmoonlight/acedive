using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace ACEDive;

// The pointer ACEDive works with. It shows where the next action goes and never
// touches input: clicks pass through it, it takes no focus, and the system cursor
// keeps the look and visibility the user chose. Belongs to the UI thread.
internal sealed class Pointer : IDisposable
{
    internal const int GlideMs=140, RingMs=280;
    // Logical pixels. The tip is far enough from the edge for the whole ring.
    private const int Side=68, Tip=20;

    [StructLayout(LayoutKind.Sequential)] private struct Blend { public byte Op, Flags, Alpha, Format; }
    [DllImport("user32",CharSet=CharSet.Unicode,SetLastError=true)] private static extern nint CreateWindowExW(int exStyle,string name,
        string title,uint style,int x,int y,int width,int height,nint parent,nint menu,nint instance,nint data);
    [DllImport("user32")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32")] private static extern bool ShowWindow(nint hwnd,int mode);
    [DllImport("user32")] private static extern bool SetWindowDisplayAffinity(nint hwnd,uint affinity);
    [DllImport("user32")] private static extern bool UpdateLayeredWindow(nint hwnd,nint screen,ref Point at,ref Size size,
        nint source,ref Point from,uint key,ref Blend blend,uint flags);
    [DllImport("user32")] private static extern nint MonitorFromPoint(Point point,uint fallback);
    [DllImport("shcore")] private static extern int GetDpiForMonitor(nint monitor,int kind,out uint x,out uint y);
    [DllImport("gdi32")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] private static extern nint SelectObject(nint dc,nint item);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint item);

    private readonly DispatcherTimer timer=new(DispatcherPriority.Render) { Interval=TimeSpan.FromMilliseconds(15) };
    private nint window;
    private bool unavailable;
    private Point from,to,now;
    private long moved,pressed=-RingMs,raised;
    private double scale=1;
    private (double Scale,double Ring)? drawn;

    internal bool Visible { get; private set; }
    internal Point Position => now;
    internal nint Handle => window;

    internal Pointer() => timer.Tick+=(_,_)=>Paint();

    // Starts moving and returns at once. The action never waits for the picture.
    internal void Glide(Point target)
    {
        if (!Open()) return;
        // The first time it sets out from the user's own cursor.
        from=Visible ? now : Desktop.GetCursorPos(out var cursor) ? cursor : target;
        to=target;
        scale=ScaleAt(target);
        moved=Environment.TickCount64;
        // The model must see what is under the pointer.
        Desktop.Hidden[window]=true;
        Visible=true;
        timer.Start();
        Paint();
    }

    // The click just went out, so the pointer has to be there now.
    internal void Press(Point target)
    {
        if (!Visible) Glide(target);
        if (!Visible) return;
        from=to=target;
        pressed=Environment.TickCount64;
        Paint();
    }

    internal void Hide()
    {
        timer.Stop();
        if (Visible) ShowWindow(window,0);
        Desktop.Hidden.TryRemove(window,out _);
        Visible=false;
        pressed=-RingMs;
    }

    public void Dispose()
    {
        Hide();
        if (window!=0) DestroyWindow(window);
        window=0;
        unavailable=true;
    }

    private bool Open()
    {
        if (window!=0) return true;
        if (unavailable) return false;
        // Layered, transparent to input, never activated, not in the task bar, on top.
        window=CreateWindowExW(0x80000|0x20|0x08000000|0x80|8,"Static","ACEDive pointer",0x80000000,0,0,1,1,0,0,0,0);
        // Where Windows cannot leave a window out of a screenshot, the pointer would
        // cover the very target that is checked before each click. Better none.
        if (window!=0 && OperatingSystem.IsWindowsVersionAtLeast(10,0,19041) &&
            SetWindowDisplayAffinity(window,0x11) && SetWindowDisplayAffinity(window,0)) return true;
        Dispose();
        return false;
    }

    private static double ScaleAt(Point p) =>
        GetDpiForMonitor(MonitorFromPoint(p,2),0,out uint dpi,out _)==0 ? Math.Clamp(dpi,72,480)/96.0 : 1;

    internal static Point Between(Point a,Point b,double progress)
    {
        double eased=1-Math.Pow(1-Math.Clamp(progress,0,1),3);
        return new(a.X+(int)Math.Round((b.X-a.X)*eased),a.Y+(int)Math.Round((b.Y-a.Y)*eased));
    }

    private void Paint()
    {
        if (!Visible || window==0) return;
        long time=Environment.TickCount64;
        var place=Between(from,to,(time-moved)/(double)GlideMs);
        double ring=(time-pressed)/(double)RingMs;
        if (ring>=1) ring=-1;
        bool redraw=drawn!=(scale,ring);
        if (redraw || place!=now) Present(place,redraw ? ring : null);
        now=place;
        // A menu opened by the last click is on top as well, and comes later.
        if (time-raised>=120)
        {
            raised=time;
            Desktop.SetWindowPos(window,-1,0,0,0,0,0x53);
        }
    }

    private void Present(Point place,double? ring)
    {
        int tip=(int)Math.Round(Tip*scale);
        var corner=new Point(place.X-tip,place.Y-tip);
        // Only the picture changes less often than the place.
        if (ring is not double progress)
        {
            Desktop.SetWindowPos(window,-1,corner.X,corner.Y,0,0,0x11);
            return;
        }
        using var image=Draw(scale,progress);
        nint dc=CreateCompatibleDC(0), bitmap=image.GetHbitmap(Color.FromArgb(0)), old=SelectObject(dc,bitmap);
        try
        {
            var size=image.Size;
            var origin=Point.Empty;
            var blend=new Blend { Alpha=255,Format=1 };
            if (UpdateLayeredWindow(window,0,ref corner,ref size,dc,ref origin,0,ref blend,2)) drawn=(scale,progress);
        }
        finally
        {
            SelectObject(dc,old);
            DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }

    // The arrow of the ACEDive icon, in the 512 unit space of art/ACEDive.svg.
    private static readonly PointF Nose=new(130,129);
    private static GraphicsPath Mark()
    {
        var path=new GraphicsPath();
        path.AddBezier(123,167,113,136,137,112,168,123);
        path.AddLine(168,123,390,208);
        path.AddBezier(390,208,420,219,418,257,387,266);
        path.AddLine(387,266,306,289);
        path.AddBezier(306,289,297,292,291,298,288,307);
        path.AddLine(288,307,265,387);
        path.AddBezier(265,387,256,418,218,419,207,390);
        path.CloseFigure();
        return path;
    }

    // ring: 0 to 1 while a click spreads, negative without one.
    internal static Bitmap Draw(double scale,double ring)
    {
        int side=(int)Math.Ceiling(Side*scale);
        var image=new Bitmap(side,side,PixelFormat.Format32bppPArgb);
        using var g=Graphics.FromImage(image);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.PixelOffsetMode=PixelOffsetMode.HighQuality;
        g.ScaleTransform((float)scale,(float)scale);
        if (ring>=0)
        {
            float r=(float)(6+12*ring);
            int alpha=(int)(230*(1-ring));
            using var halo=new Pen(Color.FromArgb(alpha,Color.White),4.5f);
            using var line=new Pen(Color.FromArgb(alpha,15,105,243),2.5f);
            g.DrawEllipse(halo,Tip-r,Tip-r,2*r,2*r);
            g.DrawEllipse(line,Tip-r,Tip-r,2*r,2*r);
        }
        void Arrow(float x,float y,float size,Action<GraphicsPath> paint)
        {
            using var path=Mark();
            using var fit=new Matrix();
            fit.Translate(x,y);
            fit.Scale(size/295,size/295);
            fit.Translate(-Nose.X,-Nose.Y);
            path.Transform(fit);
            paint(path);
        }
        for (int i=3; i>0; i--)
        {
            using var shade=new Pen(Color.FromArgb(22,3,20,52),2+2*i) { LineJoin=LineJoin.Round };
            Arrow(Tip,Tip+1,29,p=>g.DrawPath(shade,p));
        }
        Arrow(Tip,Tip,29,p=>{
            using var edge=new Pen(Color.White,4) { LineJoin=LineJoin.Round };
            using var fill=new LinearGradientBrush(new PointF(Tip-2,Tip-2),new PointF(Tip+25,Tip+29),
                Color.FromArgb(24,150,240),Color.FromArgb(29,78,216));
            g.DrawPath(edge,p);
            g.FillPath(fill,p);
        });
        Badge(g,Tip+22,Tip+22,Arrow);
        return image;
    }

    private static void Badge(Graphics g,float x,float y,Action<float,float,float,Action<GraphicsPath>> arrow)
    {
        const float side=19, corner=9;
        GraphicsPath Tile(float grow)
        {
            var p=new GraphicsPath();
            float l=x-grow,t=y-grow,r=x+side+grow-corner,b=y+side+grow-corner;
            p.AddArc(l,t,corner,corner,180,90);
            p.AddArc(r,t,corner,corner,270,90);
            p.AddArc(r,b,corner,corner,0,90);
            p.AddArc(l,b,corner,corner,90,90);
            p.CloseFigure();
            return p;
        }
        using var rim=Tile(1.5f);
        using var tile=Tile(0);
        using var sky=new LinearGradientBrush(new PointF(x-1,y-1),new PointF(x+side+1,y+side+1),
            Color.FromArgb(56,213,247),Color.FromArgb(8,42,82));
        sky.InterpolationColors=new ColorBlend {
            Colors=[Color.FromArgb(56,213,247),Color.FromArgb(22,135,218),Color.FromArgb(37,99,235),Color.FromArgb(8,42,82)],
            Positions=[0,.38f,.70f,1]
        };
        g.FillPath(Brushes.White,rim);
        g.FillPath(sky,tile);
        arrow(x+4.8f,y+4.8f,11.5f,p=>g.FillPath(Brushes.White,p));
    }
}
