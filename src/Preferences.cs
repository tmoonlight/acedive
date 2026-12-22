using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ACEDive;

internal sealed record Preferences(string Model,string ConfiguredDefault,bool OnlyGuide,string Instructions="")
{
    private static string FileName()
    {
        string data=Environment.GetEnvironmentVariable("ACECODE_PLUGIN_DATA") ?? "";
        if (!Path.IsPathFullyQualified(data))
            data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ACEDive");
        return Path.Combine(data,"preferences.json");
    }
    public static Preferences Load()
    {
        string name=Profiles.DefaultName;
        var initial=new Preferences(name,name,false);
        try
        {
            var value=JsonSerializer.Deserialize<Preferences>(File.ReadAllBytes(FileName()));
            if (value!=null && value.Instructions is {Length: <= 8000})
                return value.ConfiguredDefault==name && Profiles.Names().Contains(value.Model)
                    ? value : initial with { OnlyGuide=value.OnlyGuide, Instructions=value.Instructions };
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or JsonException) { }
        return initial;
    }
    public void Save()
    {
        string file=FileName();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary=file+"."+Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temporary,JsonSerializer.SerializeToUtf8Bytes(this));
            File.Move(temporary,file,true);
        }
        finally { File.Delete(temporary); }
    }
}

public partial class Panel
{
    private void OpenSettings(object sender,System.Windows.Input.MouseButtonEventArgs e)
    {
        e.Handled=true;
        ShowSettings();
    }

    internal void ShowSettings()
    {
        var menu=new ContextMenu { PlacementTarget=this,Placement=PlacementMode.Bottom, MinWidth=184,
            FontSize=13, FontFamily=FontFamily };
        var title=new MenuItem { Header="ACEDive   "+typeof(Panel).Assembly.GetName().Version!.ToString(3),
            IsEnabled=false };
        menu.Items.Add(title);
        var models = new MenuItem { Header="模型", IsEnabled=!Active };
        foreach (string name in Profiles.Names())
        {
            var choice = new MenuItem { Header=new TextBlock { Text=name },IsChecked=name==settings.Model };
            choice.Click+=(_,_)=>Change(settings with { Model=name });
            models.Items.Add(choice);
        }
        menu.Items.Add(models);
        var speech=new MenuItem { Header="语音设置",IsEnabled=!Active || dictation!=null };
        speech.Click+=(_,_)=>Dispatcher.BeginInvoke(ShowSpeechSettings);
        menu.Items.Add(speech);
        var instructions=new MenuItem { Header="自定义提示词",IsEnabled=!Active };
        instructions.Click+=(_,_)=>Dispatcher.BeginInvoke(EditInstructions);
        menu.Items.Add(instructions);
        var guide=new MenuItem { Header="仅指路",IsEnabled=!Active,IsChecked=settings.OnlyGuide };
        guide.Click+=(_,_)=>Change(settings with { OnlyGuide=!settings.OnlyGuide });
        menu.Items.Add(guide);
        var demo=new MenuItem { Header="预览标注",IsEnabled=!Active };
        demo.Click+=(_,_)=>Dispatcher.BeginInvoke(PreviewGuide);
        menu.Items.Add(demo);
        menu.Items.Add(new Separator());
        if (Active)
        {
            var cancel=new MenuItem { Header="停止",InputGestureText="Esc" };
            cancel.Click+=(_,_)=>Stop();
            menu.Items.Add(cancel);
        }
        var exit=new MenuItem { Header="关闭 ACEDive",InputGestureText="Alt+F4" };
        exit.Click+=(_,_)=>Close();
        menu.Items.Add(exit);
        menu.IsOpen=true;
    }

    private async void ShowSpeechSettings()
    {
        if (closed || (Active && dictation==null)) return;
        bool resume=Listening;
        if (dictation!=null) Stop();
        var editor=new SpeechWindow { Owner=this };
        editor.ShowDialog();
        if (resume && !closed && !Active) await Listen();
    }

    private void EditInstructions()
    {
        if (Active || closed) return;
        var edit=new TextBox {
            Text=settings.Instructions,MaxLength=8000,AcceptsReturn=true,
            TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            Padding=new Thickness(12),FontSize=14,BorderThickness=new Thickness(0)
        };
        System.Windows.Automation.AutomationProperties.SetName(edit,"自定义提示词");
        var window=new Window {
            Owner=this,Title="ACEDive · 自定义提示词",ShowInTaskbar=false,Topmost=true,Content=edit,
            Width=390,Height=205,MinWidth=250,MinHeight=125,
            Left=Math.Clamp(Left+(Width-390)/2,SystemParameters.VirtualScreenLeft,
                Math.Max(SystemParameters.VirtualScreenLeft,SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth-390)),
            Top=Math.Min(Top+Height,SystemParameters.VirtualScreenTop+SystemParameters.VirtualScreenHeight-205)
        };
        void Save()
        {
            if (edit.Text==settings.Instructions) return;
            var next=settings with { Instructions=edit.Text };
            try { next.Save(); settings=next; window.Title="ACEDive · 自定义提示词"; }
            catch (Exception) { window.Title="保存失败，按 Ctrl+Enter 重试"; }
        }
        window.ContentRendered+=(_,_)=>edit.Focus();
        edit.LostKeyboardFocus+=(_,_)=>Save();
        edit.PreviewKeyDown+=(_,e)=>
        {
            if (e.Key==System.Windows.Input.Key.Enter &&
                System.Windows.Input.Keyboard.Modifiers!=System.Windows.Input.ModifierKeys.Shift)
            { e.Handled=true; Save(); }
            if (e.Key==System.Windows.Input.Key.Escape) window.Close();
        };
        window.Closing+=(_,e)=>{ Save(); e.Cancel=!closed && edit.Text!=settings.Instructions; };
        window.ShowDialog();
    }

    private void Change(Preferences updated)
    {
        if (Active) return;
        try
        {
            Profiles.Resolve(updated.Model);
            updated.Save();
            settings=updated;
            ResetHint();
        }
        catch (Exception ex) { Notice(Program.Failure(ex)); }
    }
}
