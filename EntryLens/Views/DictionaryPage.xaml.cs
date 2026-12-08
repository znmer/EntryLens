using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using EntryLens.Services;

namespace EntryLens.Views;

/// <summary>
/// 词典页：本地词库的开关与状态。
/// 开关是「有没有副作用」的典型——关掉后连查单词都要等模型，
/// 所以关的时候给一行说明，开着的时候什么都不说。
/// </summary>
public partial class DictionaryPage : UserControl
{
    private readonly AppSettings _settings;
    private readonly LocalDictionaryService _dictionary;

    private bool _loading;

    public DictionaryPage(AppSettings settings, LocalDictionaryService dictionary)
    {
        _settings = settings;
        _dictionary = dictionary;

        InitializeComponent();
        Load();
    }

    private void Load()
    {
        _loading = true;

        DictionarySwitch.IsChecked = _settings.UseLocalDictionary;
        RefreshStatus();

        _loading = false;
        UpdateOffHint();
    }

    private void RefreshStatus()
    {
        if (!_dictionary.IsAvailable)
        {
            StatusText.Text = "没找到词库文件";
            PathText.Text = "查询会直接走模型";
            return;
        }

        var count = _dictionary.EntryCount;
        StatusText.Text = count > 1000
            ? $"{count:N0} 条词条"
            : $"内置词库，{count} 条词条";

        PathText.Text = _dictionary.DatabasePath ?? "";
        PathText.ToolTip = PathText.Text;
    }

    private void Dictionary_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        _settings.UseLocalDictionary = DictionarySwitch.IsChecked == true;
        _settings.Save();

        UpdateOffHint();
        ShowHint(_settings.UseLocalDictionary ? "已开启，下一条查询生效。" : "已关闭，下一条查询生效。");
    }

    private void UpdateOffHint()
        => OffHint.Visibility = _settings.UseLocalDictionary ? Visibility.Collapsed : Visibility.Visible;

    private void RescanBtn_Click(object sender, RoutedEventArgs e)
    {
        _dictionary.Reload();
        RefreshStatus();

        ShowHint(_dictionary.IsAvailable
            ? $"已重新读取，{_dictionary.EntryCount} 条词条。"
            : $"这个目录里没有 stardict.db：{AppPaths.Dictionary}");
    }

    private void OpenFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Dictionary);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.Dictionary}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ShowHint($"打不开文件夹：{ex.Message}");
        }
    }

    private void ShowHint(string message)
    {
        HintText.Text = message;
        HintText.Visibility = Visibility.Visible;
    }

    /// <summary>自检用：确认这一页真的能建起来并读到词库状态。</summary>
    internal string StatusForTest => StatusText.Text;
}
