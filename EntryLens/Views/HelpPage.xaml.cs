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
        VersionText.Text = $"版本 {version} · 单文件绿色版";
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
}
