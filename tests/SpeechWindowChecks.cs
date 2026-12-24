using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ACEDive;
using ACEDive.Speech;

internal static partial class Tests
{
    private static async Task SpeechWindowChecks(string folder)
    {
        Directory.CreateDirectory(folder);
        var temp=TempFolder();
        var file=Path.Combine(temp.FullName,"speech.json");
        var mic=new FixtureMic();
        var dialog=new SpeechWindow(file,()=>mic);
        void Click()=>dialog.TestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            dialog.Show();
            await Task.Delay(200);
            var devices=dialog.InputDevice.Items.Cast<RecordingDevice>().ToList();
            Console.WriteLine("recording endpoints: "+string.Join(", ",devices.Select(d=>d.Name)));
            Check(devices[0].Id=="" && dialog.InputDevice.SelectedIndex==0,"system default");
            Check((string)dialog.LanguageChoice.SelectedValue=="zh","visible default Chinese");
            Check((string)dialog.EngineChoice.SelectedValue==(SpeechSettings.QwenInstalled?"qwen":"whisper"),
                "engine default reflects the local runtime");
            Check(dialog.Address.Text==SpeechSettings.DefaultAddress() && !dialog.Credential.IsVisible,"gateway address");
            Save(dialog,Path.Combine(folder,"speech-settings.png"));
            if (devices.Count>1)
            {
                dialog.InputDevice.SelectedIndex=1;
                Check(SpeechSettings.Load(file).DeviceId==devices[1].Id,"persist device immediately");
                Check(RecordingDevices.Resolve(devices[1].Id)==devices[1].Index,"resolve real endpoint");
                dialog.InputDevice.IsDropDownOpen=true;
                await Task.Delay(120);
                dialog.InputDevice.IsDropDownOpen=false;
                Check((string)dialog.InputDevice.SelectedValue==devices[1].Id,"refresh preserves selection");
            }
            dialog.LanguageChoice.SelectedValue="auto";
            Check(SpeechSettings.Load(file).Language=="auto","save auto");
            dialog.LanguageChoice.SelectedValue="en";
            Check(SpeechSettings.Load(file).Language=="en","save English");
            dialog.EngineChoice.SelectedValue="whisper";
            await Task.Delay(100);
            Check(dialog.RemoteFields.IsVisible && SpeechSettings.Load(file).EffectiveEngine=="whisper","HTTP fields");
            dialog.Address.Focus();
            dialog.Address.Text="http://127.0.0.1:8675/v1";
            dialog.LanguageChoice.Focus();
            await Task.Delay(90);
            Check(dialog.Credential.IsVisible && SpeechSettings.Load(file).Endpoint.EndsWith("8675/v1/audio/transcriptions"),
                "address on blur");
            dialog.EngineChoice.SelectedValue="qwen";
            await Task.Delay(80);
            Check(!dialog.RemoteFields.IsVisible && SpeechSettings.Load(file).EffectiveEngine=="qwen" &&
                  SpeechSettings.Load(file).Endpoint.EndsWith("8675/v1/audio/transcriptions"),"preserve custom when local");
            dialog.EngineChoice.SelectedValue="qwen-http";
            await Task.Delay(90);
            Check(dialog.Address.Text==QwenService.Url && dialog.ServiceButton.IsVisible &&
                dialog.ModelId.Text==QwenService.Model && !dialog.Credential.IsVisible,"loopback Qwen defaults");
            Save(dialog,Path.Combine(folder,"qwen-http.png"));
            dialog.Address.Focus();
            dialog.Address.Text="https://asr.invalid/v1";
            dialog.LanguageChoice.Focus();
            await Task.Delay(80);
            Check(dialog.Credential.IsVisible && !dialog.ServiceButton.IsVisible && !dialog.ModelId.IsReadOnly,
                "remote Qwen fields");
            dialog.ModelId.Focus();
            dialog.ModelId.Text="my-asr";
            dialog.Secret.Focus();
            dialog.Secret.Password="test-credential";
            dialog.LanguageChoice.Focus();
            await Task.Delay(80);
            var q=SpeechSettings.Load(file);
            Check(q.QwenEndpoint=="https://asr.invalid/v1/audio/transcriptions" && q.QwenModel=="my-asr" &&
                q.QwenKey()=="test-credential","save Qwen options on blur");
            dialog.EngineChoice.SelectedValue="whisper";
            Check(dialog.Secret.Password=="" && !dialog.QwenFields.IsVisible,"Qwen credential stays separate");
            Check(dialog.Address.Text.EndsWith("8675/v1/audio/transcriptions"),"restore HTTP address");
            dialog.Address.Text="bad";
            Click();
            Check(!mic.Opened.Task.IsCompleted && dialog.Address.Text=="bad" && dialog.Result.Text!="","keep invalid input");
            dialog.Address.Text="";
            dialog.LanguageChoice.SelectedValue="zh";
            Check(SpeechSettings.Load(file).Endpoint=="" && !dialog.Credential.IsVisible,"reset local address");
            dialog.EngineChoice.SelectedValue="qwen";
            Click();
            await mic.Opened.Task.WaitAsync(TimeSpan.FromSeconds(2));
            mic.Ready!();
            mic.Started!();
            mic.Text!("下一页");
            Check(dialog.Result.Text=="下一页" && dialog.Meter.IsVisible && !dialog.Fields.IsEnabled,"transcript preview only");
            Click();
            mic.Text!("过期");
            Check(mic.Closed && dialog.Result.Text=="下一页" && dialog.Fields.IsEnabled,"stop preview");
            dialog.Close();
            var again=new SpeechWindow(file);
            again.Show();
            Check((string)again.EngineChoice.SelectedValue=="qwen" && !again.RemoteFields.IsVisible,"persist engine");
            Check(again.InputDevice.SelectedIndex==(devices.Count>1?1:0) &&
                  (string)again.LanguageChoice.SelectedValue=="zh","same settings after reopening");
            again.Close();
        }
        finally { if (dialog.IsVisible) dialog.Close(); temp.Delete(true); }
        Console.WriteLine($"OK {assertions} settings window assertions");
    }
}
