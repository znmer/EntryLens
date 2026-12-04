using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using EntryLens.Hooks;
using EntryLens.Services;
using EntryLens.Services.Ocr;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace EntryLens;

/// <summary>
/// 控制面板：显示状态、设置键盘快捷键与鼠标触发键。取词结果走不抢焦点弹窗。
///
/// 职责边界（DI 化之后）：
///   - 本类只管界面与设置项
///   - 取词/OCR/查询流程在 <see cref="CaptureCoordinator"/>
///   - 全局热键、鼠标钩子、托盘各自独立成服务
/// </summary>
public partial class MainWindow : FluentWindow
{
    private readonly AppSettings _settings;
    private readonly HotKeyService _hotKey;
    private readonly MouseTriggerService _mouseTrigger;
    private readonly TrayService _tray;
    private readonly CaptureCoordinator _coordinator;
    private readonly DiagnosticsService _diagnostics;
    private readonly IServiceProvider _services;

    private bool _uiReady;
    private bool _exiting;
    private bool _trayTipShown;

    public MainWindow(
        AppSettings settings,
        HotKeyService hotKey,
        MouseTriggerService mouseTrigger,
        TrayService tray,
        CaptureCoordinator coordinator,
        DiagnosticsService diagnostics,
        IServiceProvider services)
    {
        _settings = settings;
        _hotKey = hotKey;
        _mouseTrigger = mouseTrigger;
        _tray = tray;
        _coordinator = coordinator;
        _diagnostics = diagnostics;
        _services = services;

        InitializeComponent();

        // 从配置还原勾选状态（先还原 UI，再挂事件，避免初始化时触发重注册）
        HotKeyText.Text = _settings.HotKeyDescription;
        MouseTriggerCheck.IsChecked = _settings.MouseTriggerEnabled;
        MiddleBtnCheck.IsChecked = (_settings.MouseTriggerButtons & 1) != 0;
        XButton1Check.IsChecked = (_settings.MouseTriggerButtons & 2) != 0;
        XButton2Check.IsChecked = (_settings.MouseTriggerButtons & 4) != 0;

        // 触发源统一汇到编排器
        _hotKey.Pressed += OnCaptureRequested;
        _mouseTrigger.Triggered += OnCaptureRequested;
        _coordinator.StatusChanged += OnStatusChanged;

        RefreshConfigSummary();
        RefreshSetupBanner();

        // 托盘
        _tray.Initialize();
        _tray.ShowRequested += RestoreFromTray;
        _tray.CaptureRequested += OnCaptureRequested;
        _tray.SettingsRequested += OpenSettings;
        _tray.OpenLogRequested += OpenLogFolder;
        _tray.DiagnosticRequested += ExportDiagnostics;
        _tray.ExitRequested += ExitApp;

        // 热键与鼠标钩子都依赖消息循环，等窗口句柄就绪后再注册
        SourceInitialized += (_, _) =>
        {
            _uiReady = true;
            ApplyHotKey();
            ApplyMouseTrigger();
            InstallShowHook();
        };
    }

    /// <summary>接收第二个实例发来的"显示窗口"消息（单实例唤醒）。</summary>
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
        return nint.Zero;
    }

    #region 设置应用

    private void ApplyHotKey()
    {
        if (_hotKey.TryRegister(_settings.HotKeyModifiers, (int)_settings.HotKeyVk, out var error))
        {
            HotKeyText.Text = _settings.HotKeyDescription;
            UpdateStatus();
        }
        else
        {
            HotKeyText.Text = $"{_settings.HotKeyDescription}（不可用）";
            StatusText.Text = $"热键注册失败：{error}";
        }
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

    /// <summary>一行摘要：让用户一眼看到「截图识别用哪个引擎、AI 是否可用」。</summary>
    private void RefreshConfigSummary()
    {
        var mode = _settings.ImageRecognition == ImageRecognitionMode.RapidOcr
            ? "RapidOCR"
            : "微信 OCR";

        ConfigSummaryText.Text = string.IsNullOrWhiteSpace(_settings.EffectiveApiKey)
            ? $"截图识别：{mode} · AI 未配置（点「设置」填写 Key）"
            : $"截图识别：{mode} · AI 已就绪";
    }

    /// <summary>顶部首次运行横幅：没 Key 或选中的 OCR 引擎组件缺失时提示。</summary>
    private void RefreshSetupBanner()
    {
        if (string.IsNullOrWhiteSpace(_settings.EffectiveApiKey))
        {
            SetupBannerText.Text =
                "还没有填写 API Key，AI 查询无法使用。点「去设置」填写一个 Key 即可。";
            SetupBanner.Visibility = Visibility.Visible;
            return;
        }

        var engineId = _settings.ImageRecognition == ImageRecognitionMode.RapidOcr
            ? "rapid"
            : "wechat";

        var engine = _services.GetRequiredService<OcrEngineRegistry>().Find(engineId);
        if (engine is { IsAvailable: false })
        {
            SetupBannerText.Text =
                $"当前识别引擎「{engine.DisplayName}」组件缺失，截图识别可能失败。" +
                "可到「设置 → 图片识别」换另一个引擎，或重新下载完整安装包。";
            SetupBanner.Visibility = Visibility.Visible;
            return;
        }

        SetupBanner.Visibility = Visibility.Collapsed;
    }

    private void SetupBannerBtn_Click(object sender, RoutedEventArgs e) => OpenSettings();

    /// <summary>导出诊断日志 zip 到桌面并定位文件（内测用户反馈用）。</summary>
    private void ExportDiagnostics()
    {
        try
        {
            var path = _diagnostics.Export();
            StatusText.Text = $"诊断日志已导出：{path}";
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Error(ex, "导出诊断日志失败");
            StatusText.Text = $"导出诊断日志失败：{ex.Message}";
            MessageBox.Show(
                $"导出失败：\n{ex.Message}\n\n也可以手动打开日志目录：\n{LogService.Directory}",
                "EntryLens",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    #endregion

    #region 设置 / 日志

    private void SettingsBtn_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private void OpenLogBtn_Click(object sender, RoutedEventArgs e) => OpenLogFolder();

    private void OpenSettings()
    {
        // 托盘菜单可能在没有主窗口时触发，先确保窗口可见再弹模态
        if (!IsVisible)
            RestoreFromTray();

        var dialog = _services.GetRequiredService<SettingsWindow>();
        dialog.Owner = this;

        if (dialog.ShowDialog() == true)
        {
            // 设置可能改了热键/鼠标触发，重新应用并刷新摘要
            ApplyHotKey();
            ApplyMouseTrigger();
            RefreshConfigSummary();
            RefreshSetupBanner();
            StatusText.Text = "设置已保存";
        }
    }

    private void OpenLogFolder()
    {
        try
        {
            System.IO.Directory.CreateDirectory(LogService.Directory);
            Process.Start(new ProcessStartInfo
            {
                FileName = LogService.Directory,
                UseShellExecute = true,
            });

            Log.Information("用户打开日志文件夹");
        }
        catch (Exception ex)
        {
            StatusText.Text = $"打开日志文件夹失败：{ex.Message}";
            Log.Warning(ex, "打开日志文件夹失败");
        }
    }

    #endregion

    #region 界面事件

    private void CaptureBtn_Click(object sender, RoutedEventArgs e) => OnCaptureRequested();

    private void OnCaptureRequested() => _ = _coordinator.RunAsync();

    private void ChangeHotKeyBtn_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new HotKeyCaptureWindow { Owner = this };
        if (dialog.ShowDialog() == true && dialog.MainKeyVk > 0)
        {
            _settings.HotKeyModifiers = dialog.Modifiers;
            _settings.HotKeyVk = dialog.MainKeyVk;
            _settings.Save();
            ApplyHotKey();
        }
    }

    private void MouseTrigger_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady)
            return;

        _settings.MouseTriggerEnabled = MouseTriggerCheck.IsChecked == true;
        _settings.Save();
        ApplyMouseTrigger();
    }

    private void MouseButtons_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady)
            return;

        var flags = 0;
        if (MiddleBtnCheck.IsChecked == true) flags |= 1;
        if (XButton1Check.IsChecked == true) flags |= 2;
        if (XButton2Check.IsChecked == true) flags |= 4;

        if (flags == 0)
        {
            // 至少要留一个，否则自动关闭鼠标触发
            XButton1Check.IsChecked = true;
            flags = 2;
        }

        _settings.MouseTriggerButtons = flags;
        _settings.Save();
        ApplyMouseTrigger();
    }

    #endregion

    #region 托盘 / 生命周期

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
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

    #endregion
}

