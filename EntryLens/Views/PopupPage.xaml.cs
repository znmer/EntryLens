using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EntryLens.Services;
using EntryLens.Services.Markdown;

namespace EntryLens.Views;

/// <summary>
/// 查询页：结果弹窗的字号、尺寸、关闭方式，以及 Markdown 排版主题。
/// 这些值在每次新建弹窗时读取，所以改完下一条查询就生效。
/// </summary>
public partial class PopupPage : UserControl
{
    /// <summary>与 ResultPopupWindow 里的默认值保持一致。</summary>
    private const double DefaultWidth = 460;
    private const double DefaultHeight = 330;
    private const int DefaultZoom = 110;

    /// <summary>
    /// 字号挡位（百分比，100 = MdXaml 原始大小）。
    /// 旧版拿 135 当「标准」，实际观感偏大；改版把原来的「小」110 提为标准，
    /// 上下各留一档，所以数字看着没变多少、看着舒服的位置正好落在「标准」。
    /// </summary>
    private static readonly int[] ZoomStops = { 95, 110, 130, 155 };
    private const int StandardZoomIndex = 1;

    /// <summary>预览用的样张：标题、粗体、行内代码、列表、引用、代码块、表格各来一份。</summary>
    private const string PreviewSample = """
## 事务隔离级别

**可重复读**（Repeatable Read）是 MySQL InnoDB 的默认级别。

- `READ COMMITTED`：每条语句看到最新快照
- `REPEATABLE READ`：事务内快照不变
- `SERIALIZABLE`：读写都加锁

> 快照读靠 undo log 回溯，当前读才会真正加锁。

```sql
SET SESSION TRANSACTION ISOLATION LEVEL REPEATABLE READ;
START TRANSACTION;
SELECT * FROM orders WHERE id = 1;
```

| 级别 | 脏读 | 幻读 |
|---|---|---|
| READ COMMITTED | 否 | 是 |
| REPEATABLE READ | 否 | 部分 |
""";

    private readonly AppSettings _settings;
    private readonly MarkdownThemeCatalog _catalog;
    private readonly MarkdownThemeApplier _themes;

    private bool _loading;

    public event Action? SettingsChanged;

    public PopupPage(AppSettings settings, MarkdownThemeCatalog catalog, MarkdownThemeApplier themes)
    {
        _settings = settings;
        _catalog = catalog;
        _themes = themes;

        InitializeComponent();
        Load();
    }

    private void Load()
    {
        _loading = true;

        ZoomBox.SelectedIndex = NearestZoomIndex(_settings.PopupZoom);

        ClickAwaySwitch.IsChecked = _settings.ClickOutsideToClose;
        UpdateClickAwayWarning();

        StreamSwitch.IsChecked = _settings.StreamOutput;

        RefreshSizeText();
        ReloadThemes();

        _loading = false;
    }

    private void RefreshSizeText()
    {
        SizeText.Text = $"当前 {_settings.PopupWidth:F0} × {_settings.PopupHeight:F0}（拖右下角调整后自动记住）";
    }

    private void Zoom_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
            return;

        var index = Math.Clamp(ZoomBox.SelectedIndex, 0, ZoomStops.Length - 1);
        _settings.PopupZoom = ZoomStops[index];
        _settings.Save();

        // 预览已经展开时只改缩放，不重建文档：省一次排版，也让改动立刻看得见
        ApplyPreviewZoom();

        SettingsChanged?.Invoke();
    }

    /// <summary>手改过配置或滚轮缩放过，选到最接近的那一档。</summary>
    private static int NearestZoomIndex(int zoom)
    {
        var best = 0;
        for (var i = 1; i < ZoomStops.Length; i++)
        {
            if (Math.Abs(ZoomStops[i] - zoom) < Math.Abs(ZoomStops[best] - zoom))
                best = i;
        }

        return best;
    }

    private void ResetSizeBtn_Click(object sender, RoutedEventArgs e)
    {
        _settings.PopupWidth = DefaultWidth;
        _settings.PopupHeight = DefaultHeight;
        _settings.PopupZoom = DefaultZoom;
        _settings.Save();

        _loading = true;
        ZoomBox.SelectedIndex = StandardZoomIndex;
        _loading = false;

        ApplyPreviewZoom();
        RefreshSizeText();
        ShowHint("已恢复默认大小，下一条查询生效。");
        SettingsChanged?.Invoke();
    }

    // ===== 关闭方式 =====

    private void ClickAway_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        _settings.ClickOutsideToClose = ClickAwaySwitch.IsChecked == true;
        _settings.Save();
        UpdateClickAwayWarning();
        SettingsChanged?.Invoke();
    }

    private void UpdateClickAwayWarning()
    {
        var on = ClickAwaySwitch.IsChecked == true;
        var visibility = on ? Visibility.Collapsed : Visibility.Visible;

        ClickAwayWarningText.Visibility = visibility;
    }

    private void Stream_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        _settings.StreamOutput = StreamSwitch.IsChecked == true;
        _settings.Save();
        SettingsChanged?.Invoke();
    }

    // ===== Markdown 主题 =====

    private void ReloadThemes()
    {
        _loading = true;

        ThemeBox.Items.Clear();
        ThemeBox.Items.Add(new ComboBoxItem { Content = "默认（跟随界面主题）", Tag = "" });

        foreach (var theme in _catalog.Themes)
            ThemeBox.Items.Add(new ComboBoxItem { Content = theme.DisplayName, Tag = theme.Id });

        var index = 0;
        for (var i = 1; i < ThemeBox.Items.Count; i++)
        {
            if (ThemeBox.Items[i] is ComboBoxItem { Tag: string id } &&
                string.Equals(id, _settings.MarkdownTheme, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }

        // 选中的主题文件被删了：悄悄回落到默认，别让配置里留个死 id
        if (index == 0 && !string.IsNullOrEmpty(_settings.MarkdownTheme))
        {
            _settings.MarkdownTheme = "";
            _settings.Save();
        }

        ThemeBox.SelectedIndex = index;

        var empty = _catalog.Themes.Count == 0;
        ThemeHint.Text = empty
            ? "还没读到主题。把 Typora 的 .css 放进主题文件夹，然后点「刷新」。"
            : "";
        ThemeHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;

        _loading = false;
    }

    private void Theme_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
            return;

        var id = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        _settings.MarkdownTheme = id;
        _settings.Save();

        // 预览没展开时不必渲染，省一次排版
        if (PreviewPanel.Visibility == Visibility.Visible)
            ApplyPreview();

        SettingsChanged?.Invoke();
    }

    private void PreviewBtn_Click(object sender, RoutedEventArgs e)
    {
        var show = PreviewPanel.Visibility != Visibility.Visible;
        PreviewPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PreviewBtn.Content = show ? "收起" : "展开";

        if (show)
        {
            ApplyPreview();
            // 展开后把预览滚进视野，省得用户自己往下找
            PreviewPanel.BringIntoView();
        }
    }

    /// <summary>用当前选中的主题渲染样张；底色/边框也换成主题色，所见即所得。</summary>
    private void ApplyPreview()
    {
        var theme = SelectedTheme();

        PreviewViewer.MarkdownStyle = _themes.GetDocumentStyle(theme);
        PreviewViewer.Markdown = PreviewSample;
        _themes.ApplyToDocument(PreviewViewer.Document, theme);

        PreviewPanel.Background = new SolidColorBrush(theme.Background);
        PreviewPanel.BorderBrush = new SolidColorBrush(theme.Border);

        ApplyPreviewZoom();
    }

    /// <summary>预览也走同一个缩放值，字号调完当场就能判断合不合适。</summary>
    private void ApplyPreviewZoom()
    {
        if (PreviewPanel.Visibility != Visibility.Visible)
            return;

        PreviewViewer.Zoom = Math.Clamp(_settings.PopupZoom, 80, 200);
    }

    private MarkdownTheme SelectedTheme()
    {
        var id = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        return _catalog.Resolve(id, _themes.UiIsDark());
    }

    private void RefreshThemesBtn_Click(object sender, RoutedEventArgs e)
    {
        _catalog.Refresh();
        ReloadThemes();

        if (PreviewPanel.Visibility == Visibility.Visible)
            ApplyPreview();

        ShowHint(_catalog.Themes.Count == 0
            ? "主题文件夹里没有 .css 文件。"
            : $"已刷新，共 {_catalog.Themes.Count} 套主题。");
    }

    /// <summary>优先打开 Typora 的主题目录；没装 Typora 就打开程序自己的 themes 目录（顺手建出来）。</summary>
    private void OpenThemeFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var folder = _catalog.TyporaFolder;

        try
        {
            if (!Directory.Exists(folder))
            {
                folder = _catalog.LocalFolder;
                Directory.CreateDirectory(folder);
            }

            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowHint($"打不开文件夹：{ex.Message}");
        }
    }

    /// <summary>自检用：展开预览并渲染一张图，确认主题真的落到控件上。</summary>
    internal void TogglePreviewForTest()
    {
        if (PreviewPanel.Visibility != Visibility.Visible)
            PreviewBtn_Click(PreviewBtn, new RoutedEventArgs());
    }

    private void ShowHint(string message)
    {
        HintText.Text = message;
        HintText.Visibility = Visibility.Visible;
    }
}
