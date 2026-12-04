using Hardcodet.Wpf.TaskbarNotification;
using System.Drawing;
using System.Windows;
using System.Windows.Controls;

namespace EntryLens.Services;

/// <summary>
/// 托盘图标服务：让程序常驻后台，主窗口可收起。
/// 用 Hardcodet.NotifyIcon.Wpf（WPF 生态里最稳的托盘实现，纯托管、无 WinForms 依赖）。
/// </summary>
public sealed class TrayService : IDisposable
{
    private TaskbarIcon? _icon;

    /// <summary>请求显示主界面（双击图标 / 菜单）。</summary>
    public event Action? ShowRequested;

    /// <summary>请求立即查询（菜单）。</summary>
    public event Action? CaptureRequested;

    /// <summary>请求打开设置（菜单）。</summary>
    public event Action? SettingsRequested;

    /// <summary>请求打开日志目录（菜单）。</summary>
    public event Action? OpenLogRequested;

    /// <summary>请求导出诊断日志 zip（菜单）。</summary>
    public event Action? DiagnosticRequested;

    /// <summary>请求退出程序（菜单）。</summary>
    public event Action? ExitRequested;

    public void Initialize()
    {
        if (_icon is not null)
            return;

        _icon = new TaskbarIcon
        {
            ToolTipText = "EntryLens · 划词 AI 词条查询",
            Icon = LoadAppIcon(),
            Visibility = Visibility.Visible,
            ContextMenu = BuildMenu(),
        };

        _icon.TrayMouseDoubleClick += (_, _) => ShowRequested?.Invoke();

        // 左键单击也恢复窗口，符合常见工具习惯
        _icon.TrayLeftMouseUp += (_, _) => ShowRequested?.Invoke();
    }

    /// <summary>从程序内嵌资源加载应用图标；失败时退回系统默认图标。</summary>
    private static System.Drawing.Icon LoadAppIcon()
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/app.ico"));
            if (resource?.Stream is { } stream)
            {
                using (stream)
                    return new System.Drawing.Icon(stream);
            }

            Serilog.Log.Warning("托盘图标资源不存在，使用系统默认图标");
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "加载托盘图标失败，使用系统默认图标");
        }

        return SystemIcons.Application;
    }

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();

        var showItem = new MenuItem { Header = "显示主界面" };
        showItem.Click += (_, _) => ShowRequested?.Invoke();

        var captureItem = new MenuItem { Header = "立即查询" };
        captureItem.Click += (_, _) => CaptureRequested?.Invoke();

        var settingsItem = new MenuItem { Header = "设置…" };
        settingsItem.Click += (_, _) => SettingsRequested?.Invoke();

        var logItem = new MenuItem { Header = "打开日志" };
        logItem.Click += (_, _) => OpenLogRequested?.Invoke();

        var diagItem = new MenuItem { Header = "导出诊断日志…" };
        diagItem.Click += (_, _) => DiagnosticRequested?.Invoke();

        var exitItem = new MenuItem { Header = "退出" };
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        menu.Items.Add(showItem);
        menu.Items.Add(captureItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(settingsItem);
        menu.Items.Add(logItem);
        menu.Items.Add(diagItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(exitItem);

        return menu;
    }

    /// <summary>提示已收起到托盘（只在首次收起时提示，避免打扰）。</summary>
    public void NotifyMinimized()
    {
        _icon?.ShowBalloonTip(
            "EntryLens",
            "已收起到托盘，双击图标可恢复。快捷键和鼠标触发仍然有效。",
            BalloonIcon.Info);
    }

    public void Dispose()
    {
        _icon?.Dispose();
        _icon = null;
    }
}

