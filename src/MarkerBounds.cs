using System.Drawing;

namespace ACEDive;

// Expand visual markers to a flat button's perimeter. This must never change the
// reviewed input coordinate. Ambiguous areas keep a small point marker.
internal static class MarkerBounds
{
    public static Rectangle? Find(Frame image, Point at)
    {
        var data = image.Pixels;
        if (data.Length == 0) return null;
        Color At(int x,int y)
        {
            int i=(y*image.Width+x)*3;
            return Color.FromArgb(data[i+2],data[i+1],data[i]);
        }
        int left = Math.Max(0,at.X-180), right = Math.Min(image.Width-1,at.X+180);
        int top = Math.Max(0,at.Y-72), bottom = Math.Min(image.Height-1,at.Y+72);
        var palette = new Dictionary<int,int>();
        int samples = 0;
        for (int j=Math.Max(top,at.Y-13); j<=Math.Min(bottom,at.Y+13); j+=2)
            for (int i=Math.Max(left,at.X-16); i<=Math.Min(right,at.X+16); i+=2)
            {
                int color=At(i,j).ToArgb();
                palette[color]=palette.GetValueOrDefault(color)+1;
                samples++;
            }
        if (samples == 0) return null;
        var mode=palette.OrderByDescending(x=>x.Value).First();
        if (mode.Value < samples*.40) return null;
        var fill = Color.FromArgb(mode.Key);
        bool Matches(int x,int y)
        {
            var v=At(x,y);
            return Math.Abs(fill.R-v.R)+Math.Abs(fill.G-v.G)+Math.Abs(fill.B-v.B) < 24;
        }
        var queue=new Queue<Point>();
        var seen=new bool[right-left+1,bottom-top+1];
        for (int d=0; d<=14 && queue.Count==0; d++)
            for(int x=Math.Max(left,at.X-d); x<=Math.Min(right,at.X+d); x++)
                if (Matches(x,at.Y)) { queue.Enqueue(new(x,at.Y)); break; }
        int x0=at.X,y0=at.Y,x1=x0,y1=y0,count=0;
        while (queue.TryDequeue(out var p))
        {
            if (seen[p.X-left,p.Y-top]) continue;
            seen[p.X-left,p.Y-top]=true;
            if (!Matches(p.X,p.Y)) continue;
            if (p.X==left || p.Y==top || p.X==right || p.Y==bottom) return null;
            x0=Math.Min(x0,p.X); x1=Math.Max(x1,p.X);
            y0=Math.Min(y0,p.Y); y1=Math.Max(y1,p.Y);
            count++;
            queue.Enqueue(new(p.X+1,p.Y));
            queue.Enqueue(new(p.X-1,p.Y));
            queue.Enqueue(new(p.X,p.Y-1));
            queue.Enqueue(new(p.X,p.Y+1));
        }
        var box=Rectangle.FromLTRB(x0,y0,x1+1,y1+1);
        if (box.Width < 28 || box.Height < 16 || box.Width > 320 || box.Height > 120 ||
            count < box.Width*box.Height*.62 || !box.Contains(at)) return null;
        return box;
    }
}
