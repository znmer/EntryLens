using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;

namespace TermQueryTool.Hooks;

/// <summary>
/// 定义全局鼠标拖动监听的生命周期与事件。
/// 移用自 STranslate（MIT），P/Invoke 改为原生手写（去 CsWin32 生成依赖）。
/// </summary>
public interface IMouseHookService : IDisposable
{
    event EventHandler<Point>? SelectionStarted;
    event EventHandler<MouseSelectionCompletedEventArgs>? SelectionCompleted;
    bool IsRunning { get; }
    bool Start();
    void Stop();
}

/// <summary>
/// 描述一次全局鼠标文本选中操作。
/// </summary>
public sealed record MouseSelectionCompletedEventArgs(Point ScreenPoint);

/// <summary>
/// 在专用消息线程中监听全局鼠标选词手势（WH_MOUSE_LL）。
/// 移用自 STranslate（MIT），P/Invoke 改为原生手写。
/// </summary>
public sealed class MouseHookService : IMouseHookService
{
    private static readonly TimeSpan ThreadTransitionTimeout = TimeSpan.FromSeconds(2);

    private delegate nint LowLevelMouseProc(int nCode, nint wParam, nint lParam);

    private readonly object _stateLock = new();
    private readonly object _eventDispatchLock = new();

    private Task _eventDispatchTask = Task.CompletedTask;
    private Thread? _hookThread;
    private ManualResetEventSlim? _startupCompleted;
    private nint _hookHandle;
    private LowLevelMouseProc? _hookProc;
    private MouseSelectionGestureDetector? _gestureDetector;
    private nint _iBeamCursor;
    private uint _hookThreadId;
    private bool _startupSucceeded;
    private bool _disposed;

    public event EventHandler<Point>? SelectionStarted;
    public event EventHandler<MouseSelectionCompletedEventArgs>? SelectionCompleted;

    public bool IsRunning
    {
        get { lock (_stateLock) return _hookThread is { IsAlive: true } && _startupSucceeded; }
    }

    public bool Start()
    {
        ManualResetEventSlim startupCompleted;
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_hookThread is { IsAlive: true })
            {
                startupCompleted = _startupCompleted!;
            }
            else
            {
                _startupSucceeded = false;
                _startupCompleted?.Dispose();
                startupCompleted = new ManualResetEventSlim();
                _startupCompleted = startupCompleted;
                _hookThread = new Thread(RunHookThread)
                {
                    IsBackground = true,
                    Name = "TermQueryTool.MouseHook"
                };
                _hookThread.Start();
            }
        }

        if (!startupCompleted.Wait(ThreadTransitionTimeout))
        {
            Debug.WriteLine("Timed out while starting the global mouse hook thread.");
            Stop();
            return false;
        }

        lock (_stateLock) return _startupSucceeded;
    }

    public void Stop()
    {
        Thread? hookThread;
        uint hookThreadId;
        lock (_stateLock)
        {
            hookThread = _hookThread;
            hookThreadId = _hookThreadId;
        }

        if (hookThread is null)
            return;

        if (hookThreadId != 0)
            PostThreadMessage(hookThreadId, Win32.WM_QUIT, 0, 0);

        if (hookThread != Thread.CurrentThread && !hookThread.Join(ThreadTransitionTimeout))
            Debug.WriteLine("Timed out while stopping the global mouse hook thread.");

        lock (_stateLock)
        {
            if (_hookThread == hookThread && !hookThread.IsAlive)
            {
                _hookThread = null;
                _hookThreadId = 0;
                _startupSucceeded = false;
            }
        }
    }

    private void RunHookThread()
    {
        try
        {
            _hookThreadId = GetCurrentThreadId();
            PeekMessage(out _, 0, 0, 0, 0 /* PM_NOREMOVE */);

            var horizontalThreshold = Math.Max(1, GetSystemMetrics(0x4C /* SM_CXDRAG */));
            var verticalThreshold = Math.Max(1, GetSystemMetrics(0x4D /* SM_CYDRAG */));
            var doubleClickWidth = Math.Max(1, GetSystemMetrics(0x24 /* SM_CXDOUBLECLK */));
            var doubleClickHeight = Math.Max(1, GetSystemMetrics(0x25 /* SM_CYDOUBLECLK */));

            _gestureDetector = new MouseSelectionGestureDetector(
                horizontalThreshold, verticalThreshold,
                doubleClickWidth, doubleClickHeight,
                GetDoubleClickTime());

            _iBeamCursor = LoadCursor(0, Win32.IDC_IBEAM);
            _hookProc = HookCallback;

            using var process = Process.GetCurrentProcess();
            var moduleHandle = GetModuleHandle(process.MainModule?.ModuleName);

            _hookHandle = SetWindowsHookEx(Win32.WH_MOUSE_LL, _hookProc, moduleHandle, 0);
            _startupSucceeded = _hookHandle != 0;

            if (!_startupSucceeded)
            {
                Debug.WriteLine($"Failed to install global mouse hook. Error code: {Marshal.GetLastWin32Error()}");
                return;
            }

            _startupCompleted?.Set();
            Debug.WriteLine($"Global mouse hook started on dedicated thread {_hookThreadId}.");

            while (GetMessage(out var msg, 0, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Global mouse hook thread crashed: {ex}");
        }
        finally
        {
            _startupCompleted?.Set();
            if (_hookHandle != 0)
            {
                UnhookWindowsHookEx(_hookHandle);
                _hookHandle = 0;
            }
            _hookProc = null;
            _gestureDetector = null;
            _iBeamCursor = 0;

            lock (_stateLock)
            {
                _startupSucceeded = false;
                _hookThreadId = 0;
            }

            Debug.WriteLine("Global mouse hook stopped.");
        }
    }

    private nint HookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode < 0 || _gestureDetector is null)
            return CallNextHookEx(0, nCode, wParam, lParam);

        var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
        var point = new Point(data.pt.X, data.pt.Y);
        var message = (uint)wParam;

        if (message == Win32.WM_LBUTTONDOWN)
        {
            _gestureDetector.OnLeftButtonDown(point, data.time, IsIBeamCursor());
            QueueEvent(() => SelectionStarted?.Invoke(this, point));
        }
        else if (message == Win32.WM_MOUSEMOVE)
        {
            if (_gestureDetector.IsTracking)
                _gestureDetector.OnMouseMove(point, IsIBeamCursor());
        }
        else if (message == Win32.WM_LBUTTONUP && _gestureDetector.TryComplete(point, IsIBeamCursor(), out var completedPoint))
        {
            var args = new MouseSelectionCompletedEventArgs(completedPoint);
            QueueEvent(() => SelectionCompleted?.Invoke(this, args));
        }

        return CallNextHookEx(0, nCode, wParam, lParam);
    }

    private bool IsIBeamCursor()
    {
        var cursorInfo = new CURSORINFO { cbSize = (uint)Marshal.SizeOf<CURSORINFO>() };
        return GetCursorInfo(ref cursorInfo) && cursorInfo.hCursor == _iBeamCursor;
    }

    private void QueueEvent(Action callback)
    {
        lock (_eventDispatchLock)
        {
            _eventDispatchTask = _eventDispatchTask.ContinueWith(
                _ => InvokeEventHandler(callback),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }
    }

    private void InvokeEventHandler(Action callback)
    {
        try
        {
            callback();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unhandled error in global mouse hook event handler: {ex}");
        }
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        Stop();
        try
        {
            _eventDispatchTask.Wait(ThreadTransitionTimeout);
        }
        catch (AggregateException ex)
        {
            Debug.WriteLine($"Ignored error while draining global mouse hook events: {ex}");
        }

        lock (_stateLock)
        {
            if (_hookThread is not { IsAlive: true })
            {
                _startupCompleted?.Dispose();
                _startupCompleted = null;
            }
        }
    }

    #region P/Invoke

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, nint hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hhk);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(uint idThread, uint msg, nint wParam, nint lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint LoadCursor(nint hInstance, int lpCursorName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorInfo(ref CURSORINFO pci);

    #endregion
}

/// <summary>
/// 识别一次全局鼠标文本选中操作：拖拽（带 IBeam 光标）或双击。
/// 移用自 STranslate（MIT），仅改命名空间。
/// </summary>
internal sealed class MouseSelectionGestureDetector(
    int horizontalThreshold, int verticalThreshold,
    int doubleClickWidth, int doubleClickHeight,
    uint doubleClickTime)
{
    private Point _startPoint;
    private uint _startTime;
    private Point _firstClickPoint;
    private uint _firstClickTime;
    private bool _isLeftButtonDown;
    private bool _isDragging;
    private bool _hasSeenIBeam;
    private bool _hasPendingClick;
    private bool _isPotentialSecondClick;

    internal bool IsTracking => _isLeftButtonDown;

    internal void OnLeftButtonDown(Point point, uint timestamp, bool isIBeam)
    {
        _startPoint = point;
        _startTime = timestamp;
        _isLeftButtonDown = true;
        _isDragging = false;
        _hasSeenIBeam = isIBeam;
        _isPotentialSecondClick = IsWithinDoubleClickBounds(point, timestamp);
    }

    internal void OnMouseMove(Point point, bool isIBeam)
    {
        if (!_isLeftButtonDown)
            return;

        _hasSeenIBeam |= isIBeam;
        if (!_isDragging)
        {
            _isDragging = Math.Abs(point.X - _startPoint.X) >= horizontalThreshold
                          || Math.Abs(point.Y - _startPoint.Y) >= verticalThreshold;
        }
    }

    internal bool TryComplete(Point point, bool isIBeam, out Point completedPoint)
    {
        completedPoint = point;
        if (!_isLeftButtonDown)
            return false;

        _hasSeenIBeam |= isIBeam;

        if (_isDragging)
        {
            var isTextDrag = _hasSeenIBeam;
            Reset();
            return isTextDrag;
        }

        if (_isPotentialSecondClick)
        {
            var isTextDoubleClick = _hasSeenIBeam;
            Reset();
            return isTextDoubleClick;
        }

        StorePendingClick();
        return false;
    }

    private void StorePendingClick()
    {
        _isLeftButtonDown = false;
        _isDragging = false;
        _isPotentialSecondClick = false;
        _hasPendingClick = _hasSeenIBeam;
        _hasSeenIBeam = false;

        if (!_hasPendingClick)
            return;

        _firstClickPoint = _startPoint;
        _firstClickTime = _startTime;
    }

    private bool IsWithinDoubleClickBounds(Point point, uint timestamp)
    {
        if (!_hasPendingClick || unchecked(timestamp - _firstClickTime) > doubleClickTime)
            return false;

        return Math.Abs(point.X - _firstClickPoint.X) * 2 <= doubleClickWidth
               && Math.Abs(point.Y - _firstClickPoint.Y) * 2 <= doubleClickHeight;
    }

    internal void Reset()
    {
        _isLeftButtonDown = false;
        _isDragging = false;
        _hasSeenIBeam = false;
        _hasPendingClick = false;
        _isPotentialSecondClick = false;
    }
}
