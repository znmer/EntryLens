using System.Windows;
using System.Windows.Controls;
using Serilog;
using EntryLens.Services;

namespace EntryLens.Views;

/// <summary>
/// 热键页：键盘组合键 + 鼠标触发键。
/// 只负责改配置并通知外壳；真正注册热键/钩子在外壳（它持有服务实例）。
/// </summary>
public partial class HotkeyPage : UserControl
{
    private readonly AppSettings _settings;

    private bool _loading;

    /// <summary>热键或鼠标配置发生变化（外壳需要重新注册）。</summary>
    public event Action? SettingsChanged;

    public HotkeyPage(AppSettings settings)
    {
        _settings = settings;

        InitializeComponent();
        Load();
    }

    private void Load()
    {
        _loading = true;

        HotKeyText.Text = _settings.HotKeyDescription;
        MouseTriggerSwitch.IsChecked = _settings.MouseTriggerEnabled;
        MiddleBtnCheck.IsChecked = (_settings.MouseTriggerButtons & 1) != 0;
        XButton1Check.IsChecked = (_settings.MouseTriggerButtons & 2) != 0;
        XButton2Check.IsChecked = (_settings.MouseTriggerButtons & 4) != 0;

        _loading = false;
    }

    /// <summary>外壳注册失败后回写状态，让用户知道冲突了。</summary>
    public void SetHotKeyState(string? error)
    {
        HotKeyStateText.Text = string.IsNullOrEmpty(error)
            ? "热键已生效，在任意程序里按一下就能查询。"
            : $"{error}（可能被其它程序占用，换一个组合键试试）";

        HotKeyStateText.Foreground = string.IsNullOrEmpty(error)
            ? ThemeBrush("TextFillColorSecondaryBrush", System.Windows.Media.Color.FromRgb(0x60, 0x60, 0x60))
            : ThemeBrush("SystemFillColorCriticalBrush", System.Windows.Media.Color.FromRgb(0xC4, 0x2B, 0x1C));
    }

    private void ChangeHotKeyBtn_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new HotKeyCaptureWindow { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.MainKeyVk == 0)
            return;

        _settings.HotKeyModifiers = dialog.Modifiers;
        _settings.HotKeyVk = dialog.MainKeyVk;
        _settings.Save();

        HotKeyText.Text = _settings.HotKeyDescription;
        Log.Information("热键已改为 {HotKey}", _settings.HotKeyDescription);

        SettingsChanged?.Invoke();
    }

    private void MouseTrigger_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        _settings.MouseTriggerEnabled = MouseTriggerSwitch.IsChecked == true;
        _settings.Save();
        SettingsChanged?.Invoke();
    }

    private void MouseButtons_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        var flags = 0;
        if (MiddleBtnCheck.IsChecked == true) flags |= 1;
        if (XButton1Check.IsChecked == true) flags |= 2;
        if (XButton2Check.IsChecked == true) flags |= 4;

        if (flags == 0)
        {
            // 至少要留一个，否则自动关闭鼠标触发
            XButton1Check.IsChecked = true;
            flags = 2;
        }

        _settings.MouseTriggerButtons = flags;
        _settings.Save();
        SettingsChanged?.Invoke();
    }

    private System.Windows.Media.Brush ThemeBrush(string key, System.Windows.Media.Color fallback)
        => TryFindResource(key) as System.Windows.Media.Brush
           ?? new System.Windows.Media.SolidColorBrush(fallback);
}
