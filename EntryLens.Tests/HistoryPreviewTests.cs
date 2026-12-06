using EntryLens.Services;
using Xunit;

namespace EntryLens.Tests;

/// <summary>
/// 历史页的两个 Preview 是「列表不被长文本撑爆」的唯一保障，
/// 之前靠肉眼比对截图，这里把压平、截断、剥标记的规则锁住。
/// </summary>
public class HistoryPreviewTests
{
    private static HistoryEntry Entry(string query, string answer = "答案")
        => new(1, DateTime.Now, query, answer, "Uia", "test.exe");

    [Fact]
    public void 多行查询压成单行()
    {
        var entry = Entry("第一行\r\n第二行\n第三行\t带制表符");

        Assert.Equal("第一行 第二行 第三行 带制表符", entry.QueryPreview);
    }

    [Fact]
    public void 连续空白折叠成一个空格()
    {
        Assert.Equal("A B", Entry("A    \n\n   B").QueryPreview);
    }

    [Fact]
    public void 超长查询截到120字并加省略号()
    {
        var entry = Entry(new string('a', 200));

        Assert.Equal(121, entry.QueryPreview.Length);
        Assert.EndsWith("…", entry.QueryPreview);
        Assert.StartsWith(new string('a', 120), entry.QueryPreview);
    }

    [Fact]
    public void 恰好120字不加省略号()
    {
        var entry = Entry(new string('b', 120));

        Assert.Equal(120, entry.QueryPreview.Length);
        Assert.DoesNotContain("…", entry.QueryPreview);
    }

    [Fact]
    public void 空白查询显示占位而不是空串()
    {
        Assert.Equal("（空）", Entry("   \r\n\t ").QueryPreview);
    }

    [Fact]
    public void 截断不把一个字符切成两半()
    {
        // 119 个 a 之后紧跟一个代理对字符（emoji）：直接按 char 切 120 会留下孤立代理项，
        // 界面显示成乱码方框。正确做法是保住整个字符，允许略微超过 120。
        var query = new string('a', 119) + "🎃" + "tail";
        var preview = Entry(query).QueryPreview;

        Assert.Equal(119 + 2 + 1, preview.Length);
        Assert.EndsWith("🎃…", preview);
        Assert.DoesNotContain('\uFFFD', preview);
    }

    [Fact]
    public void 答案预览剥掉Markdown标记()
    {
        var entry = Entry("q", "## 标题\n**重点** `code` | 表格");

        var preview = entry.AnswerPreview;

        Assert.DoesNotContain("**", preview);
        Assert.DoesNotContain("#", preview);
        Assert.DoesNotContain("`", preview);
        Assert.DoesNotContain("|", preview);
        Assert.Contains("标题", preview);
        Assert.Contains("重点", preview);
    }

    [Fact]
    public void 没有答案时给出占位()
    {
        Assert.Equal("（无内容）", Entry("q", "  ").AnswerPreview);
    }
}
