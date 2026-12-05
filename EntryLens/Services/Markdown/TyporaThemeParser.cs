using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace EntryLens.Services.Markdown;

/// <summary>
/// 把 Typora 主题的 css 读成 <see cref="MarkdownTheme"/>。
///
/// Typora 主题是一份完整网页的 CSS（含侧边栏、打印样式、字体文件声明），
/// 这里只取「正文排版」相关的那一小部分：正文/标题/代码/引用/表格/链接的颜色与字号，
/// 其余（布局、动画、滚动条）与结果弹窗无关，直接忽略。
/// </summary>
public static class TyporaThemeParser
{
    private enum Kind
    {
        Ignore,
        Body,
        Paragraph,
        Heading1,
        Heading2,
        Heading3,
        Heading4,
        Heading5,
        Heading6,
        Link,
        Code,
        Fence,
        Quote,
        Table,
        TableHeader,
        Rule,
    }

    private static readonly double[] DefaultEm = { 2.25, 1.75, 1.5, 1.25, 1.0, 1.0 };

    private static readonly HashSet<string> GenericFamilies = new(StringComparer.OrdinalIgnoreCase)
    {
        "sans-serif", "serif", "monospace", "cursive", "fantasy",
        "system-ui", "-apple-system", "inherit", "initial", "unset", "auto",
    };

    public static MarkdownTheme ParseFile(string path, string? id = null)
    {
        var css = File.ReadAllText(path, Encoding.UTF8);
        var stem = Path.GetFileNameWithoutExtension(path);
        return ParseCss(css, id ?? stem, PrettifyName(stem), path);
    }

    public static MarkdownTheme ParseCss(string css, string id, string displayName, string? path)
    {
        var rules = ReadRules(css);

        // ① :root 里的自定义属性（--bg-color 这类），供 var() 解析
        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in rules)
            foreach (var (key, value) in rule.Declarations)
                if (key.StartsWith("--", StringComparison.Ordinal))
                    vars[key] = value;

        // ② 归一化后按「选择器 → 声明字典」合并，文件顺序即层叠顺序（后面的覆盖前面的）
        var maps = new Dictionary<Kind, Dictionary<string, string>>();
        foreach (var rule in rules)
        {
            var kind = Classify(rule.Selector);
            if (kind == Kind.Ignore)
                continue;

            if (!maps.TryGetValue(kind, out var target))
                maps[kind] = target = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var (key, value) in rule.Declarations)
                target[key] = ResolveVars(value, vars);
        }

        // ③ 取色。先用背景色定深浅，后续半透明色都压在它上面合成。
        var bodyBg = ColorOrNull(Val(maps, Kind.Body, "background-color", "background")
                                 ?? vars.GetValueOrDefault("--bg-color"), Colors.White);
        var background = bodyBg ?? Colors.White;
        var isDark = ColorUtil.Luminance(background) < 0.45;

        var foreground = ColorOrNull(Val(maps, Kind.Body, "color")
                                     ?? vars.GetValueOrDefault("--text-color"), background)
                         ?? (isDark ? Color.FromRgb(0xDC, 0xDC, 0xDC) : Color.FromRgb(0x33, 0x33, 0x33));

        var basePx = LengthOrNull(Val(maps, Kind.Body, "font-size")) ?? 16;

        var headingEm = new double[6];
        var headingColor = (Color?)null;
        var underline = false;
        for (var i = 0; i < 6; i++)
        {
            var kind = (Kind)((int)Kind.Heading1 + i);
            headingEm[i] = ToEm(Val(maps, kind, "font-size"), basePx) ?? DefaultEm[i];

            if (headingColor is null)
                headingColor = ColorOrNull(Val(maps, kind, "color"), background);

            if (i < 2 && HasBottomBorder(maps, kind))
                underline = true;
        }

        var codeBg = ColorOrNull(Val(maps, Kind.Code, "background-color", "background"), background);
        var fenceBg = ColorOrNull(Val(maps, Kind.Fence, "background-color", "background"), background);
        var codeFg = ColorOrNull(Val(maps, Kind.Fence, "color"), background)
                     ?? ColorOrNull(Val(maps, Kind.Code, "color"), background);

        var quoteFg = ColorOrNull(Val(maps, Kind.Quote, "color"), background);
        var link = ColorOrNull(Val(maps, Kind.Link, "color"), background);
        var tableBorder = BorderColor(maps, Kind.Table, background)
                          ?? BorderColor(maps, Kind.TableHeader, background);

        var theme = new MarkdownTheme
        {
            Id = id,
            DisplayName = displayName,
            SourcePath = path,
            IsDark = isDark,
            Background = background,
            Foreground = foreground,
            Muted = quoteFg ?? ColorUtil.Mix(foreground, background, 0.45),
            Link = link ?? (isDark ? Color.FromRgb(0x6C, 0xB6, 0xF0) : Color.FromRgb(0x2F, 0x6F, 0xBF)),
            Border = tableBorder ?? ColorUtil.Mix(foreground, background, 0.84),
            HeaderRule = BorderColor(maps, Kind.Heading1, background)
                         ?? BorderColor(maps, Kind.Heading2, background)
                         ?? ColorUtil.Mix(foreground, background, 0.86),
            CodeBackground = codeBg ?? fenceBg ?? ColorUtil.Mix(foreground, background, isDark ? 0.88 : 0.93),
            CodeForeground = codeFg ?? foreground,
            QuoteForeground = quoteFg ?? ColorUtil.Mix(foreground, background, 0.45),
            TableHeaderBackground = ColorOrNull(
                                        Val(maps, Kind.TableHeader, "background-color", "background"), background)
                                    ?? ColorUtil.Mix(foreground, background, isDark ? 0.88 : 0.94),
            FontFamily = Family(Val(maps, Kind.Body, "font-family"))
                         ?? "Microsoft YaHei UI, Segoe UI",
            MonoFontFamily = MonoFamily(
                Val(maps, Kind.Fence, "font-family") ?? Val(maps, Kind.Code, "font-family")),
            HeadingEm = headingEm,
            HeadingColor = headingColor,
            UnderlineHeadings = underline,
        };

        return theme;
    }

    /// <summary>github → GitHub、vue-dark → Vue Dark。文件名直接当显示名太丑。</summary>
    public static string PrettifyName(string stem)
    {
        if (string.IsNullOrWhiteSpace(stem))
            return "未命名";

        var words = stem.Replace('_', '-').Split('-', StringSplitOptions.RemoveEmptyEntries);
        var text = string.Join(" ", words.Select(w => w.Length <= 2
            ? w.ToUpperInvariant()
            : char.ToUpperInvariant(w[0]) + w[1..]));

        // 常见主题名的固定写法
        return text switch
        {
            "Github" => "GitHub",
            "Github Dark" => "GitHub Dark",
            "Vue Dark" => "Vue Dark",
            "Old Themes" => "Old Themes",
            _ => text,
        };
    }

    // ===== css 解析 =====

    private sealed record CssRule(string Selector, Dictionary<string, string> Declarations);

    private static List<CssRule> ReadRules(string css)
    {
        css = Regex.Replace(css, @"/\*.*?\*/", " ", RegexOptions.Singleline);
        css = StripAtRules(css);

        var rules = new List<CssRule>();
        foreach (Match match in Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}"))
        {
            var selector = match.Groups[1].Value;
            var declarations = ParseDeclarations(match.Groups[2].Value);
            if (declarations.Count > 0)
                rules.Add(new CssRule(selector, declarations));
        }

        return rules;
    }

    /// <summary>去掉 @import / @font-face / @media 这类整块规则（弹窗里它们不起作用，还会带坏括号配对）。</summary>
    private static string StripAtRules(string css)
    {
        var sb = new StringBuilder(css.Length);
        var i = 0;

        while (i < css.Length)
        {
            if (css[i] != '@')
            {
                sb.Append(css[i]);
                i++;
                continue;
            }

            var j = i + 1;
            while (j < css.Length && (char.IsLetterOrDigit(css[j]) || css[j] is '-' or '_'))
                j++;

            var depth = 0;
            while (j < css.Length)
            {
                var c = css[j];
                if (c == '{')
                {
                    depth++;
                }
                else if (c == '}')
                {
                    depth--;
                    j++;
                    if (depth <= 0)
                        break;
                    continue;
                }
                else if (c == ';' && depth == 0)
                {
                    j++;
                    break;
                }

                j++;
            }

            i = j;
        }

        return sb.ToString();
    }

    private static Dictionary<string, string> ParseDeclarations(string body)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in body.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = item.IndexOf(':');
            if (colon <= 0)
                continue;

            var key = item[..colon].Trim().ToLowerInvariant();
            var value = item[(colon + 1)..].Trim();

            if (key.Length == 0 || value.Length == 0)
                continue;

            result[key] = value;
        }

        return result;
    }

    private static Kind Classify(string rawSelector)
    {
        foreach (var one in rawSelector.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var kind = ClassifyOne(one);
            if (kind != Kind.Ignore)
                return kind;
        }

        return Kind.Ignore;
    }

    /// <summary>
    /// 只认「整条选择器就是一个元素」的规则。带后代/子代/伪类的（#write &gt; ul:first-child 之类）
    /// 一律忽略，宁可不完美，也不能把局部规则套到全局。
    /// </summary>
    private static Kind ClassifyOne(string selector)
    {
        var s = selector.Trim().ToLowerInvariant();
        if (s.Length == 0)
            return Kind.Ignore;

        // 带伪类/伪元素的规则一律不认：::-moz-selection 这类看着像「无选择器」，
        // 一旦漏进来就会把高亮色写成正文色（Night 主题第一次解析失败就是这么来的）。
        if (s.Contains(':'))
            return Kind.Ignore;

        s = s.Replace("#write", " ");
        s = Regex.Replace(s, @"::?[a-z-]+(\([^)]*\))?", " ");
        s = Regex.Replace(s, @"[\s]+", " ").Trim();

        return s switch
        {
            "" or "body" or "html" or "html body" or "body html" => Kind.Body,
            "p" => Kind.Paragraph,
            "h1" => Kind.Heading1,
            "h2" => Kind.Heading2,
            "h3" => Kind.Heading3,
            "h4" => Kind.Heading4,
            "h5" => Kind.Heading5,
            "h6" => Kind.Heading6,
            "a" => Kind.Link,
            "code" or "tt" or "p code" => Kind.Code,
            ".md-fences" or "pre" or "pre code" => Kind.Fence,
            "blockquote" => Kind.Quote,
            "table" => Kind.Table,
            "th" or "td" or "th td" => Kind.TableHeader,
            "hr" => Kind.Rule,
            _ => Kind.Ignore,
        };
    }

    private static string ResolveVars(string value, IReadOnlyDictionary<string, string> vars)
    {
        for (var guard = 0; guard < 6; guard++)
        {
            if (!value.Contains("var(", StringComparison.OrdinalIgnoreCase))
                return value.Trim();

            var replaced = Regex.Replace(
                value,
                @"var\(\s*(--[\w-]+)\s*(?:,\s*([^()]*(?:\([^()]*\))?[^()]*))?\)",
                m =>
                {
                    var name = m.Groups[1].Value;
                    if (vars.TryGetValue(name, out var v))
                        return v;
                    return m.Groups[2].Success ? m.Groups[2].Value : "";
                },
                RegexOptions.IgnoreCase);

            if (replaced == value)
                break;

            value = replaced;
        }

        return value.Trim();
    }

    // ===== 取值 =====

    private static string? Val(Dictionary<Kind, Dictionary<string, string>> maps, Kind kind, params string[] props)
    {
        if (!maps.TryGetValue(kind, out var map))
            return null;

        foreach (var prop in props)
            if (map.TryGetValue(prop, out var value) && !string.IsNullOrWhiteSpace(value))
                return value;

        return null;
    }

    private static Color? ColorOrNull(string? value, Color backdrop)
        => value is not null && ColorUtil.TryParse(value, backdrop, out var color) ? color : null;

    private static Color? BorderColor(Dictionary<Kind, Dictionary<string, string>> maps, Kind kind, Color backdrop)
    {
        if (!maps.TryGetValue(kind, out var map))
            return null;

        foreach (var prop in new[] { "border-bottom", "border-left", "border", "border-color", "border-top" })
        {
            if (!map.TryGetValue(prop, out var value) || value.Contains("none", StringComparison.OrdinalIgnoreCase))
                continue;

            foreach (var token in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (ColorUtil.TryParse(token, backdrop, out var color))
                    return color;
            }
        }

        return null;
    }

    private static bool HasBottomBorder(Dictionary<Kind, Dictionary<string, string>> maps, Kind kind)
    {
        if (!maps.TryGetValue(kind, out var map))
            return false;

        if (!map.TryGetValue("border-bottom", out var value) && !map.TryGetValue("border-bottom-width", out value))
            return false;

        return !value.Contains("none", StringComparison.OrdinalIgnoreCase) && !value.TrimStart().StartsWith('0');
    }

    private static double? LengthOrNull(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var s = value.Trim().ToLowerInvariant();
        if (s.EndsWith("px", StringComparison.Ordinal))
            s = s[..^2];
        else if (s.EndsWith('%'))
            return null;

        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d > 0 ? d : null;
    }

    private static double? ToEm(string? value, double basePx)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var s = value.Trim().ToLowerInvariant();

        double Parse(int cut) =>
            double.TryParse(s[..^cut], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN;

        // 注意：rem 也以 em 结尾，必须先判 rem
        if (s.EndsWith("rem", StringComparison.Ordinal))
        {
            var d = Parse(3);
            return double.IsNaN(d) ? null : d;
        }

        if (s.EndsWith("em", StringComparison.Ordinal))
        {
            var d = Parse(2);
            return double.IsNaN(d) ? null : d;
        }

        if (s.EndsWith("px", StringComparison.Ordinal))
        {
            var d = Parse(2);
            return double.IsNaN(d) ? null : d / basePx;
        }

        if (s.EndsWith('%'))
        {
            var d = Parse(1);
            return double.IsNaN(d) ? null : d / 100;
        }

        return null;
    }

    /// <summary>把 CSS 的 font-family 列表压成 WPF 的 FontFamily 字符串（去掉通用族名，缺字体时能自动后备）。</summary>
    private static string? Family(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var families = value
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.Replace("!important", "", StringComparison.OrdinalIgnoreCase)
                          .Trim('\'', '"', ' '))
            .Where(x => x.Length > 0 && !GenericFamilies.Contains(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (families.Count == 0)
            return null;

        // 补上中文后备字体，避免选到没有中文字形的英文字体时出现方块
        if (!families.Any(f => f.Contains("YaHei", StringComparison.OrdinalIgnoreCase)
                               || f.Contains("Hei", StringComparison.OrdinalIgnoreCase)
                               || f.Contains("Song", StringComparison.OrdinalIgnoreCase)))
            families.Add("Microsoft YaHei UI");

        return string.Join(", ", families);
    }

    private static string MonoFamily(string? value)
    {
        var family = Family(value);
        return string.IsNullOrWhiteSpace(family)
            ? "Cascadia Mono, Consolas, Courier New, Microsoft YaHei UI"
            : family;
    }
}
