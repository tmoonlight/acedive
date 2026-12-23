using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace ACEDive;

// The assistant's words, written on the desktop. Clicks go through to what is
// below, and screenshots for the model leave it out.
internal sealed class Reply : Window
{
    private readonly System.Drawing.Rectangle screen;
    private readonly System.Drawing.Point? place;
    private readonly TextBlock words;
    private nint shown;
    internal nint Handle => new WindowInteropHelper(this).Handle;
    internal string Words => words.Text;

    // place: screen position of the top left corner.
    internal Reply(string text,System.Drawing.Rectangle screen,System.Drawing.Point? place)
    {
        this.screen=screen;
        this.place=place;
        WindowStyle=WindowStyle.None;
        AllowsTransparency=true;
        Background=Brushes.Transparent;
        ResizeMode=ResizeMode.NoResize;
        ShowActivated=ShowInTaskbar=IsHitTestVisible=Focusable=false;
        Topmost=true;
        Title="ACEDive";
        words=new TextBlock {
            Text=text,TextWrapping=TextWrapping.Wrap,FontFamily=new FontFamily("Segoe UI,Microsoft YaHei UI"),
            FontSize=17,LineHeight=27,Foreground=new SolidColorBrush(Color.FromRgb(24,32,46))
        };
        Content=new Border {
            Margin=new Thickness(18),Padding=new Thickness(20,13,20,15),CornerRadius=new CornerRadius(20),
            Background=Brushes.White,Child=words,
            Effect=new System.Windows.Media.Effects.DropShadowEffect { BlurRadius=20,ShadowDepth=2,Opacity=.2 }
        };
        SizeToContent=SizeToContent.WidthAndHeight;
        Opacity=0;
        SourceInitialized+=(_,_)=>
        {
            Desktop.SetWindowLongW(Handle,-20,Desktop.GetWindowLongW(Handle,-20) | 0x08000000 | 0x80 | 0x20);
            shown=Handle;
            Desktop.Hidden.TryAdd(shown,true);
        };
        Closed+=(_,_)=>Desktop.Hidden.TryRemove(shown,out bool _);
    }

    internal void Display()
    {
        Show();
        // Enter the target screen first. Its scale decides the size.
        Desktop.SetWindowPos(Handle,-1,screen.Left,screen.Top,0,0,0x11);
        double scale=VisualTreeHelper.GetDpi(this).DpiScaleX;
        double width=screen.Width/scale,height=screen.Height/scale;
        MaxWidth=Math.Max(120,Math.Min(620,width-16));
        MaxHeight=Math.Max(80,height-16);
        UpdateLayout();
        int w=(int)Math.Ceiling(ActualWidth*scale),h=(int)Math.Ceiling(ActualHeight*scale);
        // The margin around the text only holds the shadow.
        int margin=(int)(18*scale);
        int x=place is { } p ? p.X-margin : screen.Left+(screen.Width-w)/2;
        int y=place is { } q ? q.Y-margin : screen.Top+screen.Height/5;
        x=Math.Clamp(x,screen.Left,Math.Max(screen.Left,screen.Right-w));
        y=Math.Clamp(y,screen.Top,Math.Max(screen.Top,screen.Bottom-h));
        Desktop.SetWindowPos(Handle,-1,x,y,0,0,0x11);
        Opacity=1;
    }

    // Long enough to read once without hurry.
    internal static int Duration(string text) => Math.Clamp(6000+text.Length*220,8000,90000);
}
