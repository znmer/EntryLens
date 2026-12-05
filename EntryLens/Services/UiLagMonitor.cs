using System.Diagnostics;
using System.Windows.Threading;
using Serilog;

namespace EntryLens.Services;

/// <summary>
/// UI 线程停顿监测（常驻，开销极小）。
///
/// 每 100ms 心跳一次；实际迟到超过 120ms 就写一条日志，并带上"当时在干什么"的阶段名。
/// 目的是让"卡顿"这种事变成可查的证据，而不是靠感觉猜：
///   - 如果日志显示停顿发生在「弹窗显示」，说明是窗口创建/分层窗口开销
///   - 发生在「流式渲染」，说明是单次重排过重（间隔自适应会兜住）
///   - 发生在「取词」「识别」，说明有同步调用跑到了 UI 线程上
///
/// 阈值 120ms：弹窗显示（约 100~150ms）、单次重排（40~70ms）都能被区分出来，
/// 又不会把无感的抖动记满日志。
/// </summary>
public static class UiLagMonitor
{
    private const int IntervalMs = 100;
    private const double ThresholdMs = 120;

    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static DispatcherTimer? _timer;
    private static long _lastTick;

    /// <summary>当前阶段（日志里用来定位卡在哪一步）。写字符串是原子的，钩子线程也可以写。</summary>
    public static volatile string Stage = "启动";

    /// <summary>测量用：最近一次记录的停顿毫秒数（自检读它判断有没有卡）。</summary>
    public static double LastLagMs { get; private set; }

    public static int LagCount { get; private set; }

    public static void Start(Dispatcher dispatcher)
    {
        if (_timer is not null)
            return;

        _lastTick = Clock.ElapsedMilliseconds;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(IntervalMs), DispatcherPriority.Normal, (_, _) => Tick(), dispatcher);
        _timer.Start();
    }

    public static void ResetCounters()
    {
        LagCount = 0;
        LastLagMs = 0;
        _lastTick = Clock.ElapsedMilliseconds;
    }

    private static void Tick()
    {
        var now = Clock.ElapsedMilliseconds;
        var late = now - _lastTick - IntervalMs;
        _lastTick = now;

        if (late <= ThresholdMs)
            return;

        LagCount++;
        LastLagMs = late;
        Log.Warning("界面线程停顿 {Late}ms（阶段：{Stage}）", late, Stage);
    }
}
