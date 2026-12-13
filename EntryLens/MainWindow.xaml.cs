using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using EntryLens.Hooks;
using EntryLens.Services;
using EntryLens.Views;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace EntryLens;

/// <summary>
/// 一体化主界面：左边标签栏 + 右边内容页（常规 / 查询窗口 / 模型 / 热键 / 历史 / 帮助）。
///
/// 职责：
///   - 外壳与导航（页面的创建、缓存、切换）
///   - 全局生效的动作（主题、热键、鼠标钩子）统一在这里应用 —— 页面只改配置再通知
///   - 托盘生命周期与单实例唤醒
/// 取词/OCR/查询流程仍在 <see cref="CaptureCoordinator"/>。
/// </summary>
public partial class MainWindow : FluentWindow
{
    private readonly AppSettings _settings;
    private readonly HotKeyService _hotKey;
    private readonly MouseTriggerService _mouseTrigger;
    private readonly FullScreenGuard _fullScreen;
    private readonly TrayService _tray;
    private readonly CaptureCoordinator _coordinator;
    private readonly UpdateCoordinator _updates;
    private readonly IServiceProvider _services;

    /// <summary>页面按需创建、只创建一次（历史页要保留滚动位置与选中项）。</summary>
    private readonly Dictionary<string, UserControl> _pageCache = new();

    /// <summary>热键注册失败的原因，等热键页创建时回填。</summary>
    private string? _hotKeyError;

    /// <summary>当前已成功注册的组合。全屏进出等无关变化不用把它推倒重来。</summary>
    private (uint Modifiers, int Vk)? _appliedHotKey;

    private bool _uiReady;
    private bool _exiting;
    private bool _trayTipShown;

    public MainWindow(
        AppSettings settings,
        HotKeyService hotKey,
        MouseTriggerService mouseTrigger,
        FullScreenGuard fullScreen,
        TrayService tray,
        CaptureCoordinator coordinator,
        UpdateCoordinator updates,
        IServiceProvider services)
    {
        _settings = settings;
        _hotKey = hotKey;
        _mouseTrigger = mouseTrigger;
        _fullScreen = fullScreen;
        _tray = tray;
        _coordinator = coordinator;
        _updates = updates;
        _services = services;

        InitializeComponent();

        // 恢复上次拖好的标签栏宽度
        if (_settings.NavWidth > 0)
        {
            NavColumn.Width = new GridLength(
                Math.Clamp(_settings.NavWidth, NavColumn.MinWidth, NavColumn.MaxWidth));
        }

        // GridSplitter 自己会吃掉 DragDelta，DragCompleted 要 handledEventsToo 才收得到
        NavSplitter.AddHandler(
            Thumb.DragCompletedEvent,
            new DragCompletedEventHandler(NavSplitter_DragCompleted),
            true);

        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "0.9.4";
        VersionLabel.Text = $"v{version}";

        // 触发源统一汇到编排器
        _hotKey.Pressed += OnCaptureRequested;
        _mouseTrigger.Triggered += OnCaptureRequested;
        _coordinator.StatusChanged += OnStatusChanged;
        // 首跑没配模型时，取词链路会请求把设置页摆到前面来（用户按了快捷键，却还没法查）
        _coordinator.SettingsRequested += ShowPage;

        _tray.Initialize();
        _tray.ShowRequested += RestoreFromTray;
        _tray.HomeRequested += () => ShowPage("general");
        _tray.CaptureRequested += OnCaptureRequested;
        _tray.OpenLogRequested += OpenLogFolder;
        _tray.DiagnosticRequested += ExportDiagnostics;
        _tray.ExitRequested += ExitApp;

        // 一律从「常规」开始。默认源是试用通道，没有 Key 也能直接用，
        // 首跑就把人扔到「模型」页只会让人以为还得配什么。
        // 真的查不了时，取词链路会自己把「模型」页摆到前面（见 _coordinator.SettingsRequested）。
        NavList.SelectedIndex = 0;

        // 热键、鼠标钩子、主题监听都依赖窗口句柄，等就绪后注册
        SourceInitialized += (_, _) =>
        {
            _uiReady = true;
            ApplyTheme();
            ApplyHotKey();
            ApplyMouseTrigger();
            InstallShowHook();

            // 全屏守门：每 1.5s 看一眼前台是不是全屏，进出时重新决定热键要不要注册
            _fullScreen.PauseEnabled = _settings.PauseInFullScreen;
            _fullScreen.SetWhitelist(_settings.FullScreenWhitelist);
            _fullScreen.Changed += OnFullScreenChanged;
            _fullScreen.Start();
        };
    }

    // ================= 导航 =================

    /// <summary>标签栏宽度拖完才写盘（拖动过程中不改配置，避免频繁 IO）。</summary>
    private void NavSplitter_DragCompleted(object? sender, DragCompletedEventArgs e)
    {
        var width = NavColumn.ActualWidth;
        if (width < NavColumn.MinWidth || width > NavColumn.MaxWidth)
            return;

        if (Math.Abs(width - _settings.NavWidth) < 0.5)
            return;

        _settings.NavWidth = width;
        _settings.Save();
        Log.Debug("标签栏宽度已保存：{Width}", width);
    }


    private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavList.SelectedItem is not ListBoxItem item)
            return;

        var key = item.Tag as string ?? "general";

        try
        {
            var page = GetPage(key);

            // 历史页每次进入都刷新：刚查完的词要立刻能看到
            if (page is HistoryPage history)
                history.Refresh();

            PageHost.Content = page;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "切换页面失败：{Key}", key);
            PageHost.Content = new System.Windows.Controls.TextBlock
            {
                Text = $"这个页面没能加载：{ex.Message}",
                Margin = new Thickness(36),
                TextWrapping = TextWrapping.Wrap,
            };
        }
    }

    private UserControl GetPage(string key)
    {
        if (_pageCache.TryGetValue(key, out var cached))
            return cached;

        UserControl page = key switch
        {
            "popup" => _services.GetRequiredService<PopupPage>(),
            "model" => _services.GetRequiredService<ModelPage>(),
            "dict" => _services.GetRequiredService<DictionaryPage>(),
            "hotkey" => _services.GetRequiredService<HotkeyPage>(),
            "history" => _services.GetRequiredService<HistoryPage>(),
            "help" => _services.GetRequiredService<HelpPage>(),
            _ => _services.GetRequiredService<GeneralPage>(),
        };

        // 页面改完配置统一回调外壳，由外壳决定哪些要重新注册
        switch (page)
        {
            case GeneralPage g:
                g.SettingsChanged += ApplyAll;
                break;
            case PopupPage p:
                p.SettingsChanged += ApplyAll;
                break;
            case ModelPage m:
                m.SettingsChanged += ApplyAll;
                break;
            case HotkeyPage h:
                h.SettingsChanged += ApplyAll;
                h.SetHotKeyState(_hotKeyError, _fullScreen.ShouldSuspend);
                break;
        }

        _pageCache[key] = page;
        Log.Debug("页面已创建：{Key}", key);
        return page;
    }

    /// <summary>当前选中的页面 key（自检与外部调用用）。</summary>
    public string CurrentPageKey =>
        (NavList.SelectedItem as ListBoxItem)?.Tag as string ?? "general";

    /// <summary>从托盘或其它地方跳到指定页。</summary>
    public void ShowPage(string key)
    {
        RestoreFromTray();

        for (var i = 0; i < NavList.Items.Count; i++)
        {
            if (NavList.Items[i] is ListBoxItem item && (item.Tag as string) == key)
            {
                NavList.SelectedIndex = i;
                return;
            }
        }

        NavList.SelectedIndex = 0;
    }

    /// <summary>页面改了设置：主题、热键、鼠标触发都可能需要重新应用。</summary>
    private void ApplyAll()
    {
        if (!_uiReady)
            return;

        _fullScreen.PauseEnabled = _settings.PauseInFullScreen;
        _fullScreen.SetWhitelist(_settings.FullScreenWhitelist);

        ApplyTheme();
        ApplyHotKey();
        ApplyMouseTrigger();
        UpdateStatus();
    }

    /// <summary>进出全屏：只在热键的注册状态需要变，鼠标侧由钩子在拦截前读缓存值处理。</summary>
    private void OnFullScreenChanged()
    {
        if (!_uiReady)
            return;

        ApplyHotKey();
        UpdateStatus();
    }

    // ================= 全局生效项 =================

    private void ApplyTheme()
    {
        try
        {
            switch (_settings.Theme)
            {
                case ThemeMode.Light:
                    SystemThemeWatcher.UnWatch(this);
                    ApplicationThemeManager.Apply(ApplicationTheme.Light);
                    break;

                case ThemeMode.Dark:
                    SystemThemeWatcher.UnWatch(this);
                    ApplicationThemeManager.Apply(ApplicationTheme.Dark);
                    break;

                default:
                    // 跟随系统：由 WPF-UI 自己监听系统主题变化
                    SystemThemeWatcher.Watch(this, WindowBackdropType.Mica, true);
                    break;
            }

            Log.Debug("界面主题已应用：{Theme}", _settings.Theme);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "应用界面主题失败");
        }
    }

    private void ApplyHotKey()
    {
        // 全屏暂停：干脆不注册，让这个组合键完整地留给全屏程序
        // （只「收到后忽略」是不够的——RegisterHotKey 注册期间系统会把按键从目标程序手里截走）
        if (_fullScreen.ShouldSuspend)
        {
            _hotKey.Unregister();
            _hotKeyError = null;
            _appliedHotKey = null;

            if (_pageCache.TryGetValue("hotkey", out var cachedPage) && cachedPage is HotkeyPage suspendedPage)
                suspendedPage.SetHotKeyState(null, suspended: true);

            UpdateStatus();
            return;
        }

        var desired = (_settings.HotKeyModifiers, (int)_settings.HotKeyVk);

        // 已经是这个组合且上次注册成功：不必注销再注册（中间那段空窗会让按键漏给目标程序）
        if (_hotKeyError == null && _appliedHotKey == desired)
        {
            UpdateStatus();
            return;
        }

        if (_hotKey.TryRegister(_settings.HotKeyModifiers, (int)_settings.HotKeyVk, out var error))
        {
            _hotKeyError = null;
            _appliedHotKey = desired;
        }
        else
        {
            _hotKeyError = $"热键 {_settings.HotKeyDescription} 注册失败";
            _appliedHotKey = null;
            Log.Warning("热键注册失败：{Error}", error);
        }

        // 热键页可能还没创建，错误先存在字段里，创建时回填
        if (_pageCache.TryGetValue("hotkey", out var page) && page is HotkeyPage hotkeyPage)
            hotkeyPage.SetHotKeyState(_hotKeyError);

        UpdateStatus();
    }

    private void ApplyMouseTrigger()
    {
        var buttons = _settings.MouseTriggerEnabled
            ? (MouseTriggerButtons)_settings.MouseTriggerButtons
            : MouseTriggerButtons.None;

        _mouseTrigger.Start(buttons);
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (!_uiReady)
            return;

        if (_fullScreen.ShouldSuspend)
        {
            StatusText.Text = "全屏中 · 快捷键已暂停";
            return;
        }

        var parts = new List<string>();

        if (!string.IsNullOrEmpty(_settings.HotKeyDescription))
            parts.Add($"键盘 {_settings.HotKeyDescription}");

        if (_settings.MouseTriggerEnabled && _settings.MouseTriggerButtons != 0)
            parts.Add($"鼠标 {_settings.MouseTriggerDescription}");

        StatusText.Text = parts.Count == 0
            ? "未配置触发方式"
            : $"就绪 · {string.Join(" 或 ", parts)}";
    }

    private void OnStatusChanged(string text) => StatusText.Text = text;

    // ================= 单实例唤醒 =================

    private void InstallShowHook()
    {
        if (PresentationSource.FromVisual(this) is HwndSource source)
            source.AddHook(WndProc);
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == App.WmShowMe)
        {
            RestoreFromTray();
            handled = true;
        }
        else if (msg == App.WmQuitMe)
        {
            // 刚装好的新版要接手：这里没有未保存的东西，直接退出，别和它抢托盘与热键
            handled = true;
            Dispatcher.BeginInvoke(new Action(() => Application.Current.Shutdown()));
        }
        return nint.Zero;
    }

    // ================= 取词入口 =================

    private void OnCaptureRequested() => _ = _coordinator.RunAsync();

    private void CaptureBtn_Click(object sender, RoutedEventArgs e) => OnCaptureRequested();

    // ================= 诊断 / 日志 =================

    private void ExportDiagnostics()
    {
        try
        {
            var path = _services.GetRequiredService<DiagnosticsService>().Export();
            StatusText.Text = "诊断日志已导出到桌面";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "explorer.exe", $"/select,\"{path}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Error(ex, "导出诊断日志失败");
            StatusText.Text = $"导出失败：{ex.Message}";
        }
    }

    private void OpenLogFolder()
    {
        try
        {
            System.IO.Directory.CreateDirectory(LogService.Directory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = LogService.Directory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "打开日志文件夹失败");
        }
    }

    // ================= 托盘 / 生命周期 =================

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();

        // 主界面这会儿才真正能被看见：关掉自动更新时，欠着的那次更新提示在这里补上
        _updates.OnMainWindowShown();
    }

    /// <summary>关闭窗口 = 收到托盘继续常驻，而不是退出。</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exiting)
        {
            e.Cancel = true;
            Hide();

            if (!_trayTipShown)
            {
                _tray.NotifyMinimized();
                _trayTipShown = true;
            }
            return;
        }

        base.OnClosing(e);
    }

    private void ExitApp()
    {
        _exiting = true;
        _coordinator.Cancel();
        _hotKey.Dispose();
        _mouseTrigger.Dispose();
        _tray.Dispose();

        Application.Current.Shutdown();
    }
}
