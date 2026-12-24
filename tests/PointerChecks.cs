using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ACEDive;

// ACEDive 自己的指针：操作桌面时指出下一步落在哪里。它只负责显示，
// 不能挡住点击、抢焦点，也不能出现在发给模型的截图里。
internal static partial class Tests
{
    [DllImport("user32")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32")] private static extern nint GetWindow(nint h,uint relation);

    // 转给合成画面，另外按先后记下指针和截图、发送的次序。
    sealed class Watched(Scene scene) : Plain, IScreenSession
    {
        internal readonly List<string> Order=[];
        public Display Current()=>scene.Current();
        public uint InputTime()=>scene.InputTime();
        public bool Connected(Display display)=>scene.Connected(display);
        public Task<View> Read(Display display,CancellationToken token,Point? inspect=null)
        {
            Order.Add("看");
            return scene.Read(display,token,inspect);
        }
        public Drift TrySend(View before,View fresh,Step step,uint input,bool confirmed,CancellationToken token)
        {
            Order.Add(step.Action);
            return scene.TrySend(before,fresh,step,input,confirmed,token);
        }
        public override void Aim(Point target)=>Order.Add($"指向{target.X},{target.Y}");
    }

    static async Task PointerChecks()
    {
        // 场景：模型一次给出“右键点消息”和“按回车”。
        // 期望：指针先出发，再做发送前的复核，所以动画不占额外时间；按键没有落点，指针不动。
        var scene=new Scene();
        var watched=new Watched(scene);
        var plan=new Step("right_click","消息",Scene.Spot,default,"",0) { Then=[PressEnter] };
        scene.Plan.Enqueue(plan);
        using (var mission=new Mission(Fake,scene.Current(),false))
            await new Runner(watched,scene).Run(mission,"test",(_,_)=>{},mission.Cancel.Token);
        Check(string.Join(" ",watched.Order)=="看 指向600,400 看 right_click 看 key 看",
            "指针次序: "+string.Join(" ",watched.Order));

        // 场景：仅指路。期望：不出现操作用的指针，标注另有自己的箭头。
        scene=new Scene();
        watched=new Watched(scene);
        scene.Plan.Enqueue(new Step("point","这里",Scene.Spot,default,"",0));
        using (var mission=new Mission(Fake,scene.Current(),true))
            await new Runner(watched,scene).Run(mission,"test",(_,_)=>{},mission.Cancel.Token);
        Check(watched.Order.TrueForAll(o=>o=="看"),"指路时不出现操作指针");

        // 移动的起点和终点必须准确，超时后停在终点，负坐标的副屏同样成立。
        Point a=new(-1900,40), b=new(-300,900);
        Check(Pointer.Between(a,b,0)==a && Pointer.Between(a,b,1)==b && Pointer.Between(a,b,9)==b,"指针移动的端点");
        var middle=Pointer.Between(a,b,.5);
        Check(middle.X>a.X && middle.X<b.X && middle.Y>a.Y && middle.Y<b.Y,"指针移动的中途");

        // 100%、150%、200% 缩放：箭头尖正好在落点上，四角透明。涟漪只在点击时画。
        foreach (double scale in new[] {1.0,1.5,2.0})
        {
            using var idle=Pointer.Draw(scale,-1);
            using var click=Pointer.Draw(scale,.5);
            int tip=(int)Math.Round(20*scale);
            var body=idle.GetPixel(tip+(int)(5*scale),tip+(int)(5*scale));
            Check(body.A==255 && body.B>200 && body.B>body.R+60,"箭头是蓝色: "+scale);
            Check(idle.GetPixel(tip-(int)(6*scale),tip-(int)(6*scale)).A<40,"箭头尖以外透明: "+scale);
            Check(idle.GetPixel(0,0).A==0 && click.GetPixel(0,0).A==0 &&
                click.GetPixel(click.Width-1,0).A==0 && click.GetPixel(0,click.Height-1).A==0,"四角透明: "+scale);
            int rim=(int)Math.Round((20-12)*scale);
            Check(idle.GetPixel(rim,tip).A==0 && click.GetPixel(rim,tip).A>40,"涟漪只在点击时出现: "+scale);
        }
    }

    // 真窗口。owner 是测试自己的窗口，area 是它在屏幕上的一块。
    static async Task CheckPointerWindow(nint owner,Rectangle area)
    {
        static Color At(Point p)
        {
            using var one=new Bitmap(1,1);
            using (var g=Graphics.FromImage(one)) g.CopyFromScreen(p,Point.Empty,new Size(1,1));
            return one.GetPixel(0,0);
        }
        // 先放在别处，借它的句柄当作浮窗来截图，后面再当作弹出的菜单。
        var menu=new System.Windows.Window { Width=120,Height=80,Left=2,Top=2,Topmost=true,ShowActivated=false,ShowInTaskbar=false,
            WindowStyle=System.Windows.WindowStyle.None,ResizeMode=System.Windows.ResizeMode.NoResize };
        menu.Show();
        var later=new System.Windows.Interop.WindowInteropHelper(menu).Handle;
        async Task<Color> Seen(Point p)
        {
            var pixels=(await Task.Run(()=>Desktop.Snapshot(new Rectangle(p,new Size(64,48)),later))).Pixels;
            return Color.FromArgb(pixels[2],pixels[1],pixels[0]);
        }
        using var pointer=new Pointer();
        var spot=new Point(area.Left+area.Width/4,area.Top+area.Height/4);
        var inside=new Point(spot.X+6,spot.Y+6);
        var foreground=Desktop.GetForegroundWindow();
        var under=Desktop.WindowFromPoint(inside);
        var before=At(inside);

        // 期望：指针停在目标处，但点击仍然落到下面的窗口，前台窗口不变。
        pointer.Glide(spot);
        await Task.Delay(Pointer.GlideMs+120);
        Check(pointer.Visible && IsWindowVisible(pointer.Handle) && pointer.Position==spot,"指针到达目标");
        Check(Desktop.WindowFromPoint(inside)==under && under!=pointer.Handle,"点击穿过指针");
        // 测试窗口和指针同属一个线程，上一条在这里总能通过。别的程序的窗口要靠这几个样式才点得到。
        const int passes=0x80000|0x20|0x08000000;
        Check((Desktop.GetWindowLongW(pointer.Handle,-20)&passes)==passes,"点击穿过指针，落到别的程序");
        Check(Desktop.GetForegroundWindow()==foreground,"指针不抢焦点");
        Check(Desktop.SurfaceAt(pointer.Handle)==null,"指针不算桌面上的窗口");
        // 用户看得到，自己录屏也录得到。
        var shown=At(inside);
        Check(shown.B>200 && shown.B>shown.R+60,"屏幕上看得到指针: "+shown);
        // 发给模型的截图里没有它。否则发送前的核对会以为目标变了，反复重看。
        var sent=await Seen(inside);
        Check(sent.ToArgb()==before.ToArgb(),"截图里没有指针: "+sent);
        Check(GetWindowDisplayAffinity(pointer.Handle,out uint affinity) && affinity==0,"截图后指针恢复可录制");

        // 场景：右键之后弹出的菜单也是置顶窗口，而且更晚出现。期望：指针很快回到它上面。
        try
        {
            pointer.Press(spot);
            // 涟漪期间才继续置顶的话，菜单稍晚弹出就会盖住指针，所以等涟漪结束后再盖一次。
            await Task.Delay(Pointer.RingMs+150);
            Desktop.SetWindowPos(later,-1,0,0,0,0,0x13);
            await Task.Delay(300);
            bool above=false;
            for (nint h=GetWindow(later,3); h!=0; h=GetWindow(h,3)) above|=h==pointer.Handle;
            Check(above,"指针在后弹出的菜单上面");
        }
        finally { menu.Close(); }

        pointer.Hide();
        Check(!pointer.Visible && !IsWindowVisible(pointer.Handle) && !Desktop.Hidden.ContainsKey(pointer.Handle),"任务结束后指针消失");
        pointer.Glide(spot);
        Check(pointer.Visible,"下一个任务可以再次出现");
        var handle=pointer.Handle;
        pointer.Dispose();
        pointer.Glide(spot);
        Check(!pointer.Visible && !IsWindowVisible(handle),"关闭后不再出现");
    }
}
