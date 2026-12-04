using System.Globalization;
using System.Windows.Input;
using NHotkey;
using NHotkey.Wpf;

namespace EntryLens.Services;

/// <summary>
/// 全局键盘快捷键服务，基于 NHotkey.Wpf。
/// 相比手搓 RegisterHotKey：
///   - 自动管理 HwndSource 与消息钩子
///   - 冲突时抛 HotkeyAlreadyRegisteredException，可捕获后给用户明确提示
///   - 直接吃 WPF 的 KeyGesture，展示文案自带本地化
/// </summary>
public sealed class HotKeyService : IDisposable
{
    private const string SlotName = "TermQuery.Capture";
    private bool _registered;

    /// <summary>热键被按下时触发（已在 UI 线程）。</summary>
    public event Action? Pressed;

    /// <summary>
    /// 注册（或替换）全局热键。
    /// modifiers 用 Win32 MOD_* 位（Alt=1, Ctrl=2, Shift=4, Win=8），与 WPF ModifierKeys 数值一致。
    /// </summary>
    public bool TryRegister(uint modifiers, int vk, out string? error)
    {
        error = null;
        Unregister();

        if (vk <= 0)
        {
            error = "未设置主键";
            return false;
        }

        var key = KeyInterop.KeyFromVirtualKey(vk);
        if (key == Key.None)
        {
            error = $"无法识别的按键（VK=0x{vk:X2}）";
            return false;
        }

        var gesture = new KeyGesture(key, (ModifierKeys)modifiers);

        try
        {
            HotkeyManager.Current.AddOrReplace(SlotName, gesture, OnHotkey);
            _registered = true;
            Serilog.Log.Information("全局热键注册成功：{Gesture}（mods={Mods}, vk=0x{Vk:X2}）",
                Describe(gesture), modifiers, vk);
            return true;
        }
        catch (HotkeyAlreadyRegisteredException)
        {
            error = $"{Describe(gesture)} 已被其他程序占用";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private void OnHotkey(object? sender, HotkeyEventArgs e)
    {
        e.Handled = true;
        Pressed?.Invoke();
    }

    /// <summary>把组合键转成可读文案，如 "Ctrl + Alt + F8"。</summary>
    public static string Describe(uint modifiers, int vk)
        => Describe(new KeyGesture(KeyInterop.KeyFromVirtualKey(vk), (ModifierKeys)modifiers))
           ?? "未设置";

    private static string Describe(KeyGesture gesture)
    {
        try
        {
            return gesture.GetDisplayStringForCulture(CultureInfo.CurrentCulture) ?? string.Empty;
        }
        catch
        {
            return $"{gesture.Modifiers} + {gesture.Key}";
        }
    }

    public void Unregister()
    {
        if (!_registered)
            return;

        try
        {
            HotkeyManager.Current.Remove(SlotName);
        }
        catch
        {
            // 忽略：进程退出或窗口已销毁时可能抛
        }

        _registered = false;
    }

    public void Dispose() => Unregister();
}

