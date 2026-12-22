using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using ACEDive;

// Read-only diagnostic. No screen capture, window titles, keyboard or mouse input.
internal static class SurfaceProbe
{
    [DllImport("user32")] private static extern nint GetDesktopWindow();
    [DllImport("user32", CharSet=CharSet.Unicode)] private static extern nint FindWindow(string name,string? title);
    [DllImport("user32", CharSet=CharSet.Unicode)] private static extern int GetClassName(nint h,System.Text.StringBuilder text,int size);

    private static string Kind(nint root)
    {
        var text=new System.Text.StringBuilder(160);
        GetClassName(root,text,text.Capacity);
        return text.ToString() switch {
            "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" => "taskbar",
            "Progman" or "WorkerW" => "shell",
            "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow" => "island",
            "TaskListThumbnailWnd" => "preview",
            "#32768" => "popup",
            _ => root==GetDesktopWindow()?"desktop":root==0?"none":"other"
        };
    }

    public static int Run()
    {
        var screen=Display.AtPointer().Area;
        var first=Task.Run(()=>Desktop.VisibleSurfaces(screen)).GetAwaiter().GetResult();
        var second=Task.Run(()=>Desktop.VisibleSurfaces(screen)).GetAwaiter().GetResult();
        var a=new View(new(0,0,"",""),screen,0,new Frame(1,1,[]),0) { Surfaces=first };
        var b=a with { Surfaces=second };
        var totals=new Dictionary<string,int>();
        void Sample(Point p)
        {
            var sample=Desktop.HitAt(p);
            nint hit=sample.Handle;
            var summary=Kind(hit)+" "+(a.Matches(sample) && b.Matches(sample) ? "matched":
                !first.ContainsKey(hit) ? "missing-original" :
                !second.ContainsKey(hit) ? "missing-fresh" : "changed or outside");
            totals[summary]=totals.GetValueOrDefault(summary)+1;
        }
        for (int x=screen.Left+14;x<screen.Right;x+=73)
            for (int y=screen.Top+9;y<screen.Bottom;y+=71) Sample(new Point(x,y));
        var bar=Desktop.SurfaceAt(FindWindow("Shell_TrayWnd",null));
        if (bar!=null)
        {
            var r=bar.Value.Bounds;
            for(int x=r.Left+6;x<r.Right;x+=19) Sample(new Point(x,r.Top+r.Height/2));
        }
        foreach(var p in totals)Console.WriteLine($"{p.Key}: {p.Value}");
        Console.WriteLine($"Surface count {first.Count}/{second.Count}, desktop enumerated={first.ContainsKey(GetDesktopWindow())}");
        return 0;
    }
}
