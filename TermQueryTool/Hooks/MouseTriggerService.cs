using System.Diagnostics;
using System.Windows.Forms;
using Gma.System.MouseKeyHook;

namespace TermQueryTool.Hooks;

/// <summary>
/// 鼠标触发按钮。
/// </summary>
[Flags]
public enum MouseTriggerButtons
{
    None = 0,
    Middle = 1,      // 中键（滚轮按下）
    XButton1 = 2,    // 侧键（后退）
    XButton2 = 4,    // 侧键（前进）
}

/// <summary>
/// 鼠标按键全局触发服务，基于 MouseKeyHook（Gma.System.MouseKeyHook）。
/// 相比手搓 WH_MOUSE_LL：
///   - 库内部已裁剪掉高频的 Move/Wheel 事件，只订阅需要的按键，几乎无性能损耗
///   - 自带按钮语义（Middle / XButton1 / XButton2），不用自己解析 MSLLHOOKSTRUCT
///   - 与其它低级钩子天然共存（系统按钩子链顺序调用）
/// </summary>
public sealed class MouseTriggerService : IDisposable
{
    private IKeyboardMouseEvents? _hook;
    private MouseTriggerButtons _watched = MouseTriggerButtons.None;
    private DateTime _lastFiredAt = DateTime.MinValue;

    /// <summary>防抖窗口：避免双击/连点重复触发。</summary>
    public int DebounceMs { get; set; } = 250;

    /// <summary>匹配到配置的鼠标键时触发（已在 UI 线程）。</summary>
    public event Action? Triggered;

    public bool IsRunning => _hook is not null;

    /// <summary>
    /// 启动监听。buttons 为 None 时直接停止。
    /// 必须在 UI 线程调用（库内部依赖消息循环）。
    /// </summary>
    public void Start(MouseTriggerButtons buttons)
    {
        Stop();
        _watched = buttons & (MouseTriggerButtons.Middle | MouseTriggerButtons.XButton1 | MouseTriggerButtons.XButton2);

        if (_watched == MouseTriggerButtons.None)
            return;

        _hook = Hook.GlobalEvents();
        _hook.MouseDownExt += OnMouseDown;
    }

    public void Stop()
    {
        if (_hook is null)
            return;

        _hook.MouseDownExt -= OnMouseDown;
        _hook.Dispose();
        _hook = null;
        _watched = MouseTriggerButtons.None;
    }

    private void OnMouseDown(object? sender, MouseEventExtArgs e)
    {
        if (!Matches(e.Button))
            return;

        // 防抖
        var now = DateTime.UtcNow;
        if ((now - _lastFiredAt).TotalMilliseconds < DebounceMs)
            return;
        _lastFiredAt = now;

        e.Handled = false; // 不吞掉事件，原程序仍能收到中键/侧键
        Debug.WriteLine($"[MouseTrigger] {e.Button} at ({e.X},{e.Y})");
        Triggered?.Invoke();
    }

    private bool Matches(MouseButtons button) => button switch
    {
        MouseButtons.Middle => _watched.HasFlag(MouseTriggerButtons.Middle),
        MouseButtons.XButton1 => _watched.HasFlag(MouseTriggerButtons.XButton1),
        MouseButtons.XButton2 => _watched.HasFlag(MouseTriggerButtons.XButton2),
        _ => false,
    };

    public void Dispose() => Stop();
}
