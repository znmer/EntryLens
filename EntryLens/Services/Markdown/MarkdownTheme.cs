using System.Windows;
using System.Windows.Media;

namespace EntryLens.Services.Markdown;

/// <summary>
/// 一套 Markdown 排版参数：颜色、字体、标题层级大小。
/// 可以由 Typora 的 css 解析出来（<see cref="TyporaThemeParser"/>），也可以是内置的默认样式。
/// </summary>
public sealed class MarkdownTheme
{
    /// <summary>主题标识：空字符串表示「默认（跟随界面主题）」。</summary>
    public string Id { get; init; } = "";

    public string DisplayName { get; init; } = "默认";

    /// <summary>来源 css 路径；默认主题为 null。</summary>
    public string? SourcePath { get; init; }

    public bool IsDark { get; init; }

    public Color Background { get; init; } = Colors.White;

    public Color Foreground { get; init; } = Color.FromRgb(0x23, 0x23, 0x23);

    /// <summary>次要文字（引用、小标题、界面上的灰字）。</summary>
    public Color Muted { get; init; } = Color.FromRgb(0x8A, 0x8A, 0x8A);

    public Color Link { get; init; } = Color.FromRgb(0x2B, 0x6C, 0xB0);

    /// <summary>表格线、代码块边框这类细线。</summary>
    public Color Border { get; init; } = Color.FromRgb(0xE2, 0xE2, 0xE2);

    /// <summary>标题下划线的颜色。</summary>
    public Color HeaderRule { get; init; } = Color.FromRgb(0xEC, 0xEC, 0xEC);

    public Color CodeBackground { get; init; } = Color.FromRgb(0xF1, 0xF2, 0xF4);

    public Color CodeForeground { get; init; } = Color.FromRgb(0x9C, 0x27, 0xB0);

    public Color QuoteForeground { get; init; } = Color.FromRgb(0x6A, 0x6A, 0x6A);

    public Color TableHeaderBackground { get; init; } = Color.FromRgb(0xF5, 0xF5, 0xF5);

    public string FontFamily { get; init; } = "Microsoft YaHei UI, Segoe UI";

    public string MonoFontFamily { get; init; } = "Cascadia Mono, Consolas, Courier New";

    /// <summary>h1~h6 相对正文的字号倍数（对应 CSS 里的 em）。</summary>
    public double[] HeadingEm { get; init; } = { 2.25, 1.75, 1.5, 1.25, 1, 1 };

    /// <summary>标题统一颜色；null 表示跟随正文色。</summary>
    public Color? HeadingColor { get; init; }

    /// <summary>h1/h2 是否带下划线（Typora 的 GitHub / Vue 主题都带）。</summary>
    public bool UnderlineHeadings { get; init; } = true;

    public bool IsDefault => string.IsNullOrEmpty(Id);

    /// <summary>
    /// 内置默认主题：浅色/深色两套，用来跟随界面主题。
    /// 数值沿用旧版弹窗的观感（正文 #232323、白底、灰字 #8A8A8A）。
    /// </summary>
    public static MarkdownTheme CreateDefault(bool dark) => dark
        ? new MarkdownTheme
        {
            Id = "",
            DisplayName = "默认",
            IsDark = true,
            Background = Color.FromRgb(0x20, 0x20, 0x20),
            Foreground = Color.FromRgb(0xE6, 0xE6, 0xE6),
            Muted = Color.FromRgb(0x9A, 0x9A, 0x9A),
            Link = Color.FromRgb(0x6C, 0xB6, 0xF0),
            Border = Color.FromRgb(0x3A, 0x3A, 0x3A),
            HeaderRule = Color.FromRgb(0x38, 0x38, 0x38),
            CodeBackground = Color.FromRgb(0x2C, 0x2C, 0x2C),
            CodeForeground = Color.FromRgb(0xD9, 0xA0, 0xE0),
            QuoteForeground = Color.FromRgb(0xA8, 0xA8, 0xA8),
            TableHeaderBackground = Color.FromRgb(0x2A, 0x2A, 0x2A),
        }
        : new MarkdownTheme
        {
            Id = "",
            DisplayName = "默认",
            IsDark = false,
            Background = Colors.White,
            Foreground = Color.FromRgb(0x23, 0x23, 0x23),
            Muted = Color.FromRgb(0x8A, 0x8A, 0x8A),
            Link = Color.FromRgb(0x2B, 0x6C, 0xB0),
            Border = Color.FromRgb(0xE4, 0xE4, 0xE4),
            HeaderRule = Color.FromRgb(0xEC, 0xEC, 0xEC),
            CodeBackground = Color.FromRgb(0xF1, 0xF2, 0xF4),
            CodeForeground = Color.FromRgb(0x9C, 0x27, 0xB0),
            QuoteForeground = Color.FromRgb(0x6A, 0x6A, 0x6A),
            TableHeaderBackground = Color.FromRgb(0xF5, 0xF5, 0xF5),
        };

    /// <summary>
    /// 结果弹窗外壳（顶栏、原文框、按钮、边框）用的一组画刷。
    /// 键名与 ResultPopupWindow.xaml 里的 DynamicResource 一一对应。
    /// </summary>
    public ResourceDictionary CreatePopupPalette()
    {
        var bg = Background;
        var fg = Foreground;

        return new ResourceDictionary
        {
            ["El.PopupBg"] = ColorUtil.Brush(ColorUtil.WithAlpha(bg, IsDark ? (byte)0xF7 : (byte)0xFA)),
            ["El.PopupBorder"] = ColorUtil.Brush(ColorUtil.WithAlpha(ColorUtil.Mix(fg, bg, 0.75), IsDark ? (byte)0x40 : (byte)0x22)),
            ["El.PopupFg"] = ColorUtil.Brush(fg),
            ["El.PopupMuted"] = ColorUtil.Brush(Muted),
            ["El.PopupDivider"] = ColorUtil.Brush(ColorUtil.WithAlpha(ColorUtil.Mix(fg, bg, 0.82), IsDark ? (byte)0x38 : (byte)0x14)),
            ["El.PopupSourceBg"] = ColorUtil.Brush(ColorUtil.Mix(fg, bg, IsDark ? 0.90 : 0.955)),
            ["El.PopupSourceFg"] = ColorUtil.Brush(ColorUtil.Mix(fg, bg, 0.25)),
            ["El.PopupButtonFg"] = ColorUtil.Brush(ColorUtil.Mix(fg, bg, 0.35)),
            ["El.PopupHover"] = ColorUtil.Brush(ColorUtil.WithAlpha(fg, 0x14)),
            ["El.PopupHoverPressed"] = ColorUtil.Brush(ColorUtil.WithAlpha(fg, 0x24)),
            ["El.PopupNoticeFg"] = ColorUtil.Brush(IsDark
                ? Color.FromRgb(0xE0, 0xB4, 0x70)
                : Color.FromRgb(0x8A, 0x6D, 0x3B)),
        };
    }
}
