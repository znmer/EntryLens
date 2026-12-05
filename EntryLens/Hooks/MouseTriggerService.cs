using Serilog;
using EntryLens.Services;

namespace EntryLens.Hooks;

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
/// 鼠标按键全局触发服务。
///
/// 0.11.3 起复用 <see cref="GlobalMouseHookService"/>：钩子跑在独立线程上，不直连 UI 线程。
/// 早先用 MouseKeyHook 的 <c>Hook.GlobalEvents()</c> 会**在 UI 线程上**装全局鼠标+键盘钩子，
/// 低级钩子的回调由安装线程同步执行，于是 UI 线程一忙（例如弹窗流式重排 20~45ms），
/// 整个系统的鼠标输入都会被拖着卡一下——表现就是「按完快捷键后一段一段卡」。
/// </summary>
public sealed class MouseTriggerService : IDisposable
{
    private readonly GlobalMouseHookService _hook;
    private MouseTriggerButtons _watched = MouseTriggerButtons.None;
    private DateTime _lastFiredAt = DateTime.MinValue;

    public MouseTriggerService(GlobalMouseHookService hook) => _hook = hook;

    /// <summary>防抖窗口：避免双击/连点重复触发。</summary>
    public int DebounceMs { get; set; } = 250;

    /// <summary>匹配到配置的鼠标键时触发（已在 UI 线程）。</summary>
    public event Action? Triggered;

    public bool IsRunning => _watched != MouseTriggerButtons.None && _hook.IsRunning;

    /// <summary>
    /// 启动监听。buttons 为 None 时停止本服务（钩子本身可能还被"点外部关闭"用着，不强行卸载）。
    /// </summary>
    public void Start(MouseTriggerButtons buttons)
    {
        var wanted = buttons & (MouseTriggerButtons.Middle | MouseTriggerButtons.XButton1 | MouseTriggerButtons.XButton2);

        if (wanted == MouseTriggerButtons.None)
        {
            Stop();
            return;
        }

        if (_watched == MouseTriggerButtons.None)
            _hook.ButtonDown += OnButtonDown;

        _watched = wanted;
        _hook.Start();
        Log.Information("鼠标触发已启用：{Buttons}", wanted);
    }

    public void Stop()
    {
        if (_watched == MouseTriggerButtons.None)
            return;

        _hook.ButtonDown -= OnButtonDown;
        _watched = MouseTriggerButtons.None;
    }

    /// <summary>钩子线程回调：只做筛选与防抖，然后切回 UI 线程触发取词。</summary>
    private void OnButtonDown(GlobalMouseButton button, int x, int y)
    {
        var wanted = button switch
        {
            GlobalMouseButton.Middle => MouseTriggerButtons.Middle,
            GlobalMouseButton.XButton1 => MouseTriggerButtons.XButton1,
            GlobalMouseButton.XButton2 => MouseTriggerButtons.XButton2,
            _ => MouseTriggerButtons.None,
        };

        if (wanted == MouseTriggerButtons.None || (_watched & wanted) == 0)
            return;

        var now = DateTime.UtcNow;
        if ((now - _lastFiredAt).TotalMilliseconds < DebounceMs)
            return;
        _lastFiredAt = now;

        // 钩子线程不能碰窗口/Dispatcher 相关的东西，切回 UI 线程再跑取词编排
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        dispatcher?.BeginInvoke(new Action(() => Triggered?.Invoke()));
    }

    public void Dispose() => Stop();
}
