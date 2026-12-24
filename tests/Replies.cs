using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ACEDive;

// AI 的话写在桌面上，小框只留状态。只在测试自己的窗口上显示和截取。
internal static partial class Tests
{
    static async Task ReplyChecks(Panel panel,FakeBrain fake,Window fixture,nint below,string folder)
    {
        static Reply? Shown()=>Application.Current.Windows.OfType<Reply>().SingleOrDefault();
        var old=fixture.Background;
        // 与白色气泡不同的底色，才能看出截图里有没有气泡。
        fixture.Background=System.Windows.Media.Brushes.MidnightBlue;
        nint front=Desktop.GetForegroundWindow();
        await panel.Submit("聊天");
        await Task.Delay(150);
        var bubble=Shown();
        Check(bubble?.Words=="今天是个适合写代码的日子。\n你想从哪里开始？" && panel.State=="done" && fake.Calls==1,"the whole answer is on the desktop");
        Check(panel.Hint.Text=="已完成","the small box only shows a state: "+panel.Hint.Text);
        Save(bubble!,Path.Combine(folder,"reply.png"));
        var area=Desktop.SurfaceBounds(bubble!.Handle);
        var home=Desktop.SurfaceBounds(below);
        Check(home.Contains(area) && Math.Abs(area.Left+area.Width/2-home.Left-home.Width/2)<=2,$"centered on the shared screen: {area} in {home}");
        var middle=new System.Drawing.Point(area.Left+area.Width/2,area.Top+area.Height/2);
        Check(Desktop.GetForegroundWindow()==front && Desktop.WindowFromPoint(middle) is nint hit && hit!=bubble.Handle,"no focus, clicks go through");
        // 发给模型的截图里没有气泡，拿到的是它下面的内容。
        var patch=new Rectangle(middle.X-40,middle.Y-26,80,52);
        nint own=new System.Windows.Interop.WindowInteropHelper(panel).Handle;
        if (screen)
        {
            var pixels=(await Task.Run(()=>Desktop.Snapshot(patch,own))).Pixels;
            bool blue=pixels[2]==25 && pixels[1]==25 && pixels[0]==112;
            Check(blue || Desktop.WindowFromPoint(middle)!=below,$"bubble leaked into capture: {pixels[2]},{pixels[1]},{pixels[0]}");
        }
        Check(GetWindowDisplayAffinity(bubble.Handle,out uint affinity) && affinity==0,"release reply exclusion");

        // 提问放在指定位置，换掉上一条。开始打字回答时问题还在，发出后模型知道前文。
        await panel.Submit("提问");
        await Task.Delay(120);
        var question=Shown();
        Check(question?.Words=="要打开哪一份？" && panel.State=="asking" && panel.Hint.Text=="等你回答","question replaces the answer");
        var at=Desktop.SurfaceBounds(question!.Handle);
        Check(at.Left<area.Left && home.Contains(at),"placed where the model asked: "+at);
        panel.Goal.Text="第二份";
        Check(!panel.Active && Shown()==question,"question stays while answering");
        fake.Calls=1;
        await panel.Submit(panel.Goal.Text);
        Check(fake.History.Contains("要打开哪一份？") && fake.History.Contains("提问"),"the answer keeps its context");
        Check(Shown()?.Words=="完成","a bare label still appears on the desktop");
        panel.Stop();
        Check(Shown()==null,"stopping clears the desktop");
        fixture.Background=old;
        fake.Calls=0;
    }
}
