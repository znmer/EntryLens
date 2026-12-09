using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Serilog;
using EntryLens.Helpers;
using EntryLens.Services;
using EntryLens.Services.Markdown;

namespace EntryLens;

/// <summary>
/// 不抢焦点的结果弹窗：划词后鼠标旁流式显示结果。
/// 关键点（项目书 4.4）：
/// - WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW：不抢焦点，原程序选区不消失
/// - SW_SHOWNOACTIVATE：显示但不激活
/// - 鼠标旁定位 + 边缘翻转 + 多屏
/// - 点击窗口外任意位置自动关闭（因 NOACTIVATE 不产生失活事件，用全局鼠标钩子判定）
/// - 顶部拖动区可拖动（手动跟随光标，不依赖激活态，DPI 由 GetDpiForWindow 换算）
/// - 右下角把手可缩放，尺寸记到 config.json
/// </summary>
public partial class ResultPopupWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    // 全局鼠标钩子（点击窗口外关闭）走 GlobalMouseHookService 的**独立线程**，
    // 绝不能在本窗口的 UI 线程上装 WH_MOUSE_LL：低级钩子回调由安装线程同步执行，
    // UI 忙一次（流式重排）全系统的鼠标就卡一次。
    private nint _hwnd;
    private bool _clickAwayHooked;

    // 拖动状态
    private bool _dragging;
    private POINT _dragOriginCursor;
    private double _dragOriginLeft;
    private double _dragOriginTop;

    // 编辑状态（不抢焦点窗口无法接收键盘，编辑时临时撤销 NOACTIVATE）
    private bool _editMode;

    // 回答内容：先攒原始 Markdown，再按帧率去抖渲染成 FlowDocument
    private readonly StringBuilder _answer = new();
    private DispatcherTimer? _renderTimer;
    private ScrollViewer? _answerScroll;

    private readonly AppSettings _settings;
    private readonly MarkdownThemeApplier _themes;
    private MarkdownTheme _theme;
    private ResourceDictionary? _palette;
    private readonly GlobalMouseHookService _mouseHook;

    /// <summary>所属弹窗栈（嵌套查询用）；单测/独立使用时为 null。</summary>
    public ResultPopupStack? Manager { get; set; }

    /// <summary>窗口是否已被关闭（关闭后流式追加要停止）。</summary>
    public bool IsClosed { get; private set; }

    /// <summary>本实例是否由备用槽复用而来（只用于日志/自检判断有没有真的省掉建窗）。</summary>
    internal bool IsReused { get; private set; }

    /// <summary>用户在弹窗里改完识别文本后要求重查。</summary>
    public event Action<string>? RetryRequested;

    public ResultPopupWindow(AppSettings settings, MarkdownThemeApplier themes, GlobalMouseHookService mouseHook)
    {
        _settings = settings;
        _themes = themes;
        _theme = themes.CurrentTheme;
        _mouseHook = mouseHook;

        InitializeComponent();

        // 主题画刷（顶栏、原文框、边框、按钮）先并进窗口资源，XAML 里的 DynamicResource 会立刻换色
        _palette = _theme.CreatePopupPalette();
        Resources.MergedDictionaries.Add(_palette);

        // Markdown 排版：以 MdXaml Compact 为基底，再叠主题的字体/颜色
        AnswerViewer.MarkdownStyle = _themes.GetDocumentStyle(_theme);

        // MdXaml 的 Compact 样式把正文/标题字号写死（正文12、H1 16、H2 14…），
        // 单独改 Viewer.FontSize 无效、直接改 Document.FontSize 又会让标题失去层级，
        // 所以用 FlowDocumentScrollViewer 自带的 Zoom 整体缩放。
        // 注意 Zoom 的单位是百分比（100 = 原大小，MinZoom/MaxZoom 默认 80~200），
        // 传 1.35 会被夹到 80（反而变小）——这里读用户设置（默认 135 = 放大 35%，正文≈16）。
        AnswerViewer.Zoom = Math.Clamp(_settings.PopupZoom, 80, 200);

        // 记住上次的窗口大小（用户拖过右下角把手）
        Width = Math.Clamp(_settings.PopupWidth, MinWidth, 900);
        Height = Math.Clamp(_settings.PopupHeight, MinHeight, 800);

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            // 追加 NOACTIVATE + TOOLWINDOW 扩展样式（不抢焦点、不出现在 Alt+Tab）
            var style = GetWindowLong(_hwnd, GWL_EXSTYLE);
            SetWindowLong(_hwnd, GWL_EXSTYLE, style | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        };
    }

    /// <summary>
    /// 预热：离屏 + 全透明地 Show 一次，把 XAML 解析、分层窗口创建、MdXaml 首次排版
    /// 这些一次性开销在启动空闲时付掉。
    /// 实测第一次弹窗要 173ms(创建) + 219ms(显示) + 176ms(首次重排)，不预热就会卡在第一次快捷键上。
    /// </summary>
    internal void Prewarm()
    {
        try
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -32000;
            Top = -32000;
            Opacity = 0;

            Show();

            AnswerViewer.Markdown =
                "## 预热\n\n正文 **加粗**、`行内代码`\n\n" +
                "| 列 | 值 |\n| --- | --- |\n| a | 1 |\n\n" +
                "```csharp\nvar x = 1;\n```\n";

            if (AnswerViewer.Document is { } doc)
            {
                doc.PagePadding = new Thickness(0);
                _themes.ApplyToDocument(doc, _theme);
            }

            UpdateLayout();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "弹窗预热失败（不影响使用）");
        }
        finally
        {
            try
            {
                // 不 Close：留一个已经建好 HWND / 分层窗口 / DWM 的实例给第一次查询复用，
                // 否则第一次 Show 还要再付 75~150ms。
                Hide();
                IsClosed = true;
            }
            catch
            {
                // 预热窗口藏不起来也无所谓
            }
        }
    }

    /// <summary>
    /// 复用前重置：把上一次查询留下的内容、主题、尺寸、缩放、编辑态全部还原。
    /// 只重置「会跨查询残留」的东西，窗口本身（HWND、样式位、分层属性）保持不动。
    /// </summary>
    internal void ResetForReuse(string sourceText)
    {
        IsClosed = false;
        IsReused = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Opacity = 1;

        if (_editMode)
            ExitEditMode();

        // 复用实例上还挂着上一次查询注册的「重查」回调（闭包捕获的是旧弹窗），
        // 不清掉就会一次点击触发多次查询。
        RetryRequested = null;
        FollowUpRequested = null;
        AskAiRequested = null;
        SettingsRequested = null;

        // 上一次展开过的说明还留着，换成这一条查询的前提就错了
        SourceNote.Visibility = Visibility.Collapsed;

        // 追问输入框复位：隐藏时保持窗口的 NOACTIVATE 状态，不要偷偷装回点外部关闭钩子
        _followUpMode = false;
        FollowUpBar.Visibility = Visibility.Collapsed;
        FollowUpBox.Text = "";

        RefreshThemeIfNeeded();

        Width = Math.Clamp(_settings.PopupWidth, MinWidth, 900);
        Height = Math.Clamp(_settings.PopupHeight, MinHeight, 800);
        AnswerViewer.Zoom = Math.Clamp(_settings.PopupZoom, 80, 200);

        SetSource(sourceText);
        ClearAnswer();
        AnswerScroll?.ScrollToTop();
    }

    /// <summary>
    /// 用户在设置里换了排版主题 / 深浅色时补一次：换掉弹窗配色资源，并重建 Markdown 样式。
    /// 复用窗口不会重新执行构造函数，不补这一步就会沿用上一次的主题。
    /// </summary>
    private void RefreshThemeIfNeeded()
    {
        var theme = _themes.CurrentTheme;
        if (theme.Id == _theme.Id && theme.IsDark == _theme.IsDark)
            return;

        _theme = theme;

        if (_palette is not null)
            Resources.MergedDictionaries.Remove(_palette);

        _palette = theme.CreatePopupPalette();
        Resources.MergedDictionaries.Add(_palette);

        AnswerViewer.MarkdownStyle = _themes.GetDocumentStyle(theme);
    }

    /// <summary>
    /// 栈里只剩这一层时不销毁窗口，改成隐藏留用。
    /// 与 <see cref="ResultPopupStack.CanPool"/> 是同一套判断：还有下一层压着时照常关闭。
    /// </summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (Manager is { } manager && manager.CanPool(this))
        {
            e.Cancel = true;

            UninstallClickAwayHook();
            _renderTimer?.Stop();
            IsClosed = true;

            Hide();
            manager.PoolForReuse(this);
            return;
        }

        base.OnClosing(e);
    }

    #region 显示 / 定位

    /// <summary>
    /// 显示弹窗并定位到鼠标附近（边缘自动翻转，兼容多屏）。
    /// </summary>
    public void ShowAtCursor()
    {
        GetCursorPos(out var cursor);
        ShowAt(cursor.X, cursor.Y);
    }

    /// <summary>
    /// 在指定的屏幕物理坐标（锚点）展开。锚点通常是"用户按快捷键/开始框选时"的鼠标位置，
    /// 而不是 OCR 结束后的实时位置——否则识别那几百毫秒里鼠标一动，弹窗就跑偏了。
    /// </summary>
    public void ShowAt(int anchorX, int anchorY)
    {
        if (_editMode)
            ExitEditMode();

        if (_followUpMode)
            ExitFollowUpMode();

        // 锚点所在屏幕的工作区 + DPI
        var (workLeft, workTop, workRight, workBottom, scale, source) =
            GetWorkAreaAndScale(anchorX, anchorY);

        // 四象限朝屏幕中心展开：左上→右下、右上→左下、左下→右上、右下→左上；
        // 最后夹进工作区，保证顶栏按钮和最后一行文字都在屏内。
        var (leftDip, topDip) = ComputePlacement(
            anchorX, anchorY,
            workLeft, workTop, workRight, workBottom,
            scale, Width, Height);

        Left = leftDip;
        Top = topDip;

        Log.Information(
            "弹窗定位：锚点=({X},{Y}) DPI={Scale:F2} 工作区=({WL},{WT})-({WR},{WB})[{Src}] → ({L:F0},{T:F0}) {W:F0}x{H:F0}",
            anchorX, anchorY, scale,
            workLeft, workTop, workRight, workBottom, source,
            Left, Top, Width, Height);

        Show();
        ShowWindow(_hwnd, SW_SHOWNOACTIVATE);

        InstallClickAwayHook();
    }

    /// <summary>
    /// 取指定屏幕点的「工作区（物理像素）」与 DPI 缩放。
    ///
    /// 坑：调用 GetMonitorInfo 前必须填 <c>MONITORINFO.cbSize</c>，否则它会失败并留下全 0 结构体，
    /// 于是"工作区"变成 (0,0,0,0)、弹窗被夹到屏幕左上角（这就是"不管在哪都出现在左上角"的原因）。
    /// 失败时退回 WinForms 的 Screen.WorkingArea。
    /// </summary>
    internal static (int Left, int Top, int Right, int Bottom, double Scale, string Source)
        GetWorkAreaAndScale(int x, int y)
    {
        var monitor = MonitorFromPoint(
            new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);

        if (monitor != nint.Zero)
        {
            var info = new MONITORINFO
            {
                cbSize = (uint)Marshal.SizeOf<MONITORINFO>(),
            };

            if (GetMonitorInfo(monitor, ref info))
            {
                GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, out var dpiX, out _);
                var scale = dpiX == 0 ? 1.0 : dpiX / 96.0;
                return (info.rcWork.left, info.rcWork.top,
                        info.rcWork.right, info.rcWork.bottom,
                        scale, "GetMonitorInfo");
            }
        }

        // 兜底：WinForms 的屏幕工作区（物理像素）
        var work = System.Windows.Forms.Screen
            .FromPoint(new System.Drawing.Point(x, y))
            .WorkingArea;

        return (work.Left, work.Top, work.Right, work.Bottom, 1.0, "WinForms");
    }

    /// <summary>
    /// 计算弹窗位置（DIP）：朝屏幕中心方向展开，并夹进工作区。
    /// 独立成纯函数便于 --uitest 直接验证四个边缘场景，不用真的移动鼠标。
    /// </summary>
    internal static (double LeftDip, double TopDip) ComputePlacement(
        int cursorX, int cursorY,
        int workLeft, int workTop, int workRight, int workBottom,
        double scale, double widthDip, double heightDip)
    {
        var w = widthDip * scale;
        var h = heightDip * scale;
        var gap = 18 * scale;   // 光标与窗口之间留一点距离

        var centerX = (workLeft + workRight) / 2.0;
        var centerY = (workTop + workBottom) / 2.0;

        var left = cursorX < centerX ? cursorX + gap : cursorX - w - gap;
        var top = cursorY < centerY ? cursorY + gap : cursorY - h - gap;

        left = ClampToRange(left, workLeft, workRight - w);
        top = ClampToRange(top, workTop, workBottom - h);

        return (left / scale, top / scale);
    }

    private static double ClampToRange(double value, double min, double max)
    {
        // 窗口比工作区还大时贴左上角（max < min，Math.Clamp 会抛异常）
        if (max < min)
            return min;

        return Math.Min(Math.Max(value, min), max);
    }

    /// <summary>
    /// 点击弹窗矩形外任意位置时自动关闭。
    /// 钩子本体跑在独立线程上，这里只订阅事件；回调里再切回 UI 线程做关闭。
    /// </summary>
    private void InstallClickAwayHook()
    {
        if (_clickAwayHooked || !_settings.ClickOutsideToClose)
            return;

        _mouseHook.ButtonDown += OnGlobalButtonDown;
        _clickAwayHooked = true;
        _mouseHook.Start();
    }

    private void UninstallClickAwayHook()
    {
        if (!_clickAwayHooked)
            return;

        _mouseHook.ButtonDown -= OnGlobalButtonDown;
        _clickAwayHooked = false;
    }

    /// <summary>弹窗栈用：安装/卸下"点外部关闭"钩子（只有最上层才装）。</summary>
    internal void EnsureClickAwayHook(bool install)
    {
        if (install)
            InstallClickAwayHook();
        else
            UninstallClickAwayHook();
    }

    /// <summary>鼠标钩子线程回调：只判坐标，立刻返回；关闭动作切回 UI 线程。</summary>
    private void OnGlobalButtonDown(GlobalMouseButton button, int x, int y)
    {
        if (!_clickAwayHooked || button != GlobalMouseButton.Left || _hwnd == 0)
            return;

        // 弹窗矩形（物理像素）
        if (!GetWindowRect(_hwnd, out var rect))
            return;

        var inside = x >= rect.left && x <= rect.right && y >= rect.top && y <= rect.bottom;
        if (inside)
            return;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (Manager is not null)
            {
                // 交给弹窗栈：只关闭最上层，实现"点几次关几层"
                Manager.HandleOutsideClick(this);
            }
            else
            {
                UninstallClickAwayHook();
                Hide();
            }
        }));
    }

    #endregion

    #region 拖动 / 缩放

    private void DragBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        GetCursorPos(out _dragOriginCursor);
        _dragOriginLeft = Left;
        _dragOriginTop = Top;
        _dragging = true;
        DragBar.CaptureMouse();
        e.Handled = true;
    }

    private void DragBar_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || !GetCursorPos(out var p))
            return;

        // 物理像素差值 ÷ 当前窗口 DPI 缩放 = DIP 位移
        var scale = CurrentScale();
        Left = _dragOriginLeft + (p.X - _dragOriginCursor.X) / scale;
        Top = _dragOriginTop + (p.Y - _dragOriginCursor.Y) / scale;
    }

    private void DragBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging)
            return;

        _dragging = false;
        DragBar.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void DragBar_MouseLeave(object sender, MouseEventArgs e)
    {
        // 捕获鼠标时不会触发；仅在未拖动状态下误触时兜底
        if (!_dragging)
            return;

        _dragging = false;
        DragBar.ReleaseMouseCapture();
    }

    /// <summary>当前窗口的 DPI 缩放比（96 DPI = 1.0）。</summary>
    private double CurrentScale()
    {
        if (_hwnd == 0)
            return 1.0;

        var dpi = GetDpiForWindow(_hwnd);
        return dpi == 0 ? 1.0 : dpi / 96.0;
    }

    /// <summary>右下角把手拖动：改变窗口大小（不激活窗口也能拖）。</summary>
    private void ResizeGrip_DragDelta(object sender, DragDeltaEventArgs e)
    {
        Width = Math.Clamp(Width + e.HorizontalChange, MinWidth, 900);
        Height = Math.Clamp(Height + e.VerticalChange, MinHeight, 800);
    }

    /// <summary>缩放结束：把尺寸写进 config.json，下次打开还是这个大小。</summary>
    private void ResizeGrip_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _settings.PopupWidth = Width;
        _settings.PopupHeight = Height;
        _settings.Save();
        Log.Debug("弹窗尺寸已记忆：{W:F0}x{H:F0}", Width, Height);
    }

    /// <summary>Ctrl + 滚轮缩放回答（Zoom 单位是百分比，80~200）。</summary>
    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control)
            return;

        AnswerViewer.Zoom = Math.Clamp(
            AnswerViewer.Zoom + (e.Delta > 0 ? 10 : -10),
            AnswerViewer.MinZoom, AnswerViewer.MaxZoom);
        e.Handled = true;
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e)
    {
        if (Manager is not null)
            Manager.CloseWindow(this);
        else
        {
            UninstallClickAwayHook();
            Hide();
        }
    }

    #endregion

    #region 编辑重查

    /// <summary>
    /// 点击原文框进入编辑：去掉「编辑」按钮，直接点词条框就改，少一步。
    /// 识别失败提示弹窗不进入编辑（那里的"原文"只是个标题）。
    /// </summary>
    private void SourceBox_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_editMode)
            return;

        if (NoticeText.Visibility == Visibility.Visible)
            return;

        if (string.IsNullOrWhiteSpace(SourceText.Text))
            return;

        EnterEditMode();
        e.Handled = true;
    }

    /// <summary>
    /// 进入编辑模式：临时移除 WS_EX_NOACTIVATE 让窗口能拿键盘焦点。
    /// 代价是此刻会抢焦点，所以只在用户主动点原文框时发生。
    /// </summary>
    internal void EnterEditMode()
    {
        if (_hwnd == 0)
            return;

        var style = GetWindowLong(_hwnd, GWL_EXSTYLE);
        SetWindowLong(_hwnd, GWL_EXSTYLE, style & ~WS_EX_NOACTIVATE);
        Activate();

        SourceEditor.Text = SourceText.Text;
        SourceText.Visibility = Visibility.Collapsed;
        SourceEditor.Visibility = Visibility.Visible;
        _editMode = true;

        // 编辑期间不响应「点外部关闭」，避免误关
        UninstallClickAwayHook();

        SourceEditor.Focus();
        SourceEditor.SelectAll();
    }

    /// <summary>退出编辑模式（Enter 提交 / Esc 放弃 / 失焦时调用）。</summary>
    internal void ExitEditMode()
    {
        if (!_editMode)
            return;

        _editMode = false;
        SourceEditor.Visibility = Visibility.Collapsed;
        SourceText.Visibility = Visibility.Visible;

        RestoreNoActivate();
        InstallClickAwayHook();
    }

    private void RestoreNoActivate()
    {
        if (_hwnd == 0)
            return;

        var style = GetWindowLong(_hwnd, GWL_EXSTYLE);
        SetWindowLong(_hwnd, GWL_EXSTYLE, style | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    private void CommitEdit()
    {
        var text = SourceEditor.Text?.Trim();
        ExitEditMode();

        if (string.IsNullOrWhiteSpace(text))
            return;

        SourceText.Text = text;
        RetryRequested?.Invoke(text);
    }

    private void SourceEditor_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            CommitEdit();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            // 放弃修改
            SourceEditor.Text = SourceText.Text;
            ExitEditMode();
        }
    }

    private void SourceEditor_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!_editMode)
            return;

        // 失焦即退出编辑，但不自动重查（避免误触）
        var text = SourceEditor.Text?.Trim();
        ExitEditMode();

        if (!string.IsNullOrWhiteSpace(text))
            SourceText.Text = text;
    }

    #endregion

    #region 同窗追问

    /// <summary>用户在弹窗里提了一个追问（参数是问题原文，不含上文；上文由 Conversation 带）。</summary>
    public event Action<string>? FollowUpRequested;

    /// <summary>
    /// 这一条答案是本地词库给的，用户想让模型结合语境再讲一遍。
    /// 和「追问」共用顶栏同一个按钮位：答案从哪来，按钮就干哪件事。
    /// </summary>
    public event Action? AskAiRequested;

    /// <summary>当前这条答案是谁给的（顶栏图标与按钮文字都按它切）。</summary>
    private AnswerSource _answerSource = AnswerSource.Ai;

    /// <summary>
    /// 用户在顶栏点了齿轮：参数是设置页的 key（模型页 / 词典页），由外壳去显示主窗口。
    /// 弹窗不直接持有窗口，保持取词链路对界面零依赖——和 <see cref="AskAiRequested"/> 同一套做法。
    /// </summary>
    internal event Action<string>? SettingsRequested;

    /// <summary>
    /// 标明这条答案的来源。
    /// 顶栏不写「AI」两个字：模型给的就一个圈形感叹号（点开是免责声明），
    /// 词库给的换成圈形问号（点开说明「当前为词典搜索结果」）。
    /// 顶栏第一个按钮同时从「追问」变成「问问 AI」。
    /// </summary>
    internal void SetAnswerSource(AnswerSource source)
    {
        _answerSource = source;
        var dict = source == AnswerSource.Dictionary;

        SourceInfoGlyph.Text = dict ? "?" : "!";
        SourceInfoBtn.ToolTip = dict ? "这是词典搜索结果（点击查看说明）" : "AI 生成（点击查看声明）";
        SourceInfoBtn.Visibility = Visibility.Visible;

        // 换了来源，之前展开的说明就不是这一条了，收起来
        SourceNote.Visibility = Visibility.Collapsed;

        FollowUpBtn.Content = dict ? "问问 AI" : "追问";
        FollowUpBtn.MinWidth = dict ? 62 : 44;
        FollowUpBtn.ToolTip = dict
            ? "词条只有释义。让模型结合你选中的语境再解释一遍"
            : "接着这个答案继续问（Enter 发送）";
    }

    /// <summary>新一轮查询开始：图标先收起来，等链路告诉我们答案是谁给的。</summary>
    internal void HideAnswerSource()
    {
        _answerSource = AnswerSource.Ai;
        SourceInfoBtn.Visibility = Visibility.Collapsed;
        SourceNote.Visibility = Visibility.Collapsed;
        FollowUpBtn.Content = "追问";
        FollowUpBtn.MinWidth = 44;
        FollowUpBtn.ToolTip = "接着这个答案继续问（Enter 发送）";
    }

    /// <summary>点圈形图标：展开/收起一句话说明。</summary>
    private void SourceInfoBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SourceNote.Visibility == Visibility.Visible)
        {
            SourceNote.Visibility = Visibility.Collapsed;
            return;
        }

        var dict = _answerSource == AnswerSource.Dictionary;

        // 这里只写「用户需要知道的那一点」：模型答案提醒核实，词典答案提醒它没有语境
        SourceNoteText.Text = dict
            ? "当前为词典搜索结果：来自本地 ECDICT 词库，只有释义，不结合你选中的语境。"
            : "AI 生成的内容可能不准确、不完整或已过时，重要结论请自行核实。";

        SourceNote.Visibility = Visibility.Visible;
    }

    /// <summary>自检用：等同点一下顶栏的圈形图标（展开/收起说明）。</summary>
    internal void ToggleSourceNoteForTest()
        => SourceInfoBtn_Click(SourceInfoBtn, new RoutedEventArgs());

    /// <summary>自检用：说明面板当前是否展开。</summary>
    internal bool SourceNoteVisibleForTest => SourceNote.Visibility == Visibility.Visible;

    /// <summary>自检用：顶栏图标的字形（"!"=AI，"?"=词库，空=未定）。</summary>
    internal string SourceGlyphForTest => SourceInfoBtn.Visibility == Visibility.Visible
        ? SourceInfoGlyph.Text
        : "";

    /// <summary>点齿轮：先关掉弹窗，再把主窗口摆到对应页（模型答案去模型页，词条去词典页）。</summary>
    private void SettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        var key = _answerSource == AnswerSource.Dictionary ? "dict" : "model";

        if (Manager is not null)
            Manager.CloseWindow(this);
        else
        {
            UninstallClickAwayHook();
            Hide();
        }

        SettingsRequested?.Invoke(key);
    }

    /// <summary>
    /// 这一层弹窗的对话：首条 user 是查询词，其后是助手回答与每次追问。
    /// 追问时整段发回模型，否则「它和 XX 有什么区别」这类问题模型不知道「它」是谁。
    /// </summary>
    internal List<ChatTurn> Conversation { get; } = new();

    /// <summary>追问输入框是否展开（展开期间窗口临时可获得键盘焦点）。</summary>
    private bool _followUpMode;

    /// <summary>下一次重排后是否滚到底部：追问要让人看见新内容，首次回答则保持「停在开头」的阅读习惯。</summary>
    private bool _scrollToBottom;

    private void FollowUpBtn_Click(object sender, RoutedEventArgs e)
    {
        // 词条答案没什么可追问的（它只有释义），这一下改成「换个说法让模型重答」
        if (_answerSource == AnswerSource.Dictionary)
        {
            AskAiRequested?.Invoke();
            return;
        }

        // 出错提示态没有可追问的内容，按钮点了也没意义
        if (NoticeText.Visibility == Visibility.Visible)
            return;

        EnterFollowUpMode();
    }

    internal void EnterFollowUpMode()
    {
        if (_followUpMode)
        {
            FollowUpBox.Focus();
            return;
        }

        _followUpMode = true;
        FollowUpBar.Visibility = Visibility.Visible;
        FollowUpBox.Text = "";
        UpdateFollowUpPlaceholder();

        // 输入要键盘焦点：临时摘掉 NOACTIVATE（和「点原文框改词」同一套做法）。
        // 代价是此刻会抢焦点，所以只在用户主动点「追问」时发生。
        if (_hwnd != 0)
        {
            var style = GetWindowLong(_hwnd, GWL_EXSTYLE);
            SetWindowLong(_hwnd, GWL_EXSTYLE, style & ~WS_EX_NOACTIVATE);
            Activate();
        }

        UninstallClickAwayHook();
        FollowUpBox.Focus();
    }

    internal void ExitFollowUpMode()
    {
        if (!_followUpMode)
            return;

        _followUpMode = false;
        FollowUpBar.Visibility = Visibility.Collapsed;
        RestoreNoActivate();
        InstallClickAwayHook();
    }

    private void FollowUpBox_TextChanged(object sender, TextChangedEventArgs e)
        => UpdateFollowUpPlaceholder();

    private void UpdateFollowUpPlaceholder()
        => FollowUpPlaceholder.Visibility = string.IsNullOrEmpty(FollowUpBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void FollowUpBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SendFollowUp();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            ExitFollowUpMode();
        }
    }

    private void FollowUpSendBtn_Click(object sender, RoutedEventArgs e) => SendFollowUp();

    /// <summary>焦点离开窗口就收起输入框：留在"可激活"状态会让点外部关闭失效，用户会觉得弹窗关不掉。</summary>
    private void FollowUpBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!_followUpMode)
            return;

        // 点「发送」按钮时焦点还在本窗口里，不能当成离开
        if (e.NewFocus is DependencyObject target && IsInsideWindow(target))
            return;

        ExitFollowUpMode();
    }

    private bool IsInsideWindow(DependencyObject target)
    {
        for (var node = target; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, this))
                return true;
        }
        return false;
    }

    private void SendFollowUp()
    {
        var question = FollowUpBox.Text?.Trim();
        ExitFollowUpMode();

        if (string.IsNullOrWhiteSpace(question))
            return;

        BeginFollowUp(question);
        FollowUpRequested?.Invoke(question);
    }

    /// <summary>
    /// 把追问和它的回答接在同一篇文档里：分隔线 + 加粗的问题，然后照常流式追加。
    /// 不另开弹窗，是因为追问的价值全在「上文还看得见」。
    /// </summary>
    internal void BeginFollowUp(string question)
    {
        LoadingText.Visibility = Visibility.Collapsed;
        NoticeText.Visibility = Visibility.Collapsed;
        AnswerViewer.Visibility = Visibility.Visible;

        _answer.Append("\n\n---\n\n**追问**：").Append(question).Append("\n\n");
        _scrollToBottom = true;

        EnsureRenderTimer();
    }

    /// <summary>
    /// 追问失败：只在文档末尾补一行引用，不盖住已经看过的那篇回答
    /// （那是用户已经读过的内容，弹窗一换就找不回来了）。
    /// </summary>
    internal void AppendFollowUpError(string message)
    {
        _answer.Append("\n\n> 追问没成功：")
            .Append(message.Replace("\r", " ").Replace("\n", " "))
            .Append("\n\n");

        _scrollToBottom = true;
        RenderAnswer();   // 错误要立刻可见，不等节流
    }

    #endregion

    #region 内容

    /// <summary>先把原文回显，再追加流式答案。</summary>
    public void SetSource(string text) => SourceText.Text = text;

    /// <summary>
    /// 追加一段流式答案（原始 Markdown）。渲染去抖：把多次追加合并成一次整篇重排，
    /// 避免每个 token 都重建 FlowDocument。间隔按"上次重排实际耗时"自适应（见 AdjustRenderInterval）。
    /// </summary>
    public void AppendAnswer(string chunk)
    {
        _answer.Append(chunk);

        // 有正文了：隐藏占位与提示，显示 Markdown 视图
        LoadingText.Visibility = Visibility.Collapsed;
        NoticeText.Visibility = Visibility.Collapsed;
        AnswerViewer.Visibility = Visibility.Visible;

        EnsureRenderTimer();
    }

    /// <summary>
    /// 建一次去抖计时器并让它跑起来。首次查询与追问都要用，逻辑不重复。
    /// </summary>
    private void EnsureRenderTimer()
    {
        _renderTimer ??= new DispatcherTimer(
            TimeSpan.FromMilliseconds(DefaultRenderIntervalMs),
            DispatcherPriority.Background,
            (_, _) => RenderAnswer(),
            Dispatcher);

        // 不要每次 Append 都 Stop/Start：那样只要 token 间隔小于计时器间隔，计时器会被一直往后推，
        // 整个流式过程一次都不重排（表现为打字机效果消失、答案在结束时整块蹦出来）。
        // 这里只保证"计时器在跑"，让它按固定节奏走。
        if (!_renderTimer.IsEnabled)
            _renderTimer.Start();
    }

    private const double DefaultRenderIntervalMs = 120;
    private const double MinRenderIntervalMs = 120;
    private const double MaxRenderIntervalMs = 450;

    /// <summary>上次整篇重排占 UI 线程的毫秒数（含布局），用来算下次的间隔。</summary>
    private double _lastRenderMs = 20;

    /// <summary>上次渲染时的字符数，收尾时用来判断有没有"没渲染到的尾巴"。</summary>
    private int _renderedLength;

    /// <summary>
    /// 重排间隔自适应：单次重排把 UI 线程占住的时间，直接决定用户感觉到的顿挫。
    /// 目标是把渲染占用控制在 1/5 以内（5 × 上次耗时），并夹在 120~450ms：
    /// 轻量文档维持 120ms 的顺滑打字机效果；长文档/慢机器自动降频，避免"一段一段卡"。
    /// </summary>
    private void AdjustRenderInterval()
    {
        if (_renderTimer is null)
            return;

        var target = Math.Clamp(_lastRenderMs * 5, MinRenderIntervalMs, MaxRenderIntervalMs);
        var current = _renderTimer.Interval.TotalMilliseconds;
        if (Math.Abs(current - target) < 25)
            return;

        _renderTimer.Interval = TimeSpan.FromMilliseconds(target);
        Log.Debug("渲染节流：间隔 {Old:F0} → {New:F0}ms（上次重排 {Cost:F0}ms）", current, target, _lastRenderMs);
    }

    private void RenderAnswer()
    {
        _renderTimer?.Stop();

        // 渲染耗时要能量出来：流式回答每 120ms 重排一次，单次过重就会让整个 UI 线程发卡
        PerfRenderCount++;
        UiLagMonitor.Stage = "流式渲染";
        var sw = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            // 先记住读者当前看到的位置：重排会重建文档并把滚动条复位到顶部，
            // 我们要把它还原。不自动跟到底部——回答变长时停在用户看的地方，
            // 默认就是开头，可以顺着往下读。
            var scroll = AnswerScroll;
            var keepOffset = scroll?.VerticalOffset ?? 0;

            AnswerViewer.Markdown = _answer.ToString();
            var setMs = sw.Elapsed.TotalMilliseconds;

            if (AnswerViewer.Document is { } doc)
            {
                doc.PagePadding = new Thickness(0);
                // 每次重排都是新文档，主题颜色要重新压上去（幂等，几百毫秒才跑一次）
                _themes.ApplyToDocument(doc, _theme);
            }

            var themeMs = sw.Elapsed.TotalMilliseconds - setMs;

            // 先手动走一次布局，再还原阅读位置：这样滚动范围是最终排版结果（否则会差最后一行）
            AnswerViewer.UpdateLayout();
            var layoutMs = sw.Elapsed.TotalMilliseconds - setMs - themeMs;

            if (scroll is not null && (_scrollToBottom || keepOffset > 0))
            {
                // 追问：新内容在底部，跟着走；首次回答：停在用户正在看的地方
                if (_scrollToBottom)
                {
                    scroll.ScrollToEnd();
                    _scrollToBottom = false;
                }
                else
                {
                    scroll.ScrollToVerticalOffset(keepOffset);
                }
            }

            var scrollMs = sw.Elapsed.TotalMilliseconds - setMs - themeMs - layoutMs;

            _renderedLength = _answer.Length;
            PerfRenderDetail.Add((setMs, themeMs, scrollMs, layoutMs, _answer.Length));
            Log.Debug("渲染分段：字符={Len} Markdown={Set:F0}ms 主题={Theme:F0}ms 布局={Layout:F0}ms 滚动={Scroll:F0}ms",
                _answer.Length, setMs, themeMs, layoutMs, scrollMs);
        }
        catch (Exception ex)
        {
            // 极端情况下（流式截断出畸形 Markdown）退回纯文本，不能让弹窗崩掉
            Log.Warning(ex, "Markdown 渲染失败，退回纯文本显示");
            AnswerViewer.Visibility = Visibility.Collapsed;
            NoticeText.Text = FallbackPlainText();
            NoticeText.Visibility = Visibility.Visible;
        }
        finally
        {
            PerfRenderMsTotal += sw.Elapsed.TotalMilliseconds;
            PerfRenderMsMax = Math.Max(PerfRenderMsMax, sw.Elapsed.TotalMilliseconds);
            PerfRenderMs.Add(sw.Elapsed.TotalMilliseconds);

            _lastRenderMs = sw.Elapsed.TotalMilliseconds;
            AdjustRenderInterval();
        }
    }

    // ===== 渲染耗时统计（--perftest 用，也方便在日志里发现单次重排异常） =====
    internal static long PerfRenderCount;
    internal static double PerfRenderMsTotal;
    internal static double PerfRenderMsMax;
    internal static readonly List<double> PerfRenderMs = new();
    internal static readonly List<(double Set, double Theme, double Scroll, double Layout, int Len)> PerfRenderDetail = new();

    internal static void ResetPerfCounters()
    {
        PerfRenderCount = 0;
        PerfRenderMsTotal = 0;
        PerfRenderMsMax = 0;
        PerfRenderMs.Clear();
        PerfRenderDetail.Clear();
    }

    /// <summary>
    /// 流式结束收尾：如果一个字都没收到（模型空回复），把「正在查询…」换成明确提示，
    /// 避免弹窗一直停在加载态让用户干等。
    /// </summary>
    public void FinishAnswer()
    {
        if (_answer.Length > 0)
        {
            // 流式期间最后一次追加可能还没轮到渲染（计时器 120~400ms 才跑一次），
            // 结束时补一次，否则尾巴会缺一段、要等下次操作才显示出来。
            if (_renderedLength != _answer.Length)
                RenderAnswer();

            _renderTimer?.Stop();
            return;
        }

        LoadingText.Visibility = Visibility.Collapsed;
        AnswerViewer.Visibility = Visibility.Collapsed;
        NoticeText.Text = "模型没有返回内容，请重试一次。";
        NoticeText.Visibility = Visibility.Visible;
    }

    public void ClearAnswer()
    {
        _answer.Clear();
        _renderedLength = 0;
        _renderTimer?.Stop();
        _scrollToBottom = false;

        // 换了一条查询词，上一轮的问答就不能再当追问的上文
        Conversation.Clear();

        // 新回答重新从最快节奏开始：上一次回答若是长文档，节流会停在 450ms，
        // 不清掉的话这一条的开头就会显得一顿一顿的。
        _lastRenderMs = 20;
        if (_renderTimer is not null)
            _renderTimer.Interval = TimeSpan.FromMilliseconds(DefaultRenderIntervalMs);

        AnswerViewer.Markdown = string.Empty;
        AnswerViewer.Visibility = Visibility.Visible;
        NoticeText.Visibility = Visibility.Collapsed;
        NoticeText.Text = string.Empty;
        LoadingText.Visibility = Visibility.Visible;
        QualityHint.Visibility = Visibility.Collapsed;

        HideAnswerSource();
    }

    /// <summary>
    /// 取弹窗内当前选中的文本（嵌套查询用）。
    /// 只认最上层弹窗的选区，避免把下层旧窗口里的选择带进来。
    /// </summary>
    public string? GetSelectedText()
    {
        try
        {
            var text = AnswerViewer.Selection?.Text?.Trim();
            if (!string.IsNullOrWhiteSpace(text))
                return text;

            if (_editMode)
            {
                var edited = SourceEditor.SelectedText?.Trim();
                if (!string.IsNullOrWhiteSpace(edited))
                    return edited;
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "读取弹窗选区失败（可忽略）");
        }

        return null;
    }

    /// <summary>
    /// 显示/隐藏「识别质量可能不佳」的提示条（OCR 结果疑似乱码时用）。
    /// </summary>
    public void SetQualityWarning(bool show, string? message = null)
    {
        if (show && !string.IsNullOrWhiteSpace(message))
            QualityHintText.Text = message;

        QualityHint.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 显示一段提示（如识别失败原因），样式与答案区分。
    /// </summary>
    public void ShowNotice(string source, string message)
    {
        _answer.Clear();
        _renderTimer?.Stop();

        SourceText.Text = source;
        LoadingText.Visibility = Visibility.Collapsed;
        AnswerViewer.Visibility = Visibility.Collapsed;
        NoticeText.Text = message;
        NoticeText.Visibility = Visibility.Visible;
    }

    #endregion

    #region 复制

    private async void CopyBtn_Click(object sender, RoutedEventArgs e)
    {
        var text = GetDisplayText();
        if (string.IsNullOrWhiteSpace(text))
            return;

        // 复制放后台线程：剪贴板被占用时 Win32 重试会阻塞，不能卡 UI
        CopyBtn.Content = "复制中…";
        CopyBtn.IsEnabled = false;

        var (ok, error) = await Task.Run(() => ClipboardWriter.TrySetText(text));

        if (ok)
        {
            Log.Information("已复制回答：{Len} 字", text.Length);
            ShowCopyFeedback("已复制");
        }
        else
        {
            Log.Warning("复制回答失败：{Error}", error);
            ShowCopyFeedback("复制失败");
        }
    }

    /// <summary>优先复制渲染后的纯文本（去掉 Markdown 记号），没有再退回原始 Markdown。</summary>
    private string GetDisplayText()
    {
        if (NoticeText.Visibility == Visibility.Visible)
            return NoticeText.Text;

        try
        {
            if (AnswerViewer.Document is { } doc)
            {
                var text = new TextRange(doc.ContentStart, doc.ContentEnd).Text?.Trim();
                if (!string.IsNullOrWhiteSpace(text))
                    return text;
            }
        }
        catch
        {
            // 忽略，退回原始 Markdown
        }

        return _answer.ToString().Trim();
    }

    private async void ShowCopyFeedback(string message)
    {
        CopyBtn.Content = message;
        CopyBtn.IsEnabled = false;

        await Task.Delay(1200);

        CopyBtn.Content = "复制";
        CopyBtn.IsEnabled = true;
    }

    #endregion

    #region 滚动

    /// <summary>答案区的滚动条（懒查找；Markdown 视图重建后控件实例不变）。</summary>
    private ScrollViewer? AnswerScroll
        => _answerScroll ??= FindDescendant<ScrollViewer>(AnswerViewer);

    /// <summary>自检用：当前阅读位置与可滚动高度（验证「不自动跟到底部」）。</summary>
    internal (double Offset, double ScrollableHeight) AnswerScrollState()
    {
        var scroll = AnswerScroll;
        return scroll is null ? (0, 0) : (scroll.VerticalOffset, scroll.ScrollableHeight);
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                return match;

            var nested = FindDescendant<T>(child);
            if (nested is not null)
                return nested;
        }
        return null;
    }

    /// <summary>Markdown 渲染失败时的降级文本（去掉常见标记符号）。</summary>
    private string FallbackPlainText()
        => _answer.ToString()
            .Replace("**", string.Empty)
            .Replace("```", string.Empty)
            .Replace("`", string.Empty);

    #endregion

    protected override void OnClosed(EventArgs e)
    {
        IsClosed = true;
        UninstallClickAwayHook();
        _renderTimer?.Stop();
        base.OnClosed(e);
    }

    #region P/Invoke

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT2
    {
        public int left, top, right, bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hWnd, out RECT2 lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(nint hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(nint hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFO lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const int MDT_EFFECTIVE_DPI = 0;
    private const int SW_SHOWNOACTIVATE = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left, top, right, bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    #endregion
}

