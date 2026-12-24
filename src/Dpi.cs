using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace ACEDive;

internal static class Dpi
{
    [DllImport("user32")] private static extern nint MonitorFromPoint(System.Drawing.Point point,uint fallback);
    [DllImport("shcore")] private static extern int GetDpiForMonitor(nint monitor,int kind,out uint x,out uint y);
    [DllImport("user32")] private static extern nint GetDC(nint window);
    [DllImport("user32")] private static extern int ReleaseDC(nint window,nint dc);
    [DllImport("gdi32")] private static extern int GetDeviceCaps(nint dc,int index);

    // Physical pixels per WPF unit, as this window is drawn right now. WPF before 4.6.2
    // keeps the scale of the main screen everywhere, and this reports just that.
    internal static double Of(Visual visual)=>
        PresentationSource.FromVisual(visual)?.CompositionTarget is { } target ? target.TransformToDevice.M11 : Main;

    // For windows drawn without WPF.
    internal static double At(System.Drawing.Point p)
    {
        try
        {
            if (GetDpiForMonitor(MonitorFromPoint(p,2),0,out uint dpi,out _)==0) return Num.Clamp((int)dpi,72,480)/96.0;
        }
        // Windows 7 and 8 have one scale for all screens.
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        return Main;
    }

    private static double Main
    {
        get
        {
            nint dc=GetDC(0);
            try { return Num.Clamp(GetDeviceCaps(dc,88),72,480)/96.0; }
            finally { ReleaseDC(0,dc); }
        }
    }
}
