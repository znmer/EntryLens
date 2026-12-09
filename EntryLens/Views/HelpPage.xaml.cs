using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Serilog;

namespace EntryLens.Views;

/// <summary>帮助页：使用方式、常见问题、关于。全是静态内容，只在加载时填一次版本号。</summary>
public partial class HelpPage : UserControl
{
    public HelpPage()
    {
        InitializeComponent();

        var version = typeof(HelpPage).Assembly.GetName().Version?.ToString(3) ?? "0.9.4";
        VersionText.Text = $"v{version}";

        try
        {
            // 「关于」卡片的图标在代码里加载并冻结：XAML 里写 Source 相对路径在本机解不出帧，
            // 会留一块 40x40 的空白。用 OnLoad 一次性解码完，截图与首帧都不会空。
            var icon = new System.Windows.Media.Imaging.BitmapImage();
            icon.BeginInit();
            icon.UriSource = new Uri("pack://application:,,,/Assets/app-128.png");
            icon.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            icon.EndInit();
            icon.Freeze();
            AppIcon.Source = icon;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "关于卡片图标加载失败");
        }
    }

    private void MailBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("mailto:xzephyr@foxmail.com")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "打开邮件客户端失败");
        }
    }

    private void GitHubBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/znmer/EntryLens")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "打开 GitHub 链接失败");
        }
    }

    private void ChangelogBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(
                "https://github.com/znmer/EntryLens/blob/main/CHANGELOG.md")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "打开更新日志失败");
        }
    }
}
