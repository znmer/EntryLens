using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using Serilog;

namespace EntryLens.Services;

/// <summary>
/// 前台是否处于「全屏」——独占全屏游戏、全屏视频、演示模式。
///
/// 判定分两步，缺一不可：
/// 1. <c>SHQueryUserNotificationState</c>（系统自己判断「现在不适合弹通知」）为 BUSY / D3D_FULL_SCREEN / PRESENTATION_MODE；
/// 2. 前台窗口矩形确实盖住了它所在显示器的整个区域。
/// 只做第 1 步会把「无边框最大化」也算进来（系统对最小化任务栏的窗口同样报 BUSY），
/// 加上第 2 步才能区分「真全屏」和「只是个占满工作区的窗口」。
///
/// 这里只维护一个缓存布尔值：鼠标钩子在钩子线程里读它（纯字段读取，零成本），
/// 刷新由 UI 线程的 1.5 秒定时器做（一次 shell 调用，开销可忽略）。
/// </summary>
public sealed class FullScreenGuard : IDisposable
{
    private const int QUNS_BUSY = 2;
    private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
    private const int QUNS_PRESENTATION_MODE = 4;

    private const uint MONITOR_DEFAULTTONEAREST = 2;

    /// <summary>进入全屏需要连续命中的次数（1.5s × 2 ≈ 3s）。</summary>
    private const int EnterConfirmPolls = 2;

    private DispatcherTimer? _timer;
    private volatile bool _isFullScreen;
    private volatile bool _whitelisted;
    private volatile bool _pauseEnabled;
    private int _hits;

    /// <summary>白名单（exe 全路径，忽略大小写）。整体替换而不是增删，钩子线程读到的永远是一份完整快照。</summary>
    private volatile HashSet<string> _whitelist = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>前台是否全屏（缓存值，最多 1.5 秒滞后）。只描述事实，不管要不要暂停。</summary>
    public bool IsFullScreen => _isFullScreen;

    /// <summary>用户是否开启了「全屏时暂停」（来自配置）。</summary>
    public bool PauseEnabled
    {
        get => _pauseEnabled;
        set => _pauseEnabled = value;
    }

    /// <summary>此刻是否应当挂起触发：全屏、开着暂停、且这个程序不在白名单里。</summary>
    public bool ShouldSuspend => _pauseEnabled && _isFullScreen && !_whitelisted;

    /// <summary>更新白名单并立刻重判一次（刚把当前全屏程序加进来时，按键应当马上恢复）。</summary>
    public void SetWhitelist(IEnumerable<string> paths)
    {
        _whitelist = new HashSet<string>(
            paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()),
            StringComparer.OrdinalIgnoreCase);

        // 还没 Start 过就没有缓存值可刷新，等第一次 Refresh 自然生效
        if (_timer is not null)
            Refresh();
    }

    /// <summary>全屏状态发生变化（在 UI 线程触发）。</summary>
    public event Action? Changed;

    /// <summary>开始监听（幂等）。</summary>
    public void Start()
    {
        if (_timer != null)
            return;

        Refresh();

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1500),
        };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
    }

    public void Stop()
    {
        _timer?.Stop();
        _timer = null;
    }

    private void Refresh()
    {
        bool detected;
        var whitelisted = false;
        try
        {
            detected = DetectFullScreen(out whitelisted);
        }
        catch (Exception ex)
        {
            // 检测失败一律当作「不是全屏」：宁可多响应一次，也不要让快捷键莫名失灵
            Log.Debug(ex, "全屏检测失败");
            detected = false;
        }

        // 非对称判定：进入要连续命中，退出立刻生效。
        // 截图/录屏工具的覆盖窗、全屏弹层、切桌面时的动画都会短暂遮满整屏，
        // 一次命中就注销热键会让用户觉得「快捷键莫名其妙失灵了一下」；
        // 而这类窗口通常撑不过两轮轮询，要求连续命中即可滤掉。
        _hits = detected ? Math.Min(_hits + 1, EnterConfirmPolls) : 0;
        var value = _hits >= EnterConfirmPolls;

        // 没进全屏时「在不在白名单」没有意义，清掉避免残留
        var inWhitelist = value && whitelisted;

        if (value == _isFullScreen && inWhitelist == _whitelisted)
            return;

        _isFullScreen = value;
        _whitelisted = inWhitelist;

        Log.Information(
            !value ? "前台退出全屏"
            : inWhitelist ? "前台进入全屏，该程序在白名单里，快捷键保持可用"
            : "前台进入全屏，触发将按设置暂停");

        Changed?.Invoke();
    }

    private bool DetectFullScreen(out bool whitelisted)
    {
        whitelisted = false;

        if (SHQueryUserNotificationState(out var state) != 0)
            return false;

        if (state is not (QUNS_BUSY or QUNS_RUNNING_D3D_FULL_SCREEN or QUNS_PRESENTATION_MODE))
            return false;

        var hwnd = GetForegroundWindow();
        if (hwnd == 0)
            return false;

        // 自己进程的全屏窗口不算：截图框选窗本身铺满整屏，
        // 若把它当成「全屏程序」，截图期间热键会被注销、退出后还要等一轮轮询才恢复。
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == (uint)Environment.ProcessId)
            return false;

        if (!GetWindowRect(hwnd, out var win))
            return false;

        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == 0)
            return false;

        // 结构体调用前必须填 cbSize，否则 GetMonitorInfo 直接失败
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info))
            return false;

        var bounds = info.rcMonitor;
        if (!(win.left <= bounds.left
              && win.top <= bounds.top
              && win.right >= bounds.right
              && win.bottom >= bounds.bottom))
            return false;

        // 只有真全屏时才去查进程路径：取路径要 OpenProcess，比矩形判断贵
        var path = GetProcessPath(pid);
        whitelisted = path is not null && _whitelist.Contains(path);
        return true;
    }

    /// <summary>前台窗口所属进程的 exe 全路径；拿不到（权限不足、进程已退出）返回 null。</summary>
    private static string? GetProcessPath(uint pid)
    {
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == 0)
            return null;

        try
        {
            var buffer = new StringBuilder(1024);
            var length = (uint)buffer.Capacity;

            if (!QueryFullProcessImageName(handle, 0, buffer, ref length) || length == 0)
                return null;

            return buffer.ToString(0, (int)length);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public void Dispose() => Stop();

    // ================= 原生 =================

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFO lpmi);

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(nint hProcess, int dwFlags,
        StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);
}
