using System.Windows;
using System.Windows.Controls;
using EntryLens.Services;
using Microsoft.Win32;

namespace EntryLens.Views;

/// <summary>
/// 词典页：选一本词库文件，或者直接在这里下一个，再决定要不要用它。
///
/// 程序不自带词库，这一页就是唯一的入口——
/// 没选文件时开关是禁用的，免得「开了却没生效」变成难查的问题。
/// </summary>
public partial class DictionaryPage : UserControl
{
    private readonly AppSettings _settings;
    private readonly LocalDictionaryService _dictionary;
    private readonly DictionaryDownloader _downloader = new();

    private bool _loading;
    private CancellationTokenSource? _downloadCts;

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
            StatusText.Text = "还未选择词库";
            PathText.Text = "";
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
        // 只有「没有词库、开关点不动」这一种情况需要一句话，其余状态看开关就够
        if (_dictionary.IsAvailable)
        {
            OffHint.Visibility = Visibility.Collapsed;
            return;
        }

        OffHint.Text = "先选择或下载词库。";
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

    #region 下载词库

    /// <summary>
    /// 点「下载词库」先弹列表：现在只有一项，但加词库时这里会自动多出一项。
    /// 用 ContextMenu 而不是 ComboBox——只有一项时下拉框显得比按钮更奇怪。
    /// </summary>
    private void DownloadBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadCts is not null)
            return;

        var menu = new ContextMenu { PlacementTarget = DownloadBtn };

        foreach (var package in DictionaryCatalog.All)
        {
            var item = new MenuItem
            {
                Header = $"{package.Name}\n{package.Note} · {DictionaryDownloader.SizeText(package.DownloadBytes)}",
                Tag = package,
            };
            item.Click += (_, _) => _ = StartDownloadAsync(package);
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }

    private async Task StartDownloadAsync(DictionaryPackage package)
    {
        _downloadCts = new CancellationTokenSource();
        var ct = _downloadCts.Token;

        SetDownloading(true);
        ProgressPanel.Visibility = Visibility.Visible;
        // 进度必须打在包名上：以后列表变长，用户得知道自己在等哪一个
        DownloadDesc.Text = package.Name;
        DownloadDesc.Visibility = Visibility.Visible;
        ReportProgress(new DownloadProgress(0, package.DownloadBytes, "连接中"));

        var progress = new Progress<DownloadProgress>(ReportProgress);

        try
        {
            var (path, entries) = await _downloader.DownloadAsync(package, progress, ct);

            _settings.DictionaryPath = path;
            _settings.UseLocalDictionary = true;
            _settings.Save();

            _dictionary.Reload();
            Load();

            ProgressText.Text = $"已下载 {entries:N0} 条词条，已启用。";
            DownloadBar.Value = 100;
            ShowHint("下载完成，下一条查询生效。");
        }
        catch (OperationCanceledException)
        {
            ProgressText.Text = "已取消。";
        }
        catch (Exception ex)
        {
            // 国内连 GitHub 失败很常见：说清楚下一步，别只留一句「下载失败」
            ProgressText.Text = $"下载失败：{ex.Message}。可以重试，或自己去 GitHub 下文件后用「选择词库文件」。";
            ShowHint("词库没装上，原有的词库设置没动。");
        }
        finally
        {
            _downloadCts?.Dispose();
            _downloadCts = null;
            SetDownloading(false);
        }
    }

    private void ReportProgress(DownloadProgress progress)
    {
        if (string.IsNullOrEmpty(progress.Phase))
            return;

        // 解压阶段总量是解压后的体积，和下载体积不是一回事，标签要跟着换
        var phase = progress.Phase is "解压中" or "校验中" ? progress.Phase : "";

        DownloadBar.IsIndeterminate = progress.Total <= 0;
        DownloadBar.Value = progress.Percent;

        var head = string.IsNullOrEmpty(phase) ? progress.SizeText : $"{phase} · {progress.SizeText}";
        ProgressText.Text = progress.Total <= 0
            ? head
            : $"{head} · {progress.Percent:0}%";
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e)
    {
        _downloadCts?.Cancel();
        ProgressText.Text = "正在取消…";
    }

    private void SetDownloading(bool running)
    {
        DownloadBtn.IsEnabled = !running;
        PickBtn.IsEnabled = !running;
        CancelBtn.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        DownloadTitle.Text = running ? "正在下载" : "ECDICT 英汉词库";

        if (!running)
            DownloadDesc.Visibility = Visibility.Collapsed;
    }

    #endregion

    private void ShowHint(string message)
    {
        HintText.Text = message;
        HintText.Visibility = Visibility.Visible;
    }

    /// <summary>自检用：确认这一页真的能建起来并读到词库状态。</summary>
    internal string StatusForTest => StatusText.Text;

    /// <summary>自检用：确认下载栏在（含下拉与进度控件）。</summary>
    internal bool DownloadUiForTest =>
        DownloadBtn is not null && DownloadBar is not null && ProgressText is not null;

    /// <summary>自检用：触发一次下载栏的点击（不真的联网，只建菜单）。</summary>
    internal void ShowDownloadMenuForTest() => DownloadBtn_Click(DownloadBtn, new RoutedEventArgs());
}
