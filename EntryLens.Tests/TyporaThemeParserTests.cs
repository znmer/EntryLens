using System.Windows.Media;
using EntryLens.Services.Markdown;
using Xunit;

namespace EntryLens.Tests;

/// <summary>
/// Typora 主题是整份网页 CSS，解析器只该取正文排版那一小部分。
/// 最容易出错的是把 `::selection` 这类伪类当成「无选择器」，结果把高亮色写成正文色
/// （Night 主题第一次解析就是这么坏的），所以这条单独锁。
/// </summary>
public class TyporaThemeParserTests
{
    private const string Css = """
        :root {
          --bg-color: #ffffff;
          --text-color: #333333;
        }
        ::selection { color: #ff0000; background: #ffee00; }
        #write { color: #333333; max-width: 860px; }
        body { background-color: #ffffff; color: #333333; font-size: 16px; }
        h1 { color: #111111; font-size: 2em; }
        """;

    [Fact]
    public void 伪类规则不影响正文颜色()
    {
        var theme = TyporaThemeParser.ParseCss(Css, "t", "T", null);

        Assert.Equal(Color.FromRgb(0x33, 0x33, 0x33), theme.Foreground);
        Assert.NotEqual(Color.FromRgb(0xFF, 0x00, 0x00), theme.Foreground);
    }

    [Fact]
    public void 浅色背景判为非深色()
    {
        var theme = TyporaThemeParser.ParseCss(Css, "t", "T", null);

        Assert.False(theme.IsDark);
        Assert.Equal(Colors.White, theme.Background);
    }

    [Fact]
    public void 深色背景判为深色()
    {
        var theme = TyporaThemeParser.ParseCss(
            "body { background-color: #1e1e1e; color: #d4d4d4; }", "d", "D", null);

        Assert.True(theme.IsDark);
        Assert.Equal(Color.FromRgb(0xD4, 0xD4, 0xD4), theme.Foreground);
    }

    [Fact]
    public void 后代选择器的局部颜色不套到全局()
    {
        var theme = TyporaThemeParser.ParseCss("""
            body { background-color: #ffffff; color: #333333; }
            #write h1 { color: #ff0000; }
            """, "t", "T", null);

        Assert.Equal(Color.FromRgb(0x33, 0x33, 0x33), theme.Foreground);
    }

    [Fact]
    public void 字体名剥掉important标记()
    {
        var theme = TyporaThemeParser.ParseCss(
            "body { font-family: \"JetBrains Mono\", monospace !important; }", "f", "F", null);

        Assert.Contains("JetBrains Mono", theme.FontFamily);
        Assert.DoesNotContain("!", theme.FontFamily);
    }

    [Fact]
    public void 空CSS给出可用的默认主题而不是崩掉()
    {
        var theme = TyporaThemeParser.ParseCss("", "empty", "Empty", null);

        Assert.Equal("empty", theme.Id);
        Assert.Equal(Colors.White, theme.Background);
        Assert.NotEmpty(theme.FontFamily);
    }

    [Theory]
    [InlineData("github", "GitHub")]
    [InlineData("vue-dark", "Vue Dark")]
    [InlineData("night_owl", "Night Owl")]
    [InlineData("", "未命名")]
    public void 主题显示名按固定规则美化(string stem, string expected)
    {
        Assert.Equal(expected, TyporaThemeParser.PrettifyName(stem));
    }
}
