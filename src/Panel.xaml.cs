using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ACEDive;

public partial class Panel : Window
{
    internal const string ActivityName=@"Local\ACEDive.ActiveTask";
    private const int Emergency=0x354, Summon=0x355;
    [DllImport("user32")] private static extern bool RegisterHotKey(nint h,int id,uint modifiers,uint vk);
    [DllImport("user32")] private static extern bool UnregisterHotKey(nint h,int id);

    private readonly IScreenSession session;
    private readonly Runner runner;
    private bool UsesDesktop => session is ScreenSession;
    private readonly Func<IDictation> openMic;
    private readonly DispatcherTimer timer=new() { Interval=TimeSpan.FromMilliseconds(30) };
    private readonly nint handle;
    private Target? previousApp;
    private Preferences settings=Preferences.Load();
    private IDictation? dictation;
    private Mission? current;
    private Overlay? marker;
    private FollowClick? follow;
    private Mutex? lease;
    private Reply? reply;
    private readonly Talk talk=new();
    private long dismissAt, voiceStartDeadline, replyUntil;
    private bool busy,closed,startingVoice,showingOutcome;
    private string lastGoal="";
    // Typed, but the task failed before anything was asked.
    private string unsent="";
    internal static string ComposerPlaceholder(CultureInfo culture) =>
        culture.TwoLetterISOLanguageName=="zh" ? "使用ACEDive控制电脑" : "Control your PC with ACEDive";

    internal string State { get; private set; }="draft";
    internal int StepCount { get; private set; }
    internal bool Active => current!=null || dictation!=null;
    internal string ModelName => settings.Model;
    internal bool Listening => dictation!=null && !startingVoice;

    internal Panel(IBrain brain,string draft,IScreenSession? session=null,Func<IDictation>? voice=null)
    {
        openMic=voice ?? (()=>new Dictation(meter:UpdateLevel));
        InitializeComponent();
        Goal.Text=draft;
        handle=new WindowInteropHelper(this).EnsureHandle();
        this.session=session ?? new ScreenSession(handle);
        runner=new Runner(this.session,brain);
        RememberForeground();
        HwndSource.FromHwnd(handle)?.AddHook(WindowMessage);
        if (UsesDesktop) RegisterHotKey(handle,Summon,0x4003,0x20);
        timer.Tick+=(_,_)=>Tick();
        PreviewKeyDown+=KeyPressed;
        Position();
        ContentRendered+=FirstRender;
        Closing+=(_,_)=>{ closed=true; signingIn?.Cancel(); Stop(); UnregisterHotKey(handle,Summon); };
        ResetHint();
    }

    private void FirstRender(object? sender, EventArgs e)
    {
        ContentRendered-=FirstRender;
        Position();
        FocusEditor();
    }

    internal void OpenDraft(string text)
    {
        if (Active) return;
        ResetHint();
        if (text!="") Goal.Text=text;
        State="draft";
        StepCount=0;
        RememberForeground();
        Show();
        Position();
        Activate();
        FocusEditor();
    }

    private void Position()
    {
        try
        {
            var display=Display.AtPointer().Area;
            double scale=Dpi.Of(this);
            Desktop.SetWindowPos(handle,-1,display.Left+(display.Width-(int)Math.Round(Width*scale))/2,
                display.Top+(int)Math.Round(2*scale),0,0,0x11);
        }
        catch (DiveError) { Left=(SystemParameters.WorkArea.Width-Width)/2; Top=2; }
    }

    private void FocusEditor()
    {
        Goal.Focus();
        Keyboard.Focus(Goal);
        Goal.CaretIndex=Goal.Text.Length;
    }

    private nint WindowMessage(nint h,int msg,nint id,nint param,ref bool handled)
    {
        // WM_MOUSEACTIVATE precedes the focus change. WM_ACTIVATE also
        // covers switching via the taskbar or keyboard.
        if (msg==0x21) RememberForeground();
        if (msg==0x06 && (id & 0xffff)!=0) RememberForeground(param);
        if (msg!=0x312) return 0;
        if (id==Emergency) { Stop(); handled=true; }
        if (id==Summon)
        {
            handled=true;
            RememberForeground();
            if (Active) { Stop(); Activate(); FocusEditor(); return 0; }
            if (IsActive && IsVisible) Hide();
            else { Show(); Position(); Activate(); FocusEditor(); }
        }
        return 0;
    }

    private async void KeyPressed(object sender,KeyEventArgs e)
    {
        if (e.Key==Key.Escape)
        {
            e.Handled=true;
            if (Active || marker!=null || reply!=null) Stop();
            else if (Goal.Text.Length>0) Goal.Clear();
            else Close();
        }
        else if (e.Key==Key.OemComma && Keyboard.Modifiers==ModifierKeys.Control)
        {
            e.Handled=true;
            ShowSettings();
        }
        else if (e.Key==Key.Enter && !e.IsRepeat && Keyboard.Modifiers==ModifierKeys.None && !Listening)
        {
            e.Handled=true;
            if (Goal.Text.Trim().Length>0) await Submit(Goal.Text);
            else if (current!=null && !busy) await Continue();
        }
    }

    private void OnEdited(object sender,System.Windows.Controls.TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        if (Goal.Text.Length>0) unsent="";
        if (Goal.Text.Length>0 && (startingVoice || current!=null && !Listening))
        {
            // A new edit interrupts the previous plan immediately, even mid-request.
            Stop(answering:true);
        }
        UpdateAction();
    }

    private void UpdateAction()
    {
        bool typed=Goal.Text.Trim().Length>0;
        Hint.Visibility=Goal.Text.Length==0 ? Visibility.Visible : Visibility.Collapsed;
        MicGlyph.Visibility=!typed && !Active ? Visibility.Visible : Visibility.Collapsed;
        SendGlyph.Visibility=typed && !Active ? Visibility.Visible : Visibility.Collapsed;
        StopGlyph.Visibility=Active && !startingVoice ? Visibility.Visible : Visibility.Collapsed;
        if (startingVoice != (LoadingGlyph.Visibility==Visibility.Visible))
        {
            LoadingGlyph.Visibility=startingVoice ? Visibility.Visible : Visibility.Collapsed;
            LoadingRotation.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty,
                startingVoice ? new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(820))
                    { RepeatBehavior=RepeatBehavior.Forever } : null);
        }
        AutomationProperties.SetName(Go,startingVoice?"取消启动语音":Active?"停止":typed?"发送指令和当前屏幕":"语音输入");
    }

    private void ResetHint()
    {
        showingOutcome=false;
        Hint.Text=ComposerPlaceholder(CultureInfo.CurrentUICulture);
        AutomationProperties.SetName(Goal,Hint.Text);
        VoiceText.Text="Listening";
        dismissAt=0;
        UpdateAction();
    }

    private void Notice(string message,int milliseconds=4200)
    {
        Hint.Text=message;
        VoiceText.Text=message;
        dismissAt=Clock.Now+milliseconds;
        timer.Start();
        UpdateAction();
    }

    internal void UpdateLevel(int level)
    {
        var strength=Num.Clamp(level,0,100)/100.0;
        LevelLeft.Height=3+strength*6;
        LevelCenter.Height=3+strength*12;
        LevelRight.Height=3+strength*8;
    }

    private void SetVoiceAppearance(bool working)
    {
        bool voice=Listening;
        Voice.Visibility=voice ? Visibility.Visible : Visibility.Collapsed;
        ComposerArea.Visibility=voice ? Visibility.Collapsed : Visibility.Visible;
        Height=voice?103:64;
        Badge.Opacity=working ? 1 : .48;
        var motion=voice ? new DoubleAnimation(.965,1.03,TimeSpan.FromMilliseconds(working?430:1250))
        {
            AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=new SineEase()
        } : null;
        Pulse.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty,motion);
        Pulse.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty,motion);
        UpdateAction();
    }

    private void DragPanel(object sender,MouseButtonEventArgs e)
    {
        if (e.ChangedButton!=MouseButton.Left || Mouse.LeftButton!=MouseButtonState.Pressed) return;
        e.Handled=true;
        DragMove();
    }

    private async void RunStep(object sender,RoutedEventArgs e)
    {
        if (Active) { Stop(); return; }
        if (Goal.Text.Trim().Length>0) await Submit(Goal.Text);
        else await Listen();
    }
    private void StopClicked(object sender,RoutedEventArgs e) => Stop();

    private void Acquire()
    {
        if (lease!=null) return;
        // Simulated screen sessions must not contend with a live desktop task.
        var mutex=new Mutex(true,UsesDesktop ? ActivityName : null,out bool created);
        if (!created) { mutex.Dispose(); throw new DiveError("另一个任务正在运行"); }
        lease=mutex;
        if (UsesDesktop) RegisterHotKey(handle,Emergency,0x4003,0x77);
        timer.Start();
    }

    internal async Task Listen()
    {
        if (Active || closed) return;
        HideMarker();
        IDictation? mic=null;
        try
        {
            Acquire();
            dictation=mic=openMic();
            startingVoice=true;
            State="starting_voice";
            // CUDA and the model weights are initialized before opening the recording device.
            voiceStartDeadline=Clock.Now+95000;
            ResetHint();
            // Let WPF draw the in-place spinner before starting the speech process.
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (dictation!=mic) return;
            await mic.Listen(
                ()=>
                {
                    if (dictation!=mic || !startingVoice) return;
                    startingVoice=false;
                    UpdateLevel(0);
                    State="listening";
                    VoiceText.Text="Listening";
                    SetVoiceAppearance(false);
                },
                ()=>
                {
                    if (dictation!=mic || !Listening) return;
                    // Speech onset takes control before the transcription is ready.
                    if (current!=null) FinishMission();
                    State="listening";
                    ResetHint();
                    VoiceText.Text="正在听…";
                },
                phrase=>
                {
                    if (dictation==mic && Listening && !string.IsNullOrWhiteSpace(phrase))
                        _=Submit(phrase);
                },
                warning=>
                {
                    if (dictation!=mic || !Listening || current!=null || showingOutcome) return;
                    if (warning=="") ResetHint();
                    else Notice(warning);
                });
            if (dictation==mic) Stop();
        }
        catch (Exception ex)
        {
            if (dictation==mic) Stop(Program.Failure(ex));
        }
    }

    // What the assistant says goes on the desktop. This window only shows a short state.
    private void Speak(View view,Step step,string words)
    {
        HideReply();
        System.Drawing.Point? place=step.Place is { } p ? view.Image.Map(p,view.Bounds) : null;
        reply=new Reply(words,view.Bounds,place);
        reply.Display();
        replyUntil=Clock.Now+(step.Action=="ask" ? 90000 : Reply.Duration(words));
        timer.Start();
    }

    private void HideReply()
    {
        reply?.Close();
        reply=null;
    }

    private void HideMarker()
    {
        marker?.Close();
        marker=null;
        follow=null;
    }

    internal void PreviewGuide()
    {
        if (Active) return;
        HideMarker();
        try
        {
            var r=session.Current().Area;
            int x=r.Width/2,y=r.Height/3;
            var sample=new Step("annotate","",null,default,"",0) {
                Marks=[
                    new("ellipse",[new(x-105,y-40),new(x+105,y+40)],"blue","",0),
                    new("arrow",[new(x+195,y-86),new(x+96,y-14)],"red","",0),
                    new("text",[new(x-75,y+65)],"black","ACEDive",20)
                ]
            };
            var scene=new View(new Target(handle,Desktop.Own,"",""),r,0,
                new Frame(r.Width,r.Height,[]),0);
            marker=new Overlay(scene,sample);
            marker.Display();
            dismissAt=Clock.Now+5000;
            timer.Start();
        }
        catch(Exception ex) { HideMarker(); Notice(Program.Failure(ex)); }
    }

    private void RememberForeground(nint other=0)
    {
        if (UsesDesktop && Desktop.ExternalTarget(
            other!=0 ? other : Desktop.GetForegroundWindow()) is { } app)
            previousApp=app;
    }

    private void FinishMission()
    {
        HideMarker();
        session.Rest();
        var old=current;
        current=null;
        old?.Dispose();
        busy=false;
        if (!Listening && lease!=null)
        {
            UnregisterHotKey(handle,Emergency);
            lease.ReleaseMutex();
            lease.Dispose();
            lease=null;
        }
        SetVoiceAppearance(false);
    }

    private void TaskFailed(string reason)
    {
        if (!Listening)
        {
            string words=current is { Requests: >0 } ? "" : lastGoal;
            Stop(reason);
            unsent=words;
            return;
        }
        FinishMission();
        lastGoal="";
        State="listening";
        Notice(reason);
    }

    internal void Stop(string reason="",bool answering=false)
    {
        // Keep a question in sight while its answer is being typed.
        if (!answering) HideReply();
        var mic=dictation;
        dictation=null;
        mic?.Dispose();
        startingVoice=false;
        FinishMission();
        lastGoal=unsent="";
        State="stopped";
        if (reply==null) timer.Stop();
        ResetHint();
        if (reason!="") Notice(reason);
    }

    private void Tick()
    {
        // It cannot be clicked, so Esc puts it away wherever the focus is.
        if (reply!=null && (Clock.Now>=replyUntil || !Active && Desktop.GetAsyncKeyState(27)<0))
        {
            HideReply();
            if (!Active && dismissAt==0) timer.Stop();
        }
        if (Active && Desktop.GetAsyncKeyState(27)<0) { Stop(); return; }
        if (startingVoice && Clock.Now>=voiceStartDeadline)
        {
            Stop("语音启动超时，请重试");
            return;
        }
        if (dismissAt>0 && Clock.Now>=dismissAt)
        {
            if (current!=null) FinishMission();
            HideMarker();
            State=Listening?"listening":"idle";
            ResetHint();
            // The box could not show the reason and the words at once.
            if (unsent!="") { Goal.Text=unsent; Goal.CaretIndex=Goal.Text.Length; }
            if (!Active && reply==null) timer.Stop();
        }
        if (current==null || busy) return;
        try
        {
            if (!session.Connected(current.Display)) { TaskFailed("屏幕已变化"); return; }
            if (follow!=null && Desktop.GetCursorPos(out var p) &&
                follow.Update(Desktop.GetAsyncKeyState(1)<0,p)) _=Continue();
        }
        catch (DiveError e) { TaskFailed(e.Message); }
    }

    internal async Task Submit(string text)
    {
        if (closed || string.IsNullOrWhiteSpace(text)) return;
        if (current!=null) FinishMission();
        HideMarker();
        HideReply();
        dismissAt=0;
        showingOutcome=false;
        unsent="";
        lastGoal=text.Trim();
        try
        {
            var profile=Profiles.Resolve(settings.Model);
            profile.Instructions=settings.Instructions;
            var display=session.Current();
            Acquire();
            current=new Mission(profile,display,settings.OnlyGuide) { Say=(view,step)=>Speak(view,step,step.Value) };
            current.History.AddRange(talk.Recall());
            StepCount=0;
            Hint.Text=lastGoal;
            Goal.Clear();
            await Run(current);
        }
        catch(Exception e)
        {
            Goal.Clear();
            TaskFailed(Program.Failure(e));
        }
    }

    internal async Task Continue()
    {
        if (busy || current==null || State is not ("guiding" or "asking" or "paused")) return;
        HideMarker();
        dismissAt=0;
        current.History.Add(State=="paused"
            ? "The previous pointer action was NOT sent. User requested another observation."
            : "User continued from the previous indication.");
        await Run(current);
    }

    private async Task Run(Mission m)
    {
        var token=m.Cancel.Token;
        busy=true;
        SetVoiceAppearance(true);
        try
        {
            if (UsesDesktop) Desktop.ReturnFocus(handle,previousApp);
            var (view,step)=await runner.Run(m,lastGoal,(phase,number)=>
            {
                State=phase;
                StepCount=number;
                Hint.Text=VoiceText.Text=phase=="relocating" ? "画面变了，正在重看…" : lastGoal;
                UpdateAction();
            },token);
            token.ThrowIfCancellationRequested();
            session.Rest();
            busy=false;
            if (step.Speaks)
            {
                string words=step.Value!="" ? step.Value : step.Label;
                Speak(view,step,words);
                talk.Add(lastGoal,words);
            }
            if (step.Action=="done")
            {
                FinishMission();
                State=Listening?"listening":"done";
                showingOutcome=Listening;
                Notice("已完成");
                return;
            }
            if (step.Action=="paused")
            {
                State="paused";
                Hint.Text=step.Label+"，回车继续";
                VoiceText.Text=step.Label;
                dismissAt=Clock.Now+90000;
                UpdateAction();
                return;
            }
            if (step.Target!=null || step.Marks.Count>0)
            {
                marker=new Overlay(view,step);
                marker.Display();
            }
            State=step.Action switch { "point"=>"guiding","annotate"=>"annotating", _=>"asking" };
            if (step.Target!=null) follow=FollowClick.For(view,step);
            m.History.Add("Indicated: "+step.Label);
            Hint.Text=VoiceText.Text=step.Action=="ask" ? "等你回答" : step.Label;
            dismissAt=Clock.Now+(step.Action=="annotate"?step.Seconds*1000:90000);
            UpdateAction();
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && current==m) TaskFailed(Program.Failure(ex));
        }
    }
}
