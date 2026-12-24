using System.Drawing;
using System.Runtime.InteropServices;

namespace ACEDive;

// Judge only the part of the screen an action depends on. A video, a clock or
// another window must not invalidate a click somewhere else.
internal static class Picture
{
    private const int Reach=18, Row=72;

    // The spot itself is strict. The wider strip catches a list row that was
    // replaced while the exact pixel stayed blank.
    internal static bool SameSpot(Frame before,Frame after,Point spot)
    {
        if (Same(before,after) is bool known) return known;
        var area=Rectangle.FromLTRB(Math.Max(0,spot.X-Row),Math.Max(0,spot.Y-Reach),
            Math.Min(spot.X+Row,before.Width-1)+1,Math.Min(spot.Y+Reach,before.Height-1)+1);
        int near=0,row=0,left=int.MaxValue,right=0;
        for (int y=area.Top; y<area.Bottom; y++)
            for (int x=area.Left; x<area.Right; x++)
            {
                if (!Differs(before,after,x,y)) continue;
                row++;
                if (Math.Abs(x-spot.X)>Reach) continue;
                near++;
                left=Math.Min(left,x);
                right=Math.Max(right,x);
            }
        // A text caret is a line up to three pixels wide. It blinks forever.
        bool caret=near>0 && right-left<3;
        return (near<=8 || caret) && row<=Math.Max(8,area.Width*area.Height/25);
    }

    // The same flat button in both, whatever its color or text. A form often enables
    // its button once the fields are filled. Text at this size is too small to tell
    // apart by pixels, so this only serves steps planned after our own input.
    internal static bool SameButton(Frame before,Frame after,Point spot) =>
        MarkerBounds.Find(before,spot) is Rectangle a && MarkerBounds.Find(after,spot) is Rectangle b &&
        Math.Abs(a.Left-b.Left)<=2 && Math.Abs(a.Top-b.Top)<=2 && Math.Abs(a.Right-b.Right)<=2 && Math.Abs(a.Bottom-b.Bottom)<=2;

    // Keys go to the focused control, whose position is unknown. Look again only
    // when the front window became a different scene, such as a new page or dialog.
    internal static bool SameScene(Frame before,Frame after,Rectangle window)
    {
        if (Same(before,after) is bool known) return known;
        int changed=0,total=0;
        for (int y=window.Top; y<window.Bottom; y+=6)
            for (int x=window.Left; x<window.Right; x+=6)
            {
                total++;
                if (Differs(before,after,x,y)) changed++;
            }
        return changed*3<=total;
    }

    [DllImport("msvcrt",CallingConvention=CallingConvention.Cdecl)] private static extern int memcmp(byte[] a,byte[] b,nuint count);
    private static bool? Same(Frame before,Frame after)
    {
        if (ReferenceEquals(before,after)) return true;
        if (before.Width!=after.Width || before.Height!=after.Height) return false;
        byte[] a=before.Pixels,b=after.Pixels;
        return a.Length==b.Length && memcmp(a,b,(nuint)a.Length)==0 ? true : null;
    }

    // Ignore tiny raster noise.
    private static bool Differs(Frame before,Frame after,int x,int y)
    {
        int i=(y*before.Width+x)*3;
        byte[] a=before.Pixels,b=after.Pixels;
        return Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>48;
    }
}
