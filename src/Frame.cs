using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace ACEDive;

// One screenshot, scaled for the model. Most are only compared locally, so the
// PNG is made when the first one is sent.
internal sealed class Frame
{
    private const int LongestSide = 1440;
    private byte[]? png, pixels;
    public int Width { get; }
    public int Height { get; }

    public Frame(int width,int height,byte[] png)
    {
        Width=width;
        Height=height;
        this.png=png;
    }
    private Frame(Bitmap image)
    {
        Width=image.Width;
        Height=image.Height;
        pixels=Copy(image);
    }

    public byte[] Png => png ??= Compress();
    // BGR, three bytes per pixel, rows without padding. Empty for a frame without an image.
    public byte[] Pixels => pixels ??= Decode();

    public static Frame Encode(Bitmap source)
    {
        double ratio = Math.Min(1, (double)LongestSide / Math.Max(source.Width, source.Height));
        int w = Math.Max(1, (int)Math.Round(source.Width * ratio));
        int h = Math.Max(1, (int)Math.Round(source.Height * ratio));
        using var image = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(image))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(source, new Rectangle(0, 0, w, h));
        }
        return new Frame(image);
    }

    private static byte[] Copy(Bitmap image)
    {
        var data=image.LockBits(new Rectangle(0,0,image.Width,image.Height),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
        try
        {
            int row=image.Width*3;
            var result=new byte[row*image.Height];
            for (int y=0; y<image.Height; y++) Marshal.Copy(data.Scan0+y*data.Stride,result,y*row,row);
            return result;
        }
        finally { image.UnlockBits(data); }
    }

    private byte[] Decode()
    {
        if (png!.Length==0) return [];
        using var stream=new MemoryStream(png);
        using var image=new Bitmap(stream);
        return Copy(image);
    }

    private byte[] Compress()
    {
        using var image=new Bitmap(Width,Height,PixelFormat.Format24bppRgb);
        var data=image.LockBits(new Rectangle(0,0,Width,Height),ImageLockMode.WriteOnly,PixelFormat.Format24bppRgb);
        try { for (int y=0; y<Height; y++) Marshal.Copy(pixels!,y*Width*3,data.Scan0+y*data.Stride,Width*3); }
        finally { image.UnlockBits(data); }
        using var stream=new MemoryStream();
        image.Save(stream,ImageFormat.Png);
        return stream.ToArray();
    }

    public Point Map(Point p, Rectangle window)
    {
        if (p.X < 0 || p.Y < 0 || p.X >= Width || p.Y >= Height)
            throw new DiveError("标注超出窗口");
        return new(window.X + (int)((p.X + 0.5) * window.Width / Width),
                   window.Y + (int)((p.Y + 0.5) * window.Height / Height));
    }

    // Screen area to image pixels, clipped to what was captured.
    public Rectangle Locate(Rectangle area, Rectangle screen)
    {
        area.Intersect(screen);
        return Rectangle.FromLTRB(
            (int)((long)(area.Left-screen.Left)*Width/screen.Width),(int)((long)(area.Top-screen.Top)*Height/screen.Height),
            (int)((long)(area.Right-screen.Left)*Width/screen.Width),(int)((long)(area.Bottom-screen.Top)*Height/screen.Height));
    }
}
