using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Serilog;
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

        AppFolderText.Text = AppContext.BaseDirectory;
        DataFolderText.Text = AppPaths.IsPortable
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
