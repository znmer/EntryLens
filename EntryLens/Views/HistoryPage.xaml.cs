using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Serilog;
using EntryLens.Helpers;
using EntryLens.Services;
using EntryLens.Services.Markdown;
using Wpf.Ui.Appearance;

namespace EntryLens.Views;

/// <summary>
/// 历史页：左边列表 + 右边详情，中间分割线可拖动调整列表宽度。
/// 支持关键词搜索、回看完整回答、重新查询、复制、删除单条、清空全部。
/// </summary>
public partial class HistoryPage : UserControl
{
    private readonly HistoryService _history;
    private readonly CaptureCoordinator _coordinator;
    private readonly AppSettings _settings;
    private readonly MarkdownThemeApplier _themes;

    /// <summary>搜索防抖：边打字边查库会卡手，250ms 后再查。</summary>
    private readonly DispatcherTimer _searchDebounce;

    private List<HistoryEntry> _items = new();
    private HistoryEntry? _current;

    /// <summary>详情里查询词是否已展开成整段（默认只显示一行）。</summary>
    private bool _queryExpanded;

    public HistoryPage(HistoryService history, CaptureCoordinator coordinator, AppSettings settings,
        MarkdownThemeApplier themes)
    {
        _history = history;
        _coordinator = coordinator;
        _settings = settings;
        _themes = themes;

        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            Reload();
        };

        InitializeComponent();

        // 列表宽度按上次拖到的位置恢复
        ListColumn.Width = new GridLength(Math.Clamp(_settings.HistoryListWidth, 120, 640));

        // Thumb 的 DragCompleted 默认会被内部处理掉，必须 handledEventsToo: true 才收得到
        ListSplitter.AddHandler(Thumb.DragCompletedEvent,
            new DragCompletedEventHandler(OnListSplitterDragCompleted), handledEventsToo: true);

        Loaded += (_, _) => Reload();

        // MdXaml 的标题、行内代码这些元素自带写死的黑色，不跟着资源字典走。
        // 界面切深浅色时不重新上一次色，深色底上就会出现看不见的黑字。
        ApplyMarkdownTheme();
        ApplicationThemeManager.Changed += OnApplicationThemeChanged;
        Unloaded += (_, _) => ApplicationThemeManager.Changed -= OnApplicationThemeChanged;
    }

    private void OnApplicationThemeChanged(ApplicationTheme theme, Color accent) =>
        Dispatcher.BeginInvoke(ApplyMarkdownTheme);

    /// <summary>按当前主题重设 Markdown 样式，并给已渲染的文档重新上色。</summary>
    private void ApplyMarkdownTheme()
    {
        var theme = _themes.CurrentTheme;

        DetailAnswer.MarkdownStyle = _themes.GetDocumentStyle(theme);
        _themes.ApplyToDocument(DetailAnswer.Document, theme);
    }

    // ================= 列表 / 详情分割条 =================

    private void OnListSplitterDragCompleted(object? sender, DragCompletedEventArgs e)
    {
        var width = Math.Round(ListColumn.ActualWidth);
        Log.Debug("历史页·列表宽度={Width:F0}", width);

        if (Math.Abs(_settings.HistoryListWidth - width) < 1) return;
        _settings.HistoryListWidth = width;
        _settings.Save();
    }

    /// <summary>
    /// 窗口变窄时把列表上限压下去：右侧详情至少要留 280，不能让固定宽度把整行撑出容器。
    /// </summary>
    private void ListDetailGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        const double gap = 18, detailMin = 280, listMin = 120;

        var available = ListDetailGrid.ActualWidth;
        if (available <= 0) return;

        var max = Math.Max(listMin, available - gap - detailMin);
        ListColumn.MaxWidth = max;

        if (ListColumn.ActualWidth > max)
            ListColumn.Width = new GridLength(max);
    }

    /// <summary>切到本页时刷新（保证刚查的词立刻出现在列表里）。</summary>
    public void Refresh()
    {
        Reload();
        ApplyMarkdownTheme();
    }

    /// <summary>自检用：挑一条长查询词选中并展开，验证「默认一行省略 / 展开后可滚」。</summary>
    internal bool SelectLongQueryForTest(bool expand = true)
    {
        var index = _items.FindIndex(e => e.Query.Length > 100);
        if (index < 0)
            return false;

        HistoryList.SelectedIndex = index;
        SetQueryExpanded(expand);
        return true;
    }

    /// <summary>自检用：选中第一条，好在截图里看清「选中态」到底是什么颜色。</summary>
    internal void SelectFirstForTest()
    {
        if (HistoryList.Items.Count > 0)
            HistoryList.SelectedIndex = 0;
    }

    private void Reload()
    {
        var keyword = SearchBox.Text.Trim();
        var selectedId = _current?.Id;

        _items = _history.Search(string.IsNullOrEmpty(keyword) ? null : keyword).ToList();
        HistoryList.ItemsSource = _items;

        CountText.Text = string.IsNullOrEmpty(keyword)
            ? $"共 {_items.Count} 条 · 最多保留 {HistoryService.MaxEntries} 条"
            : $"找到 {_items.Count} 条";

        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;

        EmptyState.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_items.Count == 0)
        {
            ClearDetail();
            return;
        }

        // 尽量保持原来选中的那条；找不到就选第一条
        var index = selectedId is null
            ? 0
            : Math.Max(0, _items.FindIndex(e => e.Id == selectedId));

        HistoryList.SelectedIndex = index;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;

        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private void HistoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HistoryList.SelectedItem is not HistoryEntry entry)
            return;

        _current = entry;

        DetailPlaceholder.Visibility = Visibility.Collapsed;
        DetailCard.Visibility = Visibility.Visible;
        HintText.Text = "";

        DetailMeta.Text = $"{entry.CreatedAt:yyyy-MM-dd HH:mm:ss} · {entry.SourceLabel}" +
                          (string.IsNullOrWhiteSpace(entry.AppLabel) ? "" : $" · {entry.AppLabel}");

        SetQueryExpanded(false);

        DetailAnswer.Markdown = string.IsNullOrWhiteSpace(entry.Answer)
            ? "*（这条记录没有保存回答内容）*"
            : entry.Answer;

        // 文档是重渲染出来的，颜色得再上一遍
        ApplyMarkdownTheme();
    }

    /// <summary>点查询词：在「一行省略」与「整段可滚」之间切。</summary>
    private void DetailQuery_Click(object sender, MouseButtonEventArgs e)
    {
        SetQueryExpanded(!_queryExpanded);
        e.Handled = true;
    }

    private void SetQueryExpanded(bool expanded)
    {
        _queryExpanded = expanded;

        DetailQuery.TextWrapping = expanded ? TextWrapping.Wrap : TextWrapping.NoWrap;
        DetailQuery.TextTrimming = expanded ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        DetailQuery.ToolTip = expanded ? "点击收起" : "点击展开全文";

        QueryScroller.VerticalScrollBarVisibility =
            expanded ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        QueryScroller.ScrollToTop();

        // 收起时必须换成压平的一行：TextWrapping=NoWrap 只管自动换行，
        // 原文里的换行符照样会换行（划一段报错就是三行糊在卡片顶上）
        DetailQuery.Text = _current is null
            ? ""
            : expanded ? _current.Query : _current.QueryPreview;
    }

    private void ClearDetail()
    {
        _current = null;
        DetailCard.Visibility = Visibility.Collapsed;
        DetailPlaceholder.Visibility = Visibility.Visible;
    }

    private void RequeryBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null)
            return;

        Log.Information("历史页重新查询：{Query}", _current.Query);
        HintText.Text = "已发起查询，结果会在鼠标旁弹出";
        _ = _coordinator.RequeryAsync(_current.Query);
    }

    private void CopyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null)
            return;

        var (ok, error) = ClipboardWriter.TrySetText(_current.Answer);
        HintText.Text = ok ? "已复制" : $"复制失败：{error}";
    }

    private void DeleteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null)
            return;

        _history.Delete(_current.Id);
        Log.Information("已删除一条历史记录：{Id}", _current.Id);

        _current = null;
        Reload();
        HintText.Text = "已删除";
    }

    private void ClearBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_items.Count == 0)
            return;

        var answer = MessageBox.Show(
            $"确定清空全部 {_items.Count} 条历史记录？\n\n这个操作不能撤销。",
            "EntryLens",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes)
            return;

        _history.Clear();
        _current = null;
        Reload();
        HintText.Text = "历史已清空";
    }
}
