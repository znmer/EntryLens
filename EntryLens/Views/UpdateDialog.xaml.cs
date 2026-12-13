using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using EntryLens.Services;
using Serilog;
using Velopack;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace EntryLens.Views;

/// <summary>
/// 「发现新版本」弹窗。只在自动更新关掉时出现，让用户自己决定装不装。
///
/// 三个出口：
/// <list type="bullet">
/// <item>立即更新：下载（这里显示进度）→ 重启，<see cref="Window.DialogResult"/> 为 true。</item>
/// <item>稍后：关掉，本次运行不再问，下次启动照常检查。</item>
/// <item>忽略此次更新：以后的版本还会提醒，但不再提这个版本。</item>
/// </list>
/// </summary>
public partial class UpdateDialog : FluentWindow
{
    private readonly UpdateService? _update;
    private readonly UpdateInfo? _info;

    /// <summary>用户点了「忽略此次更新」。</summary>
    public bool Ignored { get; private set; }

    public UpdateDialog(UpdateService update, UpdateInfo info)
    {
        _update = update;
        _info = info;

        InitializeComponent();
        ApplyNotesTheme();
        ApplyContent(
            $"当前 {update.CurrentVersion}",
            $"新版本 {info.TargetFullRelease.Version}",
            update.PendingNotes);
    }

    /// <summary>仅供 --uitest 渲染预览：不接任何真实更新，按钮点了也不会下载。</summary>
    internal UpdateDialog(string currentVersion, string newVersion, string notes)
    {
        InitializeComponent();
        ApplyNotesTheme();
        ApplyContent($"当前 {currentVersion}", $"新版本 {newVersion}", notes);
    }

    /// <summary>
    /// 说明区自己定色。这段是纯 TextBlock，不吃 MdXaml 的主题；窗口又是 Mica，
    /// 深浅色下底色的对比度差别很大，只靠一个 DynamicResource 在深色里会落到白底白字。
    /// </summary>
    private void ApplyNotesTheme()
    {
        var dark = ApplicationThemeManager.GetAppTheme() == ApplicationTheme.Dark;

        NotesPanel.Background = new SolidColorBrush(dark
            ? Color.FromRgb(0x2B, 0x2B, 0x2B)
            : Color.FromRgb(0xF7, 0xF7, 0xF7));

        NotesText.Foreground = new SolidColorBrush(dark
            ? Color.FromRgb(0xE6, 0xE6, 0xE6)
            : Color.FromRgb(0x1B, 0x1B, 0x1B));
    }

    private void ApplyContent(string currentVersion, string newVersion, string notes)
    {
        CurrentVersionText.Text = currentVersion;
        NewVersionText.Text = newVersion;

        var hasNotes = !string.IsNullOrWhiteSpace(notes);
        NotesSection.Visibility = hasNotes ? Visibility.Visible : Visibility.Collapsed;

        if (hasNotes)
            RenderNotes(notes);
    }

    /// <summary>
    /// 更新说明的富文本渲染。只为「一行小标题 + 几条改动」这种结构服务：
    /// 整行被 ** 包裹的当小标题加粗，其余按正文排。
    /// </summary>
    private void RenderNotes(string markdown)
    {
        NotesText.Inlines.Clear();

        var lines = PrepareLines(markdown);

        // 弹窗标题已经写明版本号，正文首行的「1.2.5 (2026-12-13)」是重复信息。
        // 发布说明与 GitHub Release 共用同一份文件，这里只做显示层的裁切。
        if (lines.Count > 0 && LooksLikeVersionLine(lines[0]))
        {
            lines.RemoveAt(0);
            while (lines.Count > 0 && lines[0].Length == 0)
                lines.RemoveAt(0);
        }

        for (var i = 0; i < lines.Count; i++)
        {
            AddInline(NotesText, lines[i]);

            if (i < lines.Count - 1)
                NotesText.Inlines.Add(new LineBreak());
        }
    }

    /// <summary>单行内联渲染：`**粗体**` 变 Bold，行内代码的反引号去掉。</summary>
    private static void AddInline(System.Windows.Controls.TextBlock target, string line)
    {
        var parts = line.Split("**");

        for (var i = 0; i < parts.Length; i++)
        {
            var piece = parts[i].Replace("`", "");
            if (piece.Length == 0)
                continue;

            target.Inlines.Add(i % 2 == 1 ? new Bold(new Run(piece)) : new Run(piece));
        }
    }

    private async void PrimaryBtn_Click(object sender, RoutedEventArgs e)
    {
        // 预览模式（--uitest）没有真实更新可装，点一下直接收起
        if (_update is null || _info is null)
        {
            DialogResult = false;
            Close();
            return;
        }

        PrimaryBtn.IsEnabled = false;
        CancelBtn.IsEnabled = false;
        IgnoreBtn.IsEnabled = false;
        IgnoreBtn.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        StatusText.Text = "正在下载…";

        var progress = new Progress<int>(p =>
        {
            DownloadBar.Value = p;
            StatusText.Text = $"正在下载 {p}%";
        });

        try
        {
            await _update.DownloadAsync(_info, p => ((IProgress<int>)progress).Report(p));

            StatusText.Text = "下载完成，正在重启…";
            DownloadBar.Value = 100;

            // 这里会杀掉当前进程，下面的代码不会执行；DialogResult 留给调用方做兜底
            DialogResult = true;
            _update.ApplyAndRestart(silent: false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "弹窗内下载更新失败");

            // 失败就回到可重试状态，不再给全量包下载入口。
            PrimaryBtn.Content = "重试";
            PrimaryBtn.IsEnabled = true;
            CancelBtn.IsEnabled = true;
            IgnoreBtn.IsEnabled = true;
            IgnoreBtn.Visibility = Visibility.Visible;
            StatusText.Text = "下载失败，请重试。";
        }
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void IgnoreBtn_Click(object sender, RoutedEventArgs e)
    {
        Ignored = true;
        DialogResult = false;
        Close();
    }

    /// <summary>
    /// 把发布说明的 Markdown 拆成一行一条：标题井号去掉、列表符号换圆点、连续空行压成一个。
    /// 强调符号 `**` 保留给渲染层，它决定这行要不要加粗。
    /// </summary>
    internal static List<string> PrepareLines(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var output = new List<string>(lines.Length);

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();

            if (line.Length == 0)
            {
                // 连续空行压成一个，说明文本不需要段落间距那么夸张
                if (output.Count > 0 && output[^1].Length != 0)
                    output.Add("");
                continue;
            }

            var trimmed = line.TrimStart();

            if (trimmed.StartsWith("###", StringComparison.Ordinal))
                // 小标题加粗：分段头（新增 / 修复 / 调整）只去井号会和条目撞成同级
                trimmed = "**" + trimmed.TrimStart('#').Trim() + "**";
            else if (trimmed.StartsWith("##", StringComparison.Ordinal))
                trimmed = trimmed.TrimStart('#').Trim();
            else if (trimmed.StartsWith("#", StringComparison.Ordinal))
                trimmed = trimmed.TrimStart('#').Trim();
            else if (trimmed.StartsWith("- ", StringComparison.Ordinal)
                     || trimmed.StartsWith("* ", StringComparison.Ordinal))
                trimmed = "· " + trimmed[2..];

            output.Add(trimmed);
        }

        while (output.Count > 0 && output[^1].Length == 0)
            output.RemoveAt(output.Count - 1);

        return output;
    }

    /// <summary>首行是不是「x.y.z (日期)」这种版本标题。</summary>
    private static bool LooksLikeVersionLine(string line)
    {
        var head = line.Split(' ')[0];
        var parts = head.Split('.');
        if (parts.Length != 3)
            return false;

        foreach (var part in parts)
        {
            if (part.Length == 0)
                return false;

            foreach (var c in part)
            {
                if (!char.IsDigit(c))
                    return false;
            }
        }

        return true;
    }

    /// <summary>纯文本版：同上，再去掉强调与行内代码标记。测试与兜底用。</summary>
    internal static string ToPlainText(string markdown)
        => string.Join("\n", PrepareLines(markdown))
            .Replace("**", "")
            .Replace("`", "");
}
