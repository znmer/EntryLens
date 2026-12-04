using System.Windows;
using System.Windows.Input;
using EntryLens.Services;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace EntryLens;

/// <summary>
/// 快捷键捕获对话框：用户按下组合键，捕获修饰键 + 主键。
/// 真正"按键 → 修饰键/主键"的换算在 <see cref="HotKeyCaptureLogic"/> 里，便于自检直接验证。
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
        if (!HotKeyCaptureLogic.TryCapture(e.Key, e.SystemKey, Keyboard.Modifiers,
                out var mods, out var vk))
        {
            return;
        }

        Modifiers = mods;
        MainKeyVk = vk;

        PreviewText.Text = HotKeyService.Describe(mods, (int)vk);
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

/// <summary>
/// 快捷键捕获逻辑（纯函数，独立出来方便自检直接调用）。
///
/// 关键坑：Alt 按下时 WPF 报 <c>e.Key == Key.System</c>，真正的键在 <c>e.SystemKey</c> 里。
/// 0.9.2 及更早版本没处理这一层，所以 Alt + X 永远捕获不到（表现为"识别不了 Alt"）。
/// </summary>
internal static class HotKeyCaptureLogic
{
    /// <summary>把一次按键换算成 Win32 修饰键位（Alt=1, Ctrl=2, Shift=4, Win=8）+ 主键 VK。</summary>
    public static bool TryCapture(
        Key key, Key systemKey, ModifierKeys keyboardModifiers,
        out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;

        // Alt 组合键：真实键在 SystemKey 里
        var realKey = key == Key.System ? systemKey : key;

        // 纯修饰键、无效键直接忽略（Alt 单独按下也会以 Key.System + SystemKey=LeftAlt 出现）
        if (realKey is Key.None or Key.System
            or Key.LeftCtrl or Key.RightCtrl
            or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin
            or Key.DeadCharProcessed)
        {
            return false;
        }

        if ((keyboardModifiers & ModifierKeys.Control) != 0) modifiers |= 2;

        // Key.System 事件本身就是 Alt 组合键的特征：即使 Keyboard.Modifiers 没报 Alt 也要补上
        if ((keyboardModifiers & ModifierKeys.Alt) != 0 || key == Key.System) modifiers |= 1;

        if ((keyboardModifiers & ModifierKeys.Shift) != 0) modifiers |= 4;
        if ((keyboardModifiers & ModifierKeys.Windows) != 0) modifiers |= 8;

        var vk = KeyInterop.VirtualKeyFromKey(realKey);
        if (vk <= 0)
            return false;

        virtualKey = (uint)vk;
        return true;
    }
}
