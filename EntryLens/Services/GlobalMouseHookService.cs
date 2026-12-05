using System.Runtime.InteropServices;
using Serilog;

namespace EntryLens.Services;

/// <summary>全局鼠标钩子关注的按键。</summary>
public enum GlobalMouseButton
{
    Left,
    Middle,
    XButton1,
    XButton2,
}

/// <summary>
/// 需要被钩子「吃掉」的按键位标志（不传给目标程序）。
/// 与 <c>MouseTriggerButtons</c> 的位值一致，便于直接换算。
/// </summary>
[Flags]
public enum MouseSwallowMask
{
    None = 0,
    Middle = 1,
    XButton1 = 2,
    XButton2 = 4,
}

/// <summary>
/// 全局鼠标钩子（WH_MOUSE_LL），**跑在自己的线程上**。
///
/// 为什么要独立线程：低级鼠标钩子的回调是由「安装它的那个线程」执行的，
/// 并且是同步调用——系统每产生一个鼠标事件，都要等这个回调返回才能继续分发输入。
/// 如果把它装在 WPF 的 UI 线程上，那么 UI 线程只要一忙（比如弹窗流式重排 20~45ms），
/// 整个系统的鼠标都会跟着卡：表现为"按完快捷键后一段一段地卡"。
///
/// 因此这里单开一个线程 + 自己的消息循环，回调里只做最轻的解析然后立刻返回，
/// 需要操作窗口的消费者自己 Dispatcher.BeginInvoke 回 UI 线程。
/// </summary>
public sealed class GlobalMouseHookService : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_MBUTTONDOWN = 0x0207;
    private const int WM_MBUTTONUP = 0x0208;
    private const int WM_MBUTTONDBLCLK = 0x0209;
    private const int WM_XBUTTONDOWN = 0x020B;
    private const int WM_XBUTTONUP = 0x020C;
    private const int WM_XBUTTONDBLCLK = 0x020D;
    private const uint WM_QUIT = 0x0012;

    private readonly object _gate = new();
    private Thread? _thread;
    private uint _threadId;
    private nint _hook;
    private LowLevelMouseProc? _proc;
    private volatile bool _stopping;
    private int _swallowMask;   // MouseSwallowMask，用 Volatile 读写（钩子线程读）

    /// <summary>
    /// 鼠标按下（钩子线程上同步触发，必须立刻返回；要碰窗口请自己切回 UI 线程）。
    /// 参数为屏幕物理像素坐标。
    /// </summary>
    public event Action<GlobalMouseButton, int, int>? ButtonDown;

    /// <summary>
    /// 这些键的按下/抬起/双击都不再传给目标程序（返回 1 直接丢弃）。
    /// 用于「鼠标触发取词」：目标程序收不到这次点击，选区和焦点就不会被清掉。
    /// 注意这是真正意义上的拦截——中键的自动滚动/粘贴、侧键的前进后退会一并失效。
    /// </summary>
    public MouseSwallowMask SwallowMask
    {
        get => (MouseSwallowMask)Volatile.Read(ref _swallowMask);
        set => Volatile.Write(ref _swallowMask, (int)value);
    }

    /// <summary>
    /// 返回 true 时暂停拦截（把按键原样还给目标程序）。在钩子线程上调用，必须极快且不抛异常。
    /// 只影响「吞键」，不影响 <see cref="ButtonDown"/> 事件分发。
    /// </summary>
    public Func<bool>? SwallowSuspended { get; set; }

    public bool IsRunning => _hook != 0;

    /// <summary>启动钩子线程（幂等）。失败只写日志，不影响主流程。</summary>
    public bool Start()
    {
        lock (_gate)
        {
            if (_hook != 0)
                return true;

            if (_thread is { IsAlive: true })
                return false;

            _stopping = false;
            var ready = new ManualResetEventSlim(false);
            _thread = new Thread(() => HookThreadProc(ready))
            {
                IsBackground = true,
                Name = "EntryLens.MouseHook",
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();

            // 等钩子装好再返回，避免"刚启动就点了一下却没关弹窗"
            ready.Wait(TimeSpan.FromSeconds(2));
            return _hook != 0;
        }
    }

    /// <summary>停掉钩子线程（幂等）。</summary>
    public void Stop()
    {
        lock (_gate)
        {
            if (_thread is null)
                return;

            _stopping = true;
            if (_threadId != 0)
                PostThreadMessage(_threadId, WM_QUIT, 0, 0);

            try
            {
                _thread.Join(TimeSpan.FromMilliseconds(800));
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "停止鼠标钩子线程时出现异常");
            }

            _thread = null;
            _threadId = 0;
            _hook = 0;
            _proc = null;
        }
    }

    private void HookThreadProc(ManualResetEventSlim ready)
    {
        try
        {
            _threadId = GetCurrentThreadId();
            _proc = HookProc;
            _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);

            if (_hook == 0)
            {
                Log.Warning("全局鼠标钩子安装失败（Win32 错误 {Code}），点击外部关闭将退化为不生效",
                    Marshal.GetLastWin32Error());
                ready.Set();
                return;
            }

            Log.Information("全局鼠标钩子已安装：线程={ThreadId}（独立于 UI 线程）", _threadId);
            ready.Set();

            // 低级钩子要求安装线程持续抽消息，否则系统会直接跳过它
            while (!_stopping && GetMessage(out var msg, 0, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "鼠标钩子线程异常退出");
            ready.Set();
        }
        finally
        {
            if (_hook != 0)
            {
                UnhookWindowsHookEx(_hook);
                _hook = 0;
                Log.Information("全局鼠标钩子已卸载");
            }
        }
    }

    private nint HookProc(int nCode, nint wParam, nint lParam)
    {
        // 回调在钩子线程上同步执行：只解析、只抛事件，绝不做窗口操作或 IO
        if (nCode < 0)
            return CallNextHookEx(0, nCode, wParam, lParam);

        var info = Marshal.PtrToStructure<MsllHookStruct>(lParam);
        if (!TryParse((uint)wParam, info.mouseData, out var button, out var isDown))
            return CallNextHookEx(0, nCode, wParam, lParam);

        // ① 只通知「按下」（订阅方自己做过防抖与线程切换）
        if (isDown && ButtonDown is { } handler)
        {
            try
            {
                handler(button, info.pt.X, info.pt.Y);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "鼠标钩子回调异常（已忽略）");
            }
        }

        // ② 需要拦截的键：按下/抬起/双击全部吞掉。
        //    只吞 DOWN 会留下一个孤立的 UP，Chromium 这类状态机偶尔会因此出错。
        if (ShouldSwallow(button))
            return 1;

        return CallNextHookEx(0, nCode, wParam, lParam);
    }

    /// <summary>该键是否在拦截名单里（且当前没有被挂起）。</summary>
    private bool ShouldSwallow(GlobalMouseButton button)
    {
        var wanted = button switch
        {
            GlobalMouseButton.Middle => MouseSwallowMask.Middle,
            GlobalMouseButton.XButton1 => MouseSwallowMask.XButton1,
            GlobalMouseButton.XButton2 => MouseSwallowMask.XButton2,
            _ => MouseSwallowMask.None,
        };

        if (wanted == MouseSwallowMask.None || (SwallowMask & wanted) == 0)
            return false;

        // 挂起（全屏游戏/演示）时把按键完整还给目标程序
        try
        {
            return SwallowSuspended?.Invoke() != true;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>把鼠标消息拆成「哪个键 + 是按下还是抬起」，不认识的返回 false。</summary>
    private static bool TryParse(uint message, uint mouseData, out GlobalMouseButton button, out bool isDown)
    {
        button = GlobalMouseButton.Left;
        isDown = false;

        switch (message)
        {
            case WM_LBUTTONDOWN:
            case WM_LBUTTONUP:
            case WM_LBUTTONDBLCLK:
                button = GlobalMouseButton.Left;
                break;

            case WM_MBUTTONDOWN:
            case WM_MBUTTONUP:
            case WM_MBUTTONDBLCLK:
                button = GlobalMouseButton.Middle;
                break;

            case WM_XBUTTONDOWN:
            case WM_XBUTTONUP:
            case WM_XBUTTONDBLCLK:
                button = ((mouseData >> 16) & 0xFFFF) == 1
                    ? GlobalMouseButton.XButton1
                    : GlobalMouseButton.XButton2;
                break;

            default:
                return false;
        }

        isDown = message is WM_LBUTTONDOWN or WM_MBUTTONDOWN or WM_XBUTTONDOWN;
        return true;
    }

    public void Dispose() => Stop();

    // ================= 原生 =================

    private delegate nint LowLevelMouseProc(int nCode, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MsllHookStruct
    {
        public Point pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint hwnd;
        public uint message;
        public nint wParam;
        public nint lParam;
        public uint time;
        public int ptX;
        public int ptY;
        public uint lPrivate;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, nint hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hhk);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? lpModuleName);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern int GetMessage(out Msg lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessage(ref Msg lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(uint idThread, uint msg, nint wParam, nint lParam);
}
