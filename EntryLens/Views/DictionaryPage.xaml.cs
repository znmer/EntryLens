using System.Windows;
using System.Windows.Controls;
using EntryLens.Services;

namespace EntryLens.Views;

/// <summary>
/// 词典页：下载 ECDICT 词库，然后决定要不要用它。
///
/// 程序不自带词库，也不支持自选文件——词库只有一个来源，一个按钮就够。
/// 没下好之前不显示「优先查本地词库」开关，免得「开了却没生效」变成难查的问题。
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

        var available = _dictionary.IsAvailable;

        // 没词库时开关一律显示关闭：开着却没有词库，比关着更让人困惑
        DictionarySwitch.IsChecked = _settings.UseLocalDictionary && available;

        // 开关整行只在词库到位后出现；按钮同步改成「重新下载」，让唯一的状态唯一地表达
        UseRow.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        UseDivider.Visibility = UseRow.Visibility;
        DownloadBtn.Content = available ? "重新下载" : "下载词库";

        _loading = false;
    }

    private void Dictionary_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        // 没词库时开关不显示，这里再兜一次，防止状态被别的路径改回来
        if (DictionarySwitch.IsChecked == true && !_dictionary.IsAvailable)
        {
            _loading = true;
            DictionarySwitch.IsChecked = false;
            _loading = false;
            return;
        }

        _settings.UseLocalDictionary = DictionarySwitch.IsChecked == true;
        _settings.Save();
    }

    #region 下载词库

    private void DownloadBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadCts is not null)
            return;

        _ = StartDownloadAsync(DictionaryCatalog.Default);
    }

    private async Task StartDownloadAsync(DictionaryPackage package)
    {
        _downloadCts = new CancellationTokenSource();
        var ct = _downloadCts.Token;

        SetDownloading(true);
        ProgressPanel.Visibility = Visibility.Visible;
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

            DownloadBar.Value = 100;
            ProgressText.Text = $"已下载 {entries:N0} 条词条，已启用。";
        }
        catch (OperationCanceledException)
        {
            ProgressText.Text = "已取消。";
        }
        catch (Exception ex)
        {
            // 国内连 GitHub 失败很常见：说清楚下一步，别只留一句「下载失败」
            ProgressText.Text = $"下载失败：{ex.Message} 稍后重试即可。";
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
        CancelBtn.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        DownloadTitle.Text = running ? "正在下载" : "ECDICT 英汉词库";
    }

    #endregion
}
