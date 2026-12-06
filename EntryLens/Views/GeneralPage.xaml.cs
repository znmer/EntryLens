using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Serilog;
using Velopack;
using EntryLens.Services;

namespace EntryLens.Views;

/// <summary>
/// 常规：开机自启、启动后最小化、主题、弹窗字号、诊断。
/// 这里没有「保存」按钮 —— 每个控件改完立刻写 config.json 并生效。
/// </summary>
public partial class GeneralPage : UserControl
{
    private readonly AppSettings _settings;
    private readonly AutoStartService _autoStart;
    private readonly DiagnosticsService _diagnostics;
    private readonly UpdateService _update = new();

    /// <summary>已查到并下载目标（null = 没查或已是最新）。</summary>
    private UpdateInfo? _pendingUpdate;

    /// <summary>自动检查只做一次。</summary>
    private bool _autoChecked;

    /// <summary>下载失败过：按钮转为「打开下载页」，给一条手动出路（国内下不动 GitHub 时用得上）。</summary>
    private bool _downloadFailed;

    /// <summary>初始化控件时抑制事件，避免把默认值写回配置。</summary>
    private bool _loading;

    /// <summary>有任何设置变更时通知外壳（重置热键、应用主题等）。</summary>
    public event Action? SettingsChanged;

    public GeneralPage(AppSettings settings, AutoStartService autoStart, DiagnosticsService diagnostics)
    {
        _settings = settings;
        _autoStart = autoStart;
        _diagnostics = diagnostics;

        InitializeComponent();
        Load();
        InitAbout();
    }

    // ===== 关于与更新 =====

    private void InitAbout()
    {
        VersionText.Text = _update.CurrentVersion;

        if (_update.CanUpdate)
        {
            Loaded += OnLoadedOnce;
            return;
        }

        // 便携版 / 直接跑 publish：没有 Update.exe，更新入口无从谈起，只显示版本
        UpdateButton.Visibility = Visibility.Collapsed;
        UpdateStatusText.Visibility = Visibility.Collapsed;
    }

    private async void OnLoadedOnce(object sender, RoutedEventArgs e)
    {
        if (_autoChecked || !_update.CanUpdate)
            return;

        _autoChecked = true;

        // 打开设置页才查，不占启动时间、不弹窗打扰
        await Task.Delay(400);
        await CheckAsync(silent: true);
    }

    private async void UpdateBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadFailed)
        {
            OpenDownloadPage();
            return;
        }

        if (_pendingUpdate is null)
        {
            await CheckAsync(silent: false);
            return;
        }

        await DownloadAndRestartAsync(_pendingUpdate);
    }

    private async Task CheckAsync(bool silent)
    {
        if (!_update.CanUpdate)
            return;

        UpdateButton.IsEnabled = false;
        if (!silent)
            SetStatus("正在检查…");

        _downloadFailed = false;

        try
        {
            var info = await _update.CheckAsync();

            if (info is null)
            {
                _pendingUpdate = null;
                UpdateButton.Content = "检查更新";
                SetStatus("已是最新版本");
            }
            else
            {
                _pendingUpdate = info;
                UpdateButton.Content = "下载并重启";
                SetStatus($"发现新版本 {info.TargetFullRelease.Version}");
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "检查更新失败");
            UpdateButton.Content = "检查更新";

            if (!silent)
                SetStatus("检查失败，请稍后再试");
        }
        finally
        {
            UpdateButton.IsEnabled = true;
        }
    }

    private async Task DownloadAndRestartAsync(UpdateInfo update)
    {
        UpdateButton.IsEnabled = false;
        UpdateButton.Content = "下载中";
        SetStatus("正在下载…");

        try
        {
            var progress = new Progress<int>(p => SetStatus($"正在下载 {p}%"));
            await _update.DownloadAsync(update, p => ((IProgress<int>)progress).Report(p));

            SetStatus("正在重启…");
            _update.ApplyAndRestart(update);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "下载更新失败");

            // 最常见的失败原因是国内下不动 GitHub 的附件；给一条手动出路，别只留一句「稍后再试」
            _downloadFailed = true;
            UpdateButton.Content = "打开下载页";
            UpdateButton.IsEnabled = true;
            SetStatus("下载失败，请到下载页手动安装");
        }
    }

    private void OpenDownloadPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/znmer/EntryLens/releases/latest")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShowHint($"打开失败：{ex.Message}");
        }
    }

    private void SetStatus(string? text)
    {
        UpdateStatusText.Text = text ?? "";
        UpdateStatusText.Visibility = string.IsNullOrEmpty(text)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void OpenRepoBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/znmer/EntryLens")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShowHint($"打开失败：{ex.Message}");
        }
    }

    private void Load()
    {
        _loading = true;

        AutoStartSwitch.IsChecked = _autoStart.IsEnabled();
        StartMinimizedSwitch.IsChecked = _settings.StartMinimized;

        ThemeBox.SelectedIndex = _settings.Theme switch
        {
            ThemeMode.Light => 1,
            ThemeMode.Dark => 2,
            _ => 0,
        };

        AppFolderText.Text = AppPaths.ProgramFolder;
        DataFolderText.Text = AppPaths.IsInstalled
            ? $"{AppPaths.Root}（更新时保留，卸载时删除）"
            : AppPaths.IsPortable
                ? AppPaths.Root
                : $"{AppPaths.Root}（程序文件夹不可写，改用此处）";

        _loading = false;
    }

    private void AutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        var enabled = AutoStartSwitch.IsChecked == true;
        _settings.AutoStart = enabled;
        _settings.Save();
        _autoStart.Apply(enabled);

        Log.Information("开机自启动已{State}", enabled ? "开启" : "关闭");
        SettingsChanged?.Invoke();
    }

    private void StartMinimized_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        _settings.StartMinimized = StartMinimizedSwitch.IsChecked == true;
        _settings.Save();
        SettingsChanged?.Invoke();
    }

    private void Theme_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
            return;

        _settings.Theme = ThemeBox.SelectedIndex switch
        {
            1 => ThemeMode.Light,
            2 => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
        _settings.Save();

        // 主题由外壳统一应用（它知道当前窗口句柄和是否要监听系统主题）
        SettingsChanged?.Invoke();
    }

    private void OpenLogBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(LogService.Directory);
            Process.Start(new ProcessStartInfo
            {
                FileName = LogService.Directory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "打开日志文件夹失败");
            ShowHint($"打开日志文件夹失败：{ex.Message}");
        }
    }

    private void ExportBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = _diagnostics.Export();
            ShowHint($"诊断包已导出：{path}");

            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
                {
                    UseShellExecute = true,
                });
            }
            catch
            {
                // 打不开资源管理器就算了，提示里已经有路径
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "导出诊断包失败");
            ShowHint($"导出失败：{ex.Message}");
        }
    }

    private void OpenAppFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = AppContext.BaseDirectory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "打开程序文件夹失败");
            ShowHint($"打开失败：{ex.Message}");
        }
    }

    private void OpenDataFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(AppPaths.Root);
            Process.Start(new ProcessStartInfo
            {
                FileName = AppPaths.Root,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "打开数据文件夹失败");
            ShowHint($"打开失败：{ex.Message}");
        }
    }

    private void ShowHint(string message)
    {
        HintText.Text = message;
        HintText.Visibility = Visibility.Visible;
    }
}
