using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using MdXaml;

namespace EntryLens.Services.Markdown;

/// <summary>
/// 把 <see cref="MarkdownTheme"/> 落到 MdXaml 的渲染结果上。
///
/// 分两步：
/// ① 样式表：以 MdXaml 自带的 Compact 为基底（保留它算好的标题层级、行内代码等），
///    只覆盖字体/字号/正文色；
/// ② 后处理：MdXaml 给每个元素挂了 Tag（Heading1 / CodeSpan / Blockquote / CodeBlock），
///    渲染完一遍后按 Tag 逐块改颜色。标题和小标题在 MdXaml 内部是硬编码的黑色，
///    只有事后改局部值才能压过它。
/// </summary>
public sealed class MarkdownThemeApplier
{
    private readonly MarkdownThemeCatalog _catalog;
    private readonly AppSettings _settings;
    private readonly Dictionary<string, Style> _styles = new(StringComparer.OrdinalIgnoreCase);

    public MarkdownThemeApplier(MarkdownThemeCatalog catalog, AppSettings settings)
    {
        _catalog = catalog;
        _settings = settings;
    }

    public MarkdownThemeCatalog Catalog => _catalog;

    /// <summary>当前设置选中的主题（默认主题会跟随界面深浅色）。</summary>
    public MarkdownTheme CurrentTheme => _catalog.Resolve(_settings.MarkdownTheme, UiIsDark());

    /// <summary>界面当前是不是深色（默认主题据此选浅色/深色版本）。</summary>
    public bool UiIsDark()
    {
        if (_settings.Theme == ThemeMode.Dark)
            return true;
        if (_settings.Theme == ThemeMode.Light)
            return false;

        try
        {
            return Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme()
                == Wpf.Ui.Appearance.ApplicationTheme.Dark;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>取（并缓存）某套主题对应的 FlowDocument 样式。</summary>
    public Style GetDocumentStyle(MarkdownTheme theme)
    {
        var key = $"{theme.Id}|{theme.IsDark}|{theme.FontFamily}";
        if (_styles.TryGetValue(key, out var cached))
            return cached;

        var style = new Style(typeof(FlowDocument), MarkdownStyle.Compact);

        style.Setters.Add(new Setter(TextElement.FontFamilyProperty, new FontFamily(theme.FontFamily)));
        style.Setters.Add(new Setter(TextElement.FontSizeProperty, 12.0));
        style.Setters.Add(new Setter(TextElement.ForegroundProperty, ColorUtil.Brush(theme.Foreground)));
        style.Setters.Add(new Setter(FlowDocument.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(FlowDocument.PagePaddingProperty, new Thickness(0)));

        _styles[key] = style;
        return style;
    }

    /// <summary>按主题给渲染好的文档重新上色（幂等，每次重排后调用即可）。</summary>
    public void ApplyToDocument(FlowDocument? doc, MarkdownTheme theme)
    {
        if (doc is null)
            return;

        var baseSize = doc.FontSize > 0 ? doc.FontSize : 12;
        ApplyBlocks(doc.Blocks, theme, baseSize);
    }

    private void ApplyBlocks(BlockCollection blocks, MarkdownTheme theme, double baseSize)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case Paragraph paragraph:
                {
                    var heading = HeadingLevel(paragraph);
                    if (heading > 0)
                        ApplyHeading(paragraph, heading, theme, baseSize);

                    ApplyInlines(paragraph.Inlines, theme, heading > 0);
                    break;
                }

                case Section section:
                    if ((section.Tag as string) == "Blockquote")
                        ApplyQuote(section, theme);

                    ApplyBlocks(section.Blocks, theme, baseSize);
                    break;

                case List list:
                    foreach (var item in list.ListItems)
                        ApplyBlocks(item.Blocks, theme, baseSize);
                    break;

                case Table table:
                    ApplyTable(table, theme);
                    foreach (var group in table.RowGroups)
                        foreach (var row in group.Rows)
                            foreach (var cell in row.Cells)
                                ApplyBlocks(cell.Blocks, theme, baseSize);
                    break;

                case BlockUIContainer { Child: TextEditor editor }:
                    ApplyCodeBlock(editor, theme, baseSize);
                    break;
            }
        }
    }

    private static void ApplyInlines(InlineCollection inlines, MarkdownTheme theme, bool inHeading)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case Run run:
                    if ((run.Tag as string) == "CodeSpan")
                    {
                        run.Foreground = ColorUtil.Brush(theme.CodeForeground);
                        run.Background = ColorUtil.Brush(theme.CodeBackground);
                        run.FontFamily = new FontFamily(theme.MonoFontFamily);
                    }
                    else if (inHeading)
                    {
                        // 标题里的 Run 自带 MdXaml 写死的黑色，必须逐个覆盖
                        run.Foreground = ColorUtil.Brush(theme.HeadingColor ?? theme.Foreground);
                    }

                    break;

                case Hyperlink link:
                    link.Foreground = ColorUtil.Brush(theme.Link);
                    break;

                case Span span:
                    ApplyInlines(span.Inlines, theme, inHeading);
                    break;
            }
        }
    }

    private static int HeadingLevel(Paragraph paragraph)
    {
        if (paragraph.Tag is not string tag || !tag.StartsWith("Heading", StringComparison.Ordinal))
            return 0;

        return int.TryParse(tag["Heading".Length..], out var level) && level is >= 1 and <= 6 ? level : 0;
    }

    private static void ApplyHeading(Paragraph paragraph, int level, MarkdownTheme theme, double baseSize)
    {
        // 弹窗只有 460px 宽，完全照搬 Typora 的 2.25em 会把一屏塞满，这里按级别收一点
        var cap = level switch { 1 => 1.65, 2 => 1.42, 3 => 1.22, 4 => 1.1, _ => 1.0 };
        var em = level - 1 < theme.HeadingEm.Length ? theme.HeadingEm[level - 1] : 1;

        paragraph.FontSize = Math.Round(baseSize * Math.Min(Math.Max(em, 0.95), cap), 1);
        paragraph.FontWeight = level switch
        {
            <= 3 => FontWeights.Bold,
            4 => FontWeights.SemiBold,
            _ => FontWeights.Normal,
        };

        paragraph.Foreground = ColorUtil.Brush(level >= 6 ? theme.Muted : theme.HeadingColor ?? theme.Foreground);

        if (level <= 2 && theme.UnderlineHeadings)
        {
            paragraph.BorderThickness = new Thickness(0, 0, 0, 1);
            paragraph.BorderBrush = ColorUtil.Brush(theme.HeaderRule);
            paragraph.Padding = new Thickness(0, 0, 0, 4);
            paragraph.Margin = new Thickness(0, 10, 0, 6);
        }
        else if (level <= 2)
        {
            paragraph.Margin = new Thickness(0, 10, 0, 4);
        }
    }

    private static void ApplyQuote(Section section, MarkdownTheme theme)
    {
        section.BorderThickness = new Thickness(3, 0, 0, 0);
        section.BorderBrush = ColorUtil.Brush(theme.Border);
        section.Foreground = ColorUtil.Brush(theme.QuoteForeground);
        section.Background = Brushes.Transparent;
        section.Padding = new Thickness(12, 2, 0, 2);
        section.Margin = new Thickness(0, 4, 0, 10);
    }

    private static void ApplyCodeBlock(TextEditor editor, MarkdownTheme theme, double baseSize)
    {
        editor.Background = ColorUtil.Brush(theme.CodeBackground);
        editor.Foreground = ColorUtil.Brush(theme.CodeForeground);
        editor.FontFamily = new FontFamily(theme.MonoFontFamily);
        editor.FontSize = Math.Round(baseSize * 0.98, 1);
        editor.BorderThickness = new Thickness(0, 1, 0, 1);
        editor.BorderBrush = ColorUtil.Brush(theme.Border);
        editor.Padding = new Thickness(8, 4, 8, 4);

        // 深色主题下关掉语法高亮：MdXaml 用的配色是给浅色底设计的，
        // 深色底上关键词会变成一片看不清的暗蓝/墨绿。
        if (theme.IsDark)
            editor.SyntaxHighlighting = null;
    }

    private static void ApplyTable(Table table, MarkdownTheme theme)
    {
        var border = ColorUtil.Brush(theme.Border);

        table.BorderBrush = border;
        table.BorderThickness = new Thickness(1);

        var rowIndex = 0;
        foreach (var group in table.RowGroups)
        {
            foreach (var row in group.Rows)
            {
                foreach (var cell in row.Cells)
                {
                    cell.BorderBrush = border;
                    cell.BorderThickness = new Thickness(0.5);

                    // 显式给每一格上色：MdXaml 的表格行有自己的模板，留空会出现一整行白底
                    if (rowIndex == 0)
                    {
                        cell.Background = ColorUtil.Brush(theme.TableHeaderBackground);
                        cell.FontWeight = FontWeights.SemiBold;
                    }
                    else
                    {
                        cell.Background = Brushes.Transparent;
                    }
                }

                rowIndex++;
            }
        }
    }
}
