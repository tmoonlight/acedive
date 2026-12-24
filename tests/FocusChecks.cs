using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using ACEDive;

internal static partial class Tests
{
    [DllImport("dwmapi")] private static extern int DwmSetWindowAttribute(nint h,int attribute,ref int value,int size);

    // 另一个程序的窗口。浮窗只认别的进程的窗口，所以要真开一个进程。每行一条命令，做完回一行。
    static int ChildWindows(StreamWriter output)
    {
        var open=new Dictionary<string,Window>();
        nint Handle(string name)=>new WindowInteropHelper(open[name]).Handle;
        string Do(string[] words)
        {
            string name=words[1];
            switch (words[0])
            {
                case "open":
                    // 高低错开，方便肉眼看是哪一个。
                    open[name]=new Window { Title="ACEDive test "+name,Width=360,Height=220,Left=60+open.Count*46,Top=120+open.Count*46,
                        WindowStartupLocation=WindowStartupLocation.Manual,Content=new System.Windows.Controls.TextBox(),
                        ShowInTaskbar=name=="under",Topmost=words.Contains("pinned"),ShowActivated=!words.Contains("quiet") };
                    if (words.Contains("tool")) open[name].WindowStyle=WindowStyle.ToolWindow;
                    if (words.Length>3 && words[2]=="over") { open[name].Owner=open[words[3]]; EnableWindow(Handle(words[3]),false); }
                    open[name].Show();
                    if (!words.Contains("quiet")) open[name].Activate();
                    break;
                case "front": open[name].Activate(); break;
                case "yield": AllowSetForegroundWindow(-1); return "0";
                case "close": open[name].Close(); return "0";
                case "minimize": open[name].WindowState=WindowState.Minimized; break;
                case "hide": open[name].Hide(); break;
                // 开始菜单、Alt+Tab 和别的虚拟桌面上的窗口就是这种状态：系统认为它可见，屏幕上没有。
                case "cloak": int on=1; DwmSetWindowAttribute(Handle(name),13,ref on,4); break;
            }
            return Handle(name).ToString();
        }
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Startup+=async (_,_)=>
        {
            using var input=new StreamReader(Console.OpenStandardInput());
            while (await input.ReadLineAsync() is { } line) output.WriteLine(Do(line.Split(' ')));
            app.Shutdown();
        };
        return app.Run();
    }
    [DllImport("user32")] private static extern bool EnableWindow(nint h,bool on);
    [DllImport("user32")] private static extern bool AllowSetForegroundWindow(int process);

    sealed class Glancing : IBrain
    {
        internal int Calls;
        internal nint Front;
        public Task<Step> Next(Model model,string goal,string history,bool guide,Frame frame,CancellationToken token)
        {
            Calls++;
            Front=Desktop.GetForegroundWindow();
            return Task.FromResult(new Step("done","完成",null,default,"",0));
        }
    }

    // 真窗口、真截屏，假模型只记下当时谁在前台。会短暂占用键盘焦点。
    static async Task FocusChecks()
    {
        string exe=typeof(Tests).Assembly.Location;
        // 一个窗口一个进程。同一进程里关掉一个窗口，系统会激活它的另一个，掩盖问题。
        var programs=new Dictionary<string,Child>();
        async Task<nint> Tell(string command)
        {
            var words=command.Split(' ');
            string key=words.Length>3 && words[2]=="over" ? words[3] : words[1];
            if (!programs.TryGetValue(key,out var program))
                programs[key]=program=Child.Start(exe,["--child-windows"],Path.GetDirectoryName(exe)!);
            programs[words[1]]=program;
            if (words[0]=="exit")
            {
                program.Kill();
                program.Dispose();
                programs.Remove(words[1]);
                await Task.Delay(300);
                return 0;
            }
            var line=System.Text.Encoding.UTF8.GetBytes(command+"\n");
            program.Input!.Write(line,0,line.Length);
            program.Input.Flush();
            var handle=(nint)long.Parse((await program.Output!.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)))!);
            await Task.Delay(160);
            return handle;
        }

        // before：输入框出现之前打开的窗口，最后一个就是它记住的窗口。after：打字期间发生的事。
        async Task Try(string name,string[] before,string[] after,string expected,Func<Dictionary<string,nint>,nint>? remembered=null)
        {
            var windows=new Dictionary<string,nint>();
            var brain=new Glancing();
            Panel? panel=null;
            try
            {
                foreach (string step in before) windows[step.Split(' ')[1]]=await Tell(step);
                panel=new Panel(brain,"");
                panel.Show();
                foreach (string step in after) windows[step.Split(' ')[1]]=await Tell(step);
                var own=new WindowInteropHelper(panel).Handle;
                string Front()
                {
                    nint now=Desktop.GetForegroundWindow();
                    return now==own ? "panel" : windows.FirstOrDefault(w=>w.Value==now).Key ?? "0x"+now.ToString("x");
                }
                async Task Return()
                {
                    // 用户点输入框时系统直接给焦点。测试没有真的点，要由前台的程序让出来。
                    if (Front()!="panel") foreach (string window in programs.Keys.ToArray()) await Tell("yield "+window);
                    panel.Activate();
                    for (int i=0;i<40 && Front()!="panel";i++) await Task.Delay(25);
                    Check(Front()=="panel",name+": 输入框拿到焦点，实际 "+Front());
                }
                await Return();
                if (remembered!=null)
                {
                    // 直接指定记住的窗口，覆盖不好用真实操作摆出来的情况。
                    Desktop.ReturnFocus(own,Desktop.ExternalTarget(remembered(windows)));
                    for (int i=0;i<40 && Front()=="panel";i++) await Task.Delay(25);
                    Check(Front()==expected,name+": 焦点应回到 "+expected+"，实际 "+Front());
                }
                // 连问两次。旧版第一次失败后仍记着那个窗口，重试同样失败。
                else for (int round=1;round<=2;round++)
                {
                    if (round==2) await Return();
                    panel.Goal.Text="看看屏幕";
                    panel.Goal.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(panel),Environment.TickCount,Key.Enter)
                        { RoutedEvent=UIElement.PreviewKeyDownEvent });
                    for (int i=0;i<160 && panel.Active;i++) await Task.Delay(25);
                    string seen=windows.FirstOrDefault(w=>w.Value==brain.Front).Key ?? "0x"+brain.Front.ToString("x");
                    Check(brain.Calls==round && panel.State=="done",$"{name}: 第 {round} 次没有发出去: {panel.Hint.Text}");
                    Check(seen==expected,$"{name}: 焦点应回到 {expected}，实际 {seen}");
                }
            }
            finally
            {
                panel?.Close();
                foreach (var program in programs.Values.Distinct()) { program.Kill(); program.Dispose(); }
                programs.Clear();
            }
            Console.WriteLine("OK focus: "+name);
        }

        await Try("窗口还在",["open under","open last"],[],"last");
        // 回归：用过系统搜索框、Alt+Tab 或切换过虚拟桌面后打字提问，每次都提示“前台窗口已变更，请重试”。
        // 那些窗口还在，系统也说可见，但屏幕上没有（cloaked）。
        await Try("记住的窗口被系统藏起",["open under","open last"],["cloak last"],"under");
        // 回归：从某个程序切到输入框，那个程序随后退出，例如从搜索工具里启动 ACEDive。
        // 焦点一直留在输入框，没有机会记住别的窗口，于是每次回车都失败。
        await Try("记住的程序已退出",["open under","open last"],["exit last"],"under");
        await Try("记住的窗口已关闭",["open under","open last"],["close last"],"under");
        await Try("记住的窗口已最小化",["open under","open last"],["minimize last"],"under");
        await Try("记住的窗口收进托盘",["open under","open last"],["hide last"],"under");
        // 置顶的小窗（画中画、便签）和工具窗总排在最前面，但不是用户正在用的程序。
        await Try("不选置顶和工具窗",["open pinned pinned","open under","open bar tool","open last"],["cloak last"],"under");
        // 主窗口弹出对话框后不再接受输入。对话框没有抢焦点，记住的仍是主窗口。
        await Try("主窗口被对话框挡住",["open last"],["open ask over last quiet"],"ask",w=>w["last"]);
        // 任务栏始终可见，也能取得焦点，但文字不能打到那里去。
        await Try("记住的是任务栏",["open under"],[],"under",_=>FindWindowW("Shell_TrayWnd",null));
        Console.WriteLine($"OK {assertions} focus assertions");
    }
    [DllImport("user32",CharSet=CharSet.Unicode)] private static extern nint FindWindowW(string kind,string? title);
}
