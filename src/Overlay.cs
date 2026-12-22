using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace ACEDive;

internal sealed class Overlay : Window
{
    private readonly Canvas canvas = new() { IsHitTestVisible = false };
    private readonly View view;
    private readonly Step step;
    private readonly System.Drawing.Rectangle? button;
    internal nint Handle => new WindowInteropHelper(this).Handle;

    public Overlay(View view, Step step)
    {
        this.view = view;
        this.step = step;
        if (step.Region.IsEmpty && step.Target is { } target)
            button = MarkerBounds.Find(view.Image,target);
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        IsHitTestVisible = false;
        Focusable = false;
        Content = canvas;
        Width = Height = 1;
        Opacity = 0;
        SourceInitialized += (_, _) =>
        {
            Desktop.SetWindowLongW(Handle,-20,Desktop.GetWindowLongW(Handle,-20) | 0x08000000 | 0x80 | 0x20);
        };
        SizeChanged += (_, _) => Draw();
    }

    public void Display()
    {
        Show();
        var r = view.Bounds;
        if (!Desktop.SetWindowPos(Handle,-1,r.Left,r.Top,r.Width,r.Height,0x10))
            throw new DiveError("无法放置标注");
        UpdateLayout();
        Draw();
        Opacity = 1;
    }

    private void Draw()
    {
        if (ActualWidth < 10 || ActualHeight < 10) return;
        canvas.Children.Clear();
        double sx = ActualWidth/view.Image.Width, sy = ActualHeight/view.Image.Height;
        if (step.Marks.Count > 0)
        {
            foreach (var mark in step.Marks) Paint(mark,sx,sy);
            return;
        }
        if (step.Target is not System.Drawing.Point p) return;
        double x = (p.X+.5)*sx, y = (p.Y+.5)*sy;
        double w = Math.Max(42,step.Region.Width*sx+10), h = Math.Max(42,step.Region.Height*sy+10);
        if (button is { } box)
        {
            x=(box.X + box.Width*.5)*sx;
            y=(box.Y + box.Height*.5)*sy;
            w=box.Width*sx+13;
            h=box.Height*sy+13;
        }
        double radius = Math.Min(w,h)/2;
        var blue = new SolidColorBrush(Color.FromRgb(15,105,243));
        var ink = new SolidColorBrush(Color.FromRgb(10,35,72));
        void Place(UIElement element,double left,double top)
        {
            Canvas.SetLeft(element,left);
            Canvas.SetTop(element,top);
            canvas.Children.Add(element);
        }
        void Ring(Brush stroke,double thickness)
        {
            var shape = new Rectangle {
                Width=w,Height=h,RadiusX=radius,RadiusY=radius,
                Stroke=stroke,StrokeThickness=thickness
            };
            Place(shape,x-w/2,y-h/2);
        }
        Ring(Brushes.White,6);
        Ring(blue,3);
        var pointer = new Path {
            Data=Geometry.Parse("M 1,3 Q 0,-1 4,0 L 31,10 Q 35,12 30,15 L 20,18 Q 18,18 18,21 L 15,30 Q 12,35 10,31 Z"),
            Fill=blue,Stroke=Brushes.White,StrokeThickness=2,StrokeLineJoin=PenLineJoin.Round
        };
        int dx = x+w/2+55<ActualWidth?1:-1;
        int dy = y+h/2+65<ActualHeight?1:-1;
        pointer.RenderTransform = new ScaleTransform(dx,dy);
        var px = x+dx*(w*.5-radius*.25);
        var py = y+dy*(h*.5-radius*.25);
        Place(pointer,px,py);
        pointer.BeginAnimation(Canvas.TopProperty,new DoubleAnimation(py+dy*5,py,TimeSpan.FromMilliseconds(540))
            { AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever, EasingFunction=new SineEase() });
        var tag = new Border {
            Background=ink, CornerRadius=new CornerRadius(18), BorderBrush=Brushes.White,
            BorderThickness=new Thickness(1.4), Padding=new Thickness(12,7,12,8),
            MaxWidth=Math.Max(44,Math.Min(300,ActualWidth-12)),Child=new TextBlock {
                Text=step.Label,FontFamily=new FontFamily("Microsoft YaHei UI"),FontSize=14,
                FontWeight=FontWeights.Medium,Foreground=Brushes.White,TextWrapping=TextWrapping.Wrap
            }};
        tag.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        double tw=tag.DesiredSize.Width,th=tag.DesiredSize.Height;
        double ty=dy==1 ? py+38 : py-38-th;
        Place(tag,Math.Clamp(dx==1?px:px-tw,4,Math.Max(4,ActualWidth-tw-4)),
            Math.Clamp(ty,4,Math.Max(4,ActualHeight-th-4)));
    }

    private void Paint(Mark mark,double sx,double sy)
    {
        var points=mark.Points.Select(p=>new Point((p.X+.5)*sx,(p.Y+.5)*sy)).ToArray();
        var from=points[0];
        var to=points[^1];
        var color=mark.Color switch {
            "black"=>Colors.Black, "green"=>Color.FromRgb(0,157,96), "orange"=>Color.FromRgb(234,114,10),
            "red"=>Color.FromRgb(235,48,63), "purple"=>Color.FromRgb(128,65,219), _=>Color.FromRgb(15,105,243)
        };
        var ink=new SolidColorBrush(color);
        if (mark.Kind=="text")
        {
            var text=new Border {
                Background=Brushes.White,CornerRadius=new CornerRadius(24),Padding=new Thickness(14,7,14,8),
                MaxWidth=Math.Max(10,ActualWidth-16),MaxHeight=Math.Max(10,ActualHeight-16),
                Effect=new System.Windows.Media.Effects.DropShadowEffect {BlurRadius=14,ShadowDepth=1,Opacity=.13},
                Child=new TextBlock { Text=mark.Text,ClipToBounds=true,FontFamily=new FontFamily("Segoe UI,Microsoft YaHei UI"),
                    FontSize=mark.Size,Foreground=ink,TextWrapping=TextWrapping.Wrap }
            };
            text.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            text.CornerRadius=new CornerRadius(Math.Min(24,text.DesiredSize.Height/2));
            Canvas.SetLeft(text,Math.Clamp(from.X,4,Math.Max(4,ActualWidth-text.DesiredSize.Width-4)));
            Canvas.SetTop(text,Math.Clamp(from.Y,4,Math.Max(4,ActualHeight-text.DesiredSize.Height-4)));
            canvas.Children.Add(text);
            return;
        }
        Geometry geometry;
        if (mark.Kind=="ellipse") geometry=new EllipseGeometry(new Rect(from,to));
        else if (mark.Kind=="rect") geometry=new RectangleGeometry(new Rect(from,to),7,7);
        else
        {
            var drawing=new StreamGeometry();
            using (var ctx=drawing.Open())
            {
                ctx.BeginFigure(from,false,false);
                ctx.PolyLineTo(points.Skip(1).ToArray(),true,false);
                if (mark.Kind=="arrow")
                {
                    var d=to-from;
                    var length=Math.Min(15,d.Length*.35);
                    d.Normalize();
                    var side=new Vector(-d.Y,d.X)*length*.55;
                    ctx.BeginFigure(to-d*length+side,false,false);
                    ctx.LineTo(to,true,false);
                    ctx.LineTo(to-d*length-side,true,false);
                }
            }
            geometry=drawing;
        }
        geometry.Freeze();
        foreach (var width in new[] {5.5,3.0})
            canvas.Children.Add(new Path { Data=geometry,Stroke=width>4?Brushes.White:ink,
                StrokeThickness=width,StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,
                StrokeEndLineCap=PenLineCap.Round });
    }
}
