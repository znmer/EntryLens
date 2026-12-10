using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Serilog;
using EntryLens.Services;

namespace EntryLens.Views;

/// <summary>
/// 常规：开机自启、启动后最小化、主题、自动更新、诊断。
/// 这里没有「保存」按钮 —— 每个控件改完立刻写 config.json 并生效。
///
/// 「关于」不在这里：版本、项目主页、反馈邮箱属于信息，统一放「帮助」页。
/// 这一页只管行为，更新是行为，所以「更新」留在这一页。
/// </summary>
public partial class GeneralPage : UserControl
{
    private readonly AppSettings _settings;
    private readonly AutoStartService _autoStart;
    private readonly DiagnosticsService _diagnostics;
    private readonly UpdateCoordinator _updates;

    /// <summary>初始化控件时抑制事件，避免把默认值写回配置。</summary>
    private bool _loading;

    /// <summary>有任何设置变更时通知外壳（重置热键、应用主题等）。</summary>
    public event Action? SettingsChanged;

    public GeneralPage(
        AppSettings settings,
        AutoStartService autoStart,
        DiagnosticsService diagnostics,
        UpdateCoordinator updates)
    {
        _settings = settings;
        _autoStart = autoStart;
        _diagnostics = diagnostics;
        _updates = updates;

        InitializeComponent();
        Load();
        InitUpdate();

        _updates.StateChanged += OnUpdateStateChanged;
    }

    /// <summary>
    /// 仅供 --uitest：开发机上跑的是 debug 版（没有 Update.exe），更新组会被整块藏起来，
    /// 那样回归图就漏掉这一块了。这里把它强制摆成安装版的完整形态。
    /// </summary>
    internal void ShowUpdateSectionForTest()
    {
        UpdateGroupTitle.Visibility = Visibility.Visible;
        UpdateCard.Visibility = Visibility.Visible;
        AutoUpdateRow.Visibility = Visibility.Visible;
        UpdateDivider.Visibility = Visibility.Visible;
        UpdateButton.Visibility = Visibility.Visible;

        AutoUpdateSwitch.IsChecked = true;
        UpdateButton.Content = "检查更新";
        ManualDownloadBtn.Visibility = Visibility.Collapsed;
        SetStatus("已是最新版本");
    }

    // ===== 更新 =====

    private void InitUpdate()
    {
        _loading = true;
        AutoUpdateSwitch.IsChecked = _settings.AutoUpdate;
        _loading = false;

        VersionLabel.Text = $"版本 {_updates.Update.CurrentVersion}";

        if (!_updates.Update.CanUpdate)
        {
            // 绿色包没有 Update.exe，「自动更新」这一行摆着也开不了，撤掉；
            // 但整块别藏——藏了会让人以为功能没了（作者自己就找过）。
            AutoUpdateRow.Visibility = Visibility.Collapsed;
            UpdateDivider.Visibility = Visibility.Collapsed;
            UpdateButton.Visibility = Visibility.Collapsed;
            ManualDownloadBtn.Visibility = Visibility.Visible;
            SetStatus("绿色包不参与自动更新，装安装版后可用");
            return;
        }

        RefreshFromState();

        // 启动检查要等十几秒，用户可能提前打开这一页；这里补查一次，别让页面空着
        Loaded += OnFirstLoaded;
    }

    private async void OnFirstLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnFirstLoaded;

        if (_updates.Update.Pending is not null)
            return;

        await Task.Delay(300);
        await CheckAsync(silent: true);
    }

    private void OnUpdateStateChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(RefreshFromState));
            return;
        }

        RefreshFromState();
    }

    /// <summary>按当前状态刷新按钮文字与状态行，不发起请求。</summary>
    private void RefreshFromState()
    {
        var update = _updates.Update;

        if (string.IsNullOrEmpty(update.PendingVersion))
        {
            UpdateButton.Content = "检查更新";
            return;
        }

        // 静默模式已经下好了，用户点一下就是重启
        UpdateButton.Content = update.IsReady ? "重启并更新" : "下载并更新";
        SetStatus($"发现新版本 {update.PendingVersion}");
    }

    private async void UpdateBtn_Click(object sender, RoutedEventArgs e)
    {
        var update = _updates.Update;

        if (!string.IsNullOrEmpty(update.PendingVersion))
        {
            if (update.IsReady)
            {
                // 已经下好了，只剩重启
                update.ApplyAndRestart(silent: false);
                return;
            }

            await DownloadAndRestartAsync(update.Pending!);
            return;
        }

        await CheckAsync(silent: false);
    }

    private async Task CheckAsync(bool silent)
    {
        var update = _updates.Update;
        if (!update.CanUpdate)
            return;

        UpdateButton.IsEnabled = false;
        if (!silent)
            SetStatus("正在检查…");

        try
        {
            var info = await update.CheckAsync();

            if (info is null)
            {
                UpdateButton.Content = "检查更新";
                SetStatus("已是最新版本");
            }
            else
            {
                UpdateButton.Content = "下载并更新";
                SetStatus($"发现新版本 {info.TargetFullRelease.Version}");
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "检查更新失败");

            // 连不上是常态（GitHub 的下载域名在国内经常不通），
            // 直接把「下载页」摆出来，别只留一句「稍后再试」。
            UpdateButton.Content = "重试";
            ManualDownloadBtn.Visibility = Visibility.Visible;
            SetStatus("连不上更新服务器，可到下载页手动装");
        }
        finally
        {
            UpdateButton.IsEnabled = true;
        }
    }

    private async Task DownloadAndRestartAsync(Velopack.UpdateInfo info)
    {
        UpdateButton.IsEnabled = false;
        UpdateButton.Content = "下载中";
        SetStatus("正在下载…");

        try
        {
            var progress = new Progress<int>(p => SetStatus($"正在下载 {p}%"));
            await _updates.DownloadAndRestartAsync(info, p => ((IProgress<int>)progress).Report(p));

            SetStatus("正在重启…");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "下载更新失败");

            // 注意别把按钮改成「打开下载页」——那样用户就再也没法重试了。
            // 重试留在主按钮上，手动下载作为旁边的第二出口。
            UpdateButton.Content = "重试";
            UpdateButton.IsEnabled = true;
            ManualDownloadBtn.Visibility = Visibility.Visible;
            SetStatus("下载失败，可重试或到下载页手动装");
        }
    }

    private void AutoUpdate_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        _settings.AutoUpdate = AutoUpdateSwitch.IsChecked == true;
        _settings.Save();

        Log.Information("自动更新已{State}", _settings.AutoUpdate ? "开启" : "关闭");
    }

    private void OpenDownloadPage_Click(object sender, RoutedEventArgs e) => OpenDownloadPage();

    private void OpenDownloadPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo(AppLinks.Download)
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
