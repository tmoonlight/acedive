using System.Windows;
using System.Windows.Input;
using ACEDive.Speech;

namespace ACEDive;

public partial class SpeechWindow : Window
{
    private readonly string path;
    private readonly string gateway=SpeechSettings.DefaultAddress();
    private readonly Func<IDictation> openMic;
    private readonly string? activityName;
    private SpeechSettings saved;
    private IDictation? test;
    private Mutex? lease;
    private bool loaded,refreshing,secretChanged,closed;
    // Before .NET Framework 4.7.1, SelectedValue may still hold the previous choice while
    // SelectionChanged runs. SelectedItem never does.
    private static string? Chosen(System.Windows.Controls.ComboBox box)=>
        (box.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string;
    private bool IsQwenHttp=>Chosen(EngineChoice)=="qwen-http";
    private string DisplayAddress=>IsQwenHttp ? saved.QwenEndpoint : saved.Endpoint=="" ? gateway : saved.Endpoint;
    private CancellationTokenSource? serviceChange;

    internal SpeechWindow(string? settingsFile=null,Func<IDictation>? mic=null)
    {
        InitializeComponent();
        // Read out by screen readers when it changes. Known since .NET Framework 4.7.1.
        if (typeof(System.Windows.Automation.AutomationProperties).GetMethod("SetLiveSetting") is { } announce)
            announce.Invoke(null,[Result,Enum.Parse(announce.GetParameters()[1].ParameterType,"Polite")]);
        path=settingsFile ?? SpeechSettings.FileName;
        activityName=mic==null ? Panel.ActivityName : null;
        openMic=mic ?? (()=>new Dictation(meter:value=>Meter.Value=value));
        try { saved=SpeechSettings.Load(path); }
        catch (Exception) { saved=new(); Result.Text="语音设置读取失败，请检查配置"; }
        EngineChoice.SelectedValue=saved.EffectiveEngine;
        UpdateEngine();
        RefreshDevices(saved.DeviceId,saved.DeviceName);
        LanguageChoice.SelectedValue=saved.Language;
        InputDevice.DropDownOpened+=(_,_)=>
        {
            if (InputDevice.SelectedItem is RecordingDevice selected)
                RefreshDevices(selected.Id,selected.Name);
        };
        InputDevice.SelectionChanged+=(_,_)=>Persist();
        LanguageChoice.SelectionChanged+=(_,_)=>Persist();
        EngineChoice.SelectionChanged+=(_,_)=>
        {
            if (!loaded || refreshing) return;
            if (!Persist())
            {
                refreshing=true;
                EngineChoice.SelectedValue=saved.EffectiveEngine;
                refreshing=false;
            }
        };
        ServiceButton.Click+=async (_,_)=>await ToggleService();
        ModelId.LostKeyboardFocus+=(_,_)=>Persist();
        Secret.PasswordChanged+=(_,_)=>secretChanged=true;
        Address.LostKeyboardFocus+=(_,_)=>Persist();
        Secret.LostKeyboardFocus+=(_,_)=>Persist();
        PreviewKeyDown+=(_,e)=>
        {
            if (e.Key==Key.Enter && (Address.IsKeyboardFocused || Secret.IsKeyboardFocused || ModelId.IsKeyboardFocused))
            { e.Handled=true; Persist(); }
            if (e.Key==Key.Escape && !EngineChoice.IsDropDownOpen && !LanguageChoice.IsDropDownOpen && !InputDevice.IsDropDownOpen)
            {
                e.Handled=true;
                if (test!=null) EndTest();
                else if (Address.Text.Trim()!=DisplayAddress) { Address.Text=DisplayAddress; Result.Text=""; }
                else Close();
            }
        };
        TestButton.Click+=async (_,_)=>await ToggleTest();
        Closing+=(_,e)=>
        {
            serviceChange?.Cancel();
            EndTest();
            if (!Persist()) { e.Cancel=true; return; }
            closed=true;
        };
        loaded=true;
    }

    private void UpdateEngine()
    {
        RemoteFields.Visibility=Chosen(EngineChoice) is "whisper" or "qwen-http" ? Visibility.Visible : Visibility.Collapsed;
        QwenFields.Visibility=IsQwenHttp ? Visibility.Visible : Visibility.Collapsed;
        Address.Text=DisplayAddress;
        ModelId.Text=saved.QwenModel;
        ModelId.IsReadOnly=saved.ManagedQwen;
        ServiceButton.Visibility=saved.ManagedQwen ? Visibility.Visible : Visibility.Collapsed;
        ServiceButton.Content=QwenService.Exists ? "停止本机服务" : "启动本机服务";
        SetCredential();
    }

    private void SetCredential()
    {
        bool visible=IsQwenHttp ? !saved.ManagedQwen : saved.Endpoint!="";
        Credential.Visibility=visible ? Visibility.Visible : Visibility.Collapsed;
        try { Secret.Password=!visible ? "" : IsQwenHttp ? saved.QwenKey() : saved.CustomKey(); }
        catch (SpeechFault) { Secret.Clear(); Result.Text="请重新输入语音密钥"; }
        secretChanged=false;
    }

    private void RefreshDevices(string id,string name)
    {
        refreshing=true;
        try
        {
            var devices=RecordingDevices.List();
            if (id!="" && devices.All(d=>d.Id!=id))
                devices.Add(new RecordingDevice(id,name.Replace("（不可用）","")+"（不可用）",uint.MaxValue));
            InputDevice.ItemsSource=devices;
            InputDevice.SelectedValue=id;
        }
        finally { refreshing=false; }
    }

    private bool Persist()
    {
        if (!loaded || refreshing || closed || test!=null) return true;
        if (InputDevice.SelectedItem is not RecordingDevice device ||
            Chosen(LanguageChoice) is not string language ||
            Chosen(EngineChoice) is not string engine) return false;
        try
        {
            bool changedEngine=engine!=saved.EffectiveEngine;
            var next=saved with
            {
                Engine=engine,Language=language,DeviceId=device.Id,DeviceName=device.Id=="" ? "" : device.Name
            };
            if (!changedEngine && engine=="qwen-http")
            {
                next=next.WithQwenAddress(Address.Text,ModelId.Text);
                if (!next.ManagedQwen && next.QwenEndpoint==saved.QwenEndpoint && secretChanged)
                    next=next.WithQwenKey(Secret.Password);
            }
            if (!changedEngine && engine=="whisper")
            {
                next=next.WithAddress(Address.Text,gateway);
                if (next.Endpoint==saved.Endpoint && secretChanged) next=next.WithKey(Secret.Password);
            }
            bool moved=next.Endpoint!=saved.Endpoint || next.QwenEndpoint!=saved.QwenEndpoint;
            if (next!=saved)
            {
                next.Save(path);
                saved=next;
                Result.Text="";
            }
            if (moved || changedEngine) UpdateEngine();
            else
            {
                Address.Text=DisplayAddress;
                ModelId.Text=saved.QwenModel;
            }
            secretChanged=false;
            return true;
        }
        catch (SpeechFault fault) { Result.Text=fault.Message switch { "ADDRESS"=>"请输入有效的 HTTP 或 HTTPS 地址","MODEL"=>"请检查模型 ID",_=>"请检查语音密钥" }; }
        catch (Exception) { Result.Text="保存失败，请按 Enter 重试"; }
        return false;
    }

    private async Task ToggleService()
    {
        if (serviceChange!=null || !Persist() || !IsQwenHttp || !saved.ManagedQwen) return;
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(95));
        serviceChange=cancel;
        Fields.IsEnabled=TestButton.IsEnabled=false;
        try
        {
            if (QwenService.Exists)
            {
                Result.Text="正在停止…";
                QwenService.Stop();
                while (QwenService.Exists) await Task.Delay(120,cancel.Token);
                Result.Text="服务已停止";
            }
            else
            {
                Result.Text="正在加载 Qwen3-ASR…";
                await QwenService.Start(cancel.Token);
                Result.Text="服务已就绪";
            }
        }
        catch (SpeechFault ex) { Result.Text=ex.Message=="QWEN_PORT"?"端口 8766 已被占用":"请检查 Qwen3-ASR 环境"; }
        catch (Exception) { Result.Text="本机服务未就绪"; }
        finally
        {
            serviceChange=null;
            Fields.IsEnabled=TestButton.IsEnabled=true;
            if (!closed) UpdateEngine();
        }
    }

    private async Task ToggleTest()
    {
        if (test!=null) { EndTest(); return; }
        if (!Persist()) return;
        // Test utterances only update this window. Avoid running a test alongside
        // another panel that might act on the user's sample.
        lease=new Mutex(true,activityName,out bool acquired);
        if (!acquired)
        {
            lease.Dispose();
            lease=null;
            Result.Text="请先停止正在运行的任务或听写";
            return;
        }
        IDictation? session=null;
        try
        {
            test=session=openMic();
            Fields.IsEnabled=false;
            Meter.Value=0;
            Meter.Visibility=Visibility.Visible;
            TestButton.Content="停止测试";
            Result.Text=saved.EffectiveEngine=="qwen" ? "正在加载 Qwen3-ASR…" : "正在启动…";
            void ShowResult(string message)
            {
                if (session==test && !closed) Result.Text=message==""?"请说话":message;
            }
            await session.Listen(()=>ShowResult("请说话"),()=>ShowResult("正在听…"),ShowResult,ShowResult);
        }
        catch (Exception e) { if (session==test) Result.Text=Program.Failure(e); }
        finally { if (session==test) EndTest(); }
    }

    private void EndTest()
    {
        var old=test;
        test=null;
        old?.Dispose();
        if (lease!=null)
        {
            lease.ReleaseMutex();
            lease.Dispose();
            lease=null;
        }
        TestButton.Content="测试识别";
        Fields.IsEnabled=true;
        ServiceButton.Content=QwenService.Exists ? "停止本机服务" : "启动本机服务";
        Meter.Visibility=Visibility.Collapsed;
    }
}
