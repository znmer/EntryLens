using System.Globalization;
using System.Windows.Media;

namespace EntryLens.Services.Markdown;

/// <summary>
/// CSS 颜色写法 → WPF Color，以及配色推导用的小工具。
/// 只覆盖 Typora 主题里实际会出现的写法：hex / rgb() / rgba() / 常用颜色名。
/// </summary>
internal static class ColorUtil
{
    private static readonly Dictionary<string, Color> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["white"] = Colors.White,
        ["black"] = Colors.Black,
        ["red"] = Color.FromRgb(0xFF, 0x00, 0x00),
        ["green"] = Color.FromRgb(0x00, 0x80, 0x00),
        ["blue"] = Color.FromRgb(0x00, 0x00, 0xFF),
        ["gray"] = Color.FromRgb(0x80, 0x80, 0x80),
        ["grey"] = Color.FromRgb(0x80, 0x80, 0x80),
        ["silver"] = Color.FromRgb(0xC0, 0xC0, 0xC0),
        ["whitesmoke"] = Color.FromRgb(0xF5, 0xF5, 0xF5),
        ["gainsboro"] = Color.FromRgb(0xDC, 0xDC, 0xDC),
        ["lightgray"] = Color.FromRgb(0xD3, 0xD3, 0xD3),
        ["lightgrey"] = Color.FromRgb(0xD3, 0xD3, 0xD3),
        ["darkgray"] = Color.FromRgb(0xA9, 0xA9, 0xA9),
        ["darkgrey"] = Color.FromRgb(0xA9, 0xA9, 0xA9),
        ["dimgray"] = Color.FromRgb(0x69, 0x69, 0x69),
        ["dimgrey"] = Color.FromRgb(0x69, 0x69, 0x69),
        ["ivory"] = Color.FromRgb(0xFF, 0xFF, 0xF0),
        ["snow"] = Color.FromRgb(0xFF, 0xFA, 0xFA),
        ["seashell"] = Color.FromRgb(0xFF, 0xF5, 0xEE),
        ["beige"] = Color.FromRgb(0xF5, 0xF5, 0xDC),
        ["navy"] = Color.FromRgb(0x00, 0x00, 0x80),
        ["teal"] = Color.FromRgb(0x00, 0x80, 0x80),
        ["olive"] = Color.FromRgb(0x80, 0x80, 0x00),
        ["orange"] = Color.FromRgb(0xFF, 0xA5, 0x00),
        ["purple"] = Color.FromRgb(0x80, 0x00, 0x80),
        ["maroon"] = Color.FromRgb(0x80, 0x00, 0x00),
        ["gold"] = Color.FromRgb(0xFF, 0xD7, 0x00),
        ["brown"] = Color.FromRgb(0xA5, 0x2A, 0x2A),
        ["skyblue"] = Color.FromRgb(0x87, 0xCE, 0xEB),
        ["steelblue"] = Color.FromRgb(0x46, 0x82, 0xB4),
        ["whitesmoking"] = Color.FromRgb(0xF5, 0xF5, 0xF5),
    };

    /// <summary>
    /// 解析一个 CSS 颜色值。半透明颜色会按 <paramref name="backdrop"/> 合成（WPF 的 FlowDocument 不做 alpha 合成，
    /// 直接给半透明刷子会叠出奇怪的效果，所以这里先算成不透明色）。
    /// </summary>
    public static bool TryParse(string? text, Color backdrop, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var s = text.Trim().Trim('\'', '"').ToLowerInvariant();

        if (s is "transparent" or "none" or "inherit" or "initial" or "currentcolor")
            return false;

        if (s.StartsWith('#'))
            return TryParseHex(s, backdrop, out color);

        if (s.StartsWith("rgb", StringComparison.Ordinal))
            return TryParseFunction(s, backdrop, out color);

        if (Named.TryGetValue(s, out var named))
        {
            color = named;
            return true;
        }

        // hsl() 之类没实现，宁可回退到主题默认色，也不猜
        return false;
    }

    private static bool TryParseHex(string s, Color backdrop, out Color color)
    {
        color = default;
        var hex = s[1..];
        if (hex.Length is 3 or 4)
            hex = string.Concat(hex.Select(c => new string(c, 2)));

        if (hex.Length is not (6 or 8))
            return false;

        if (!byte.TryParse(hex[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) ||
            !byte.TryParse(hex[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) ||
            !byte.TryParse(hex[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            return false;

        if (hex.Length == 8 &&
            byte.TryParse(hex[6..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var a) &&
            a < 255)
        {
            color = Composite(Color.FromArgb(a, r, g, b), backdrop);
            return true;
        }

        color = Color.FromRgb(r, g, b);
        return true;
    }

    private static bool TryParseFunction(string s, Color backdrop, out Color color)
    {
        color = default;

        var open = s.IndexOf('(');
        var close = s.LastIndexOf(')');
        if (open < 0 || close < open)
            return false;

        var parts = s[(open + 1)..close]
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 3)
            return false;

        if (!TryChannel(parts[0], out var r) ||
            !TryChannel(parts[1], out var g) ||
            !TryChannel(parts[2], out var b))
            return false;

        var a = 1.0;
        if (parts.Length >= 4)
            double.TryParse(parts[3].TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out a);

        var alpha = Math.Clamp(a > 1 ? a / 255.0 : a, 0, 1);
        color = alpha >= 0.999
            ? Color.FromRgb(r, g, b)
            : Composite(Color.FromArgb((byte)Math.Round(alpha * 255), r, g, b), backdrop);
        return true;
    }

    private static bool TryChannel(string text, out byte value)
    {
        value = 0;
        var t = text.Trim();

        double parsed;
        if (t.EndsWith('%'))
        {
            if (!double.TryParse(t[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
                return false;
            parsed = pct * 2.55;
        }
        else if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
        {
            return false;
        }

        value = (byte)Math.Clamp(Math.Round(parsed), 0, 255);
        return true;
    }

    /// <summary>把半透明色压到背景上，得到等效的不透明色。</summary>
    public static Color Composite(Color fg, Color bg)
    {
        if (fg.A == 255)
            return fg;

        var a = fg.A / 255.0;
        return Color.FromRgb(
            (byte)Math.Round(fg.R * a + bg.R * (1 - a)),
            (byte)Math.Round(fg.G * a + bg.G * (1 - a)),
            (byte)Math.Round(fg.B * a + bg.B * (1 - a)));
    }

    /// <summary>线性插值配色；t=0 取 a，t=1 取 b。用来推导「比正文淡一点的灰」。</summary>
    public static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    public static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

    /// <summary>相对亮度（0 = 全黑，1 = 全白），用来判断主题是深色还是浅色。</summary>
    public static double Luminance(Color c)
        => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

    public static SolidColorBrush Brush(Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }
}
