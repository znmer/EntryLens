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
///
/// 0.11.4 起：触发键会被钩子**吞掉**（不只监听）。
/// 原因：用户选中文本后把鼠标移到选区外再按侧键/中键时，这次按下会被目标程序当成一次普通点击——
/// 浏览器/Electron 在空白处 mousedown 会清掉选区（XButton2 还可能直接触发「前进」导航），
/// 等我们 100~300ms 后去读 UIA 或发 Ctrl+C，文本已经不在了，只能退化成截图。
/// 在钩子里直接丢弃这个按键，目标程序什么都收不到，选区和焦点原样保留。
/// 代价是这些键在目标程序里的原有功能（中键自动滚动/中键粘贴、侧键前进后退）一并失效——界面上已说明。
/// </summary>
public sealed class MouseTriggerService : IDisposable
{
    private readonly GlobalMouseHookService _hook;
    private readonly FullScreenGuard _fullScreen;
    private MouseTriggerButtons _watched = MouseTriggerButtons.None;
    private DateTime _lastFiredAt = DateTime.MinValue;

    public MouseTriggerService(GlobalMouseHookService hook, FullScreenGuard fullScreen)
    {
        _hook = hook;
        _fullScreen = fullScreen;
    }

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

        // 触发键在钩子里被吞掉；全屏挂起时钩子会把按键原样放行
        _hook.SwallowMask = (MouseSwallowMask)(int)wanted;
        _hook.SwallowSuspended = () => _fullScreen.ShouldSuspend;

        _hook.Start();
        Log.Information("鼠标触发已启用：{Buttons}（按键已被拦截，不再传给目标程序）", wanted);
    }

    public void Stop()
    {
        if (_watched == MouseTriggerButtons.None)
            return;

        _hook.ButtonDown -= OnButtonDown;
        _hook.SwallowMask = MouseSwallowMask.None;
        _watched = MouseTriggerButtons.None;
    }

    /// <summary>钩子线程回调：只做筛选与防抖，然后切回 UI 线程触发取词。</summary>
    private void OnButtonDown(GlobalMouseButton button, int x, int y)
    {
        // 全屏（游戏/视频/演示）时按用户设置暂停：既不取词，也不拦截按键
        if (_fullScreen.ShouldSuspend)
            return;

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
