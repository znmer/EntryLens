using System.IO;
using System.Windows;
using System.Windows.Controls;
using EntryLens.Services;
using Microsoft.Win32;

namespace EntryLens.Views;

/// <summary>
/// 词典页：选一本词库文件，再决定要不要用它。
///
/// 程序不自带词库，这一页就是唯一的入口——
/// 没选文件时开关是禁用的，免得「开了却没生效」变成难查的问题。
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

        // 没词库时开关一律显示关闭：开着却没有词库，比关着更让人困惑
        DictionarySwitch.IsChecked = _settings.UseLocalDictionary && _dictionary.IsAvailable;
        RefreshStatus();

        _loading = false;
        UpdateOffHint();
    }

    private void RefreshStatus()
    {
        var available = _dictionary.IsAvailable;
        DictionarySwitch.IsEnabled = available;

        PickBtn.Content = available ? "更换…" : "选择词库文件…";
        ClearBtn.Visibility = available ? Visibility.Visible : Visibility.Collapsed;

        if (!available)
        {
            StatusText.Text = "还没有选择词库";
            PathText.Text = "选好之前，查询一律走模型";
            return;
        }

        StatusText.Text = $"{_dictionary.EntryCount:N0} 条词条";
        PathText.Text = _dictionary.DatabasePath ?? "";
        PathText.ToolTip = PathText.Text;
    }

    private void Dictionary_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        // 没选词库时开关是禁用的，这里再兜一次，防止状态被别的路径改回来
        if (DictionarySwitch.IsChecked == true && !_dictionary.IsAvailable)
        {
            _loading = true;
            DictionarySwitch.IsChecked = false;
            _loading = false;
            ShowHint("先选一本词库文件。");
            return;
        }

        _settings.UseLocalDictionary = DictionarySwitch.IsChecked == true;
        _settings.Save();

        UpdateOffHint();
        ShowHint(_settings.UseLocalDictionary ? "已开启，下一条查询生效。" : "已关闭，下一条查询生效。");
    }

    private void UpdateOffHint()
    {
        if (_settings.UseLocalDictionary && _dictionary.IsAvailable)
        {
            OffHint.Visibility = Visibility.Collapsed;
            return;
        }

        OffHint.Text = _dictionary.IsAvailable
            ? "已关闭：选中单词也走模型，回答更贴上下文，代价是要等一会儿。"
            : "还没选词库，这一项目前没有作用。";

        OffHint.Visibility = Visibility.Visible;
    }

    private void PickBtn_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择词库文件",
            Filter = "词库文件 (*.db;*.sqlite;*.sqlite3)|*.db;*.sqlite;*.sqlite3|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog() != true)
            return;

        var path = dialog.FileName;
        var count = LocalDictionaryService.Inspect(path);

        if (count is null)
        {
            // 选错文件很常见（拿到的是 zip、或者只有 word 表），当场说清楚而不是静默降级
            ShowHint("这个文件读不出来：不是 SQLite，或者里面没有 stardict 表。");
            return;
        }

        _settings.DictionaryPath = path;
        _settings.UseLocalDictionary = true;
        _settings.Save();

        _dictionary.Reload();
        Load();

        ShowHint($"已选择，{count:N0} 条词条，下一条查询生效。");
    }

    private void ClearBtn_Click(object sender, RoutedEventArgs e)
    {
        _settings.DictionaryPath = "";
        _settings.UseLocalDictionary = false;
        _settings.Save();

        _dictionary.Reload();
        Load();

        ShowHint("已移除，查询全部走模型。");
    }

    private void ShowHint(string message)
    {
        HintText.Text = message;
        HintText.Visibility = Visibility.Visible;
    }

    /// <summary>自检用：确认这一页真的能建起来并读到词库状态。</summary>
    internal string StatusForTest => StatusText.Text;
}
