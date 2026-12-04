using System.Windows;
using System.Windows.Input;
using TermQueryTool.Services;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace TermQueryTool;

/// <summary>
/// 快捷键捕获对话框：用户按下组合键，捕获修饰键 + 主键。
/// </summary>
public partial class HotKeyCaptureWindow : FluentWindow
{
    public uint Modifiers { get; private set; }
    public uint MainKeyVk { get; private set; }

    public HotKeyCaptureWindow()
    {
        InitializeComponent();
        PreviewKeyDown += OnPreviewKeyDown;
        Loaded += (_, _) => Focus();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 忽略纯修饰键按下
        if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            return;
        }

        // 计算修饰键
        uint mods = 0;
        if (Keyboard.IsKeyDown(Key.LeftCtrl) || Keyboard.IsKeyDown(Key.RightCtrl)) mods |= 2;
        if (Keyboard.IsKeyDown(Key.LeftAlt) || Keyboard.IsKeyDown(Key.RightAlt)) mods |= 1;
        if (Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift)) mods |= 4;
        if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) mods |= 8;

        var vk = KeyInterop.VirtualKeyFromKey(e.Key);
        if (vk <= 0)
            return;

        Modifiers = mods;
        MainKeyVk = (uint)vk;

        PreviewText.Text = HotKeyService.Describe(mods, vk);
        e.Handled = true; // 阻止继续传播
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (MainKeyVk == 0)
        {
            MessageBox.Show("请先按下一个有效的组合键。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
