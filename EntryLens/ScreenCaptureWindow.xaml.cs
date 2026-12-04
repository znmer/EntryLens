using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Serilog;
using DrawingBitmap = System.Drawing.Bitmap;
using DrawingGraphics = System.Drawing.Graphics;
using DrawingSize = System.Drawing.Size;

namespace EntryLens;

/// <summary>
/// 全屏截图框选窗口：拖拽框选区域 → 截图。Esc / 右键取消。
///
/// 坐标约定（这是之前出问题的根源，务必保持）：
/// - 窗口铺满"虚拟屏幕"（含所有显示器），物理像素边界由 GetSystemMetrics 取得
/// - 因为 WPF 的 Left/Top/Width/Height 是 DIP，所以物理像素要除以当前 DPI 缩放比
/// - 框选结束后用 PointToScreen 把窗口内 DIP 点直接换成屏幕物理像素，不手算 scale
/// </summary>
public partial class ScreenCaptureWindow : Window
{
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    private Point _start;
    private bool _dragging;
    private bool _completed;

    /// <summary>虚拟屏幕的物理像素原点与 DPI 缩放（提示条定位要用）。</summary>
    private double _virtualPhysX;
    private double _virtualPhysY;
    private double _dpiScale = 1.0;

    /// <summary>提示条当前所在的显示器（多屏时跟随光标切换）。</summary>
    private System.Windows.Forms.Screen? _hintScreen;

    /// <summary>顶部提示条的两段文案：待框选 / 框选中。</summary>
    private const string HintIdleSub = "松开鼠标识别 · 右键 / Esc 取消";
    private const string HintDraggingSub = "松开鼠标即开始识别 · 右键 / Esc 取消";

    /// <summary>
    /// 窗口显示时刻。用于吞掉「窗口刚弹出时系统补发的残留鼠标按下」——
    /// 否则会出现"一按快捷键就自己开始框选、随即框选过小结束"的现象。
    /// </summary>
    private DateTime _shownAt;

    private const int IgnoreMouseDownMs = 220;

    /// <summary>截图完成，参数为屏幕物理像素矩形。</summary>
    public event Action<ScreenRegion>? Captured;

    public ScreenCaptureWindow()
    {
        InitializeComponent();

        // 关键：不要用 WindowState=Maximized（与自定义尺寸冲突，透明窗口下可能整窗不可见）
        WindowState = WindowState.Normal;
        WindowStartupLocation = WindowStartupLocation.Manual;

        SourceInitialized += (_, _) => FitToVirtualScreen();
        Loaded += OnLoaded;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _shownAt = DateTime.UtcNow;

        // 确保能接收键盘（Esc）
        Activate();
        Focus();
        Keyboard.Focus(this);

        // 全透明遮罩下没有其它视觉元素，必须靠这条提示告诉用户「已进入截图识别」。
        // 先测量再定位，避免提示条被夹到窗口左上角。
        HintBar.Visibility = Visibility.Visible;
        PositionHintBar();

        Log.Information("截图框选窗口已显示：目标 {W}x{H} @ ({L},{T})，光标所在屏={Screen}",
            Width, Height, Left, Top, _hintScreen?.DeviceName ?? "未知");
    }

    /// <summary>
    /// 按虚拟屏幕（所有显示器）铺满窗口。
    /// 物理像素 → DIP：除以本窗口当前的 DPI 缩放比。
    /// </summary>
    private void FitToVirtualScreen()
    {
        try
        {
            int x = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int y = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int w = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            int h = GetSystemMetrics(SM_CYVIRTUALSCREEN);

            // 取窗口所在显示器的缩放比；兜底用 1.0
            var scale = 1.0;
            if (PresentationSource.FromVisual(this) is HwndSource src)
            {
                var dpi = VisualTreeHelperProxy.GetDpi(src.Handle);
                if (dpi > 0)
                    scale = dpi;
            }

            Left = x / scale;
            Top = y / scale;
            Width = w / scale;
            Height = h / scale;

            _virtualPhysX = x;
            _virtualPhysY = y;
            _dpiScale = scale;

            Log.Debug("虚拟屏幕：物理 {X},{Y} {W}x{H}；DPI 缩放 {Scale}；DIP 窗口 {L},{T} {WW}x{HH}",
                x, y, w, h, scale, Left, Top, Width, Height);
        }
        catch (Exception ex)
        {
            // 兜底：至少铺满主屏，保证用户能看到遮罩
            Log.Error(ex, "计算虚拟屏幕失败，回退为主屏");
            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.VirtualScreenWidth;
            Height = SystemParameters.VirtualScreenHeight;
        }
    }

    /// <summary>
    /// 把顶部提示条居中放在「光标所在显示器」的顶部（多屏时不会跑到另一块屏）。
    /// 窗口铺满整个虚拟屏幕，所以显示器物理坐标要先减去虚拟屏幕原点、再除以 DPI 换成 DIP。
    /// </summary>
    private void PositionHintBar(System.Windows.Forms.Screen? screen = null)
    {
        try
        {
            screen ??= System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
            _hintScreen = screen;

            HintBar.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = HintBar.DesiredSize;
            var wa = screen.WorkingArea;

            var left = (wa.Left - _virtualPhysX) / _dpiScale
                       + (wa.Width / _dpiScale - size.Width) / 2;
            var top = (wa.Top - _virtualPhysY) / _dpiScale + 20;

            left = Math.Clamp(left, 8, Math.Max(8, ActualWidth - size.Width - 8));
            top = Math.Clamp(top, 8, Math.Max(8, ActualHeight - size.Height - 8));

            HintBar.Margin = new Thickness(left, top, 0, 0);

            Log.Debug("截图提示条定位：屏幕={Screen} 工作区=({L},{T})-({R},{B}) → ({Left:F0},{Top:F0})",
                screen.DeviceName, wa.Left, wa.Top, wa.Right, wa.Bottom, left, top);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "截图提示条定位失败（保持默认位置）");
        }
    }

    /// <summary>鼠标在另一块显示器上移动时，把提示条搬过去。</summary>
    private void TrackScreenUnderCursor()
    {
        try
        {
            var screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
            if (_hintScreen is null || !string.Equals(screen.DeviceName, _hintScreen.DeviceName))
                PositionHintBar(screen);
        }
        catch
        {
            // 定位失败不影响框选
        }
    }

    private void Canvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 吞掉窗口刚显示时的残留按下事件（否则会立刻自己开始框选然后因过小而结束）
        if ((DateTime.UtcNow - _shownAt).TotalMilliseconds < IgnoreMouseDownMs)
        {
            Log.Debug("忽略弹出瞬间的鼠标按下（{Ms}ms）",
                (int)(DateTime.UtcNow - _shownAt).TotalMilliseconds);
            return;
        }

        _start = e.GetPosition(Canvas);
        _dragging = true;
        Canvas.CaptureMouse();
        SelectionRect.Visibility = Visibility.Visible;
        SizeHint.Visibility = Visibility.Visible;
        HintSubText.Text = HintDraggingSub;
        UpdateRect(_start, _start);

        Log.Debug("开始框选，起点 DIP ({X:F0},{Y:F0})", _start.X, _start.Y);
    }

    private void Canvas_MouseMove(object sender, MouseEventArgs e)
    {
        // 没在拖拽时也跟踪显示器，方便用户把光标移到副屏再开始框选
        TrackScreenUnderCursor();

        if (!_dragging)
            return;

        UpdateRect(_start, e.GetPosition(Canvas));
    }

    private void Canvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging)
            return;

        _dragging = false;
        Canvas.ReleaseMouseCapture();

        var end = e.GetPosition(Canvas);
        var rect = GetNormalizedRect(_start, end);

        // 太小视为误触：不关闭窗口，让用户重新框
        if (rect.Width < 8 || rect.Height < 8)
        {
            Log.Debug("框选过小被忽略：{W:F0}x{H:F0}", rect.Width, rect.Height);
            SelectionRect.Visibility = Visibility.Collapsed;
            SizeHint.Visibility = Visibility.Collapsed;
            HintSubText.Text = HintIdleSub;
            return;
        }

        var region = ToScreenRegion(rect);
        Log.Information("框选完成：DIP {W:F0}x{H:F0} → 屏幕物理 ({L},{T})-({R},{B})",
            rect.Width, rect.Height, region.Left, region.Top, region.Right, region.Bottom);

        Finish(region);
    }

    private void Canvas_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        Log.Information("右键取消截图");
        Finish(null);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Log.Information("Esc 取消截图");
            e.Handled = true;
            Finish(null);
        }
    }

    /// <summary>
    /// 结束框选：先隐藏窗口再截图，避免遮罩层被截进去。
    /// </summary>
    private void Finish(ScreenRegion? region)
    {
        if (_completed)
            return;
        _completed = true;

        Hide();

        if (region is null)
        {
            Close();
            return;
        }

        // 关键：等一帧让窗口真正从屏幕上消失，否则可能截到半透明遮罩
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                Captured?.Invoke(region);
            }
            finally
            {
                Close();
            }
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void UpdateRect(Point a, Point b)
    {
        var r = GetNormalizedRect(a, b);

        System.Windows.Controls.Canvas.SetLeft(SelectionRect, r.X);
        System.Windows.Controls.Canvas.SetTop(SelectionRect, r.Y);
        SelectionRect.Width = r.Width;
        SelectionRect.Height = r.Height;

        // 尺寸提示：放在选区右下角外侧
        SizeHintText.Text = $"{(int)r.Width} × {(int)r.Height}";
        SizeHint.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        var hintW = SizeHint.DesiredSize.Width;

        System.Windows.Controls.Canvas.SetLeft(SizeHint, r.Right + 6);
        System.Windows.Controls.Canvas.SetTop(SizeHint, r.Bottom + 6);

        // 靠近右边缘时翻到选区内侧
        if (r.Right + hintW + 12 > ActualWidth)
        {
            System.Windows.Controls.Canvas.SetLeft(SizeHint, Math.Max(0, r.Right - hintW - 6));
        }
    }

    private static System.Windows.Rect GetNormalizedRect(Point a, Point b)
    {
        return new System.Windows.Rect(
            Math.Min(a.X, b.X),
            Math.Min(a.Y, b.Y),
            Math.Abs(a.X - b.X),
            Math.Abs(a.Y - b.Y));
    }

    /// <summary>
    /// 窗口内 DIP 矩形 → 屏幕物理像素。
    /// 用 PointToScreen 让 WPF 自己处理 DPI，不手算缩放（手算会双重缩放）。
    /// </summary>
    private ScreenRegion ToScreenRegion(System.Windows.Rect dipRect)
    {
        var topLeft = Canvas.PointToScreen(new Point(dipRect.Left, dipRect.Top));
        var bottomRight = Canvas.PointToScreen(new Point(dipRect.Right, dipRect.Bottom));

        return new ScreenRegion(
            (int)Math.Round(topLeft.X),
            (int)Math.Round(topLeft.Y),
            (int)Math.Round(bottomRight.X),
            (int)Math.Round(bottomRight.Y));
    }
}

/// <summary>取窗口 DPI 缩放比的小工具（独立出来避免 XAML 命名冲突）。</summary>
internal static class VisualTreeHelperProxy
{
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    public static double GetDpi(nint hwnd)
    {
        try
        {
            var dpi = GetDpiForWindow(hwnd);
            return dpi == 0 ? 1.0 : dpi / 96.0;
        }
        catch
        {
            return 1.0;
        }
    }
}

/// <summary>屏幕选区（物理像素坐标）。</summary>
public sealed record ScreenRegion(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

/// <summary>
/// 截取指定屏幕区域并返回位图。
/// 用 GDI+ 的 CopyFromScreen：支持负坐标（副屏在主屏左侧/上方），
/// 比手工 GetDC(0) + BitBlt 少一半坑（后者只对主屏 DC 有效）。
/// </summary>
public static class ScreenCapture
{
    /// <summary>截取屏幕区域，返回 BitmapSource；失败抛异常（由调用方转成可读提示）。</summary>
    public static BitmapSource CaptureRegion(ScreenRegion region)
    {
        int width = region.Width;
        int height = region.Height;

        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(region), $"截图区域无效：{width}x{height}");

        using var bmp = new DrawingBitmap(
            width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);

        using (var g = DrawingGraphics.FromImage(bmp))
        {
            g.CopyFromScreen(
                region.Left, region.Top,
                0, 0,
                new DrawingSize(width, height),
                System.Drawing.CopyPixelOperation.SourceCopy);
        }

        // System.Drawing.Bitmap → WPF BitmapSource
        var handle = bmp.GetHbitmap();
        try
        {
            var source = Imaging.CreateBitmapSourceFromHBitmap(
                handle, nint.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            DeleteObject(handle);
        }
    }

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint hObject);
}

