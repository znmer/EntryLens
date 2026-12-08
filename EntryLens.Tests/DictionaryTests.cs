using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using EntryLens.Services;
using Xunit;

namespace EntryLens.Tests;

/// <summary>
/// 本地词典：候选边界、开关、来源标记。
/// 这一层没有联网也没有 UI，测试跑得很快，正好用来钉住「什么输入会进词库」这条线。
/// </summary>
public sealed class DictionaryTests : IDisposable
{
    private readonly string _dir;
    private readonly LocalDictionaryService _dictionary;

    public DictionaryTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "entrylens-dict-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);

        Assert.True(DictionaryBootstrapper.Ensure(_dir), "临时词库应当被创建");

        _dictionary = new LocalDictionaryService(Path.Combine(_dir, DictionaryBootstrapper.FileName));
    }

    public void Dispose()
    {
        try
        {
            _dictionary.Reload();
            Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // 临时目录清不掉不影响结论
        }
    }

    [Fact]
    public void BootstrappedDictionary_IsAvailableWithBuiltInEntries()
    {
        Assert.True(_dictionary.IsAvailable);
        Assert.Equal(161, _dictionary.EntryCount);
    }

    [Fact]
    public void Lookup_IsCaseInsensitive()
    {
        Assert.NotNull(_dictionary.Lookup("Variable"));
        Assert.NotNull(_dictionary.Lookup("VARIABLE"));
    }

    [Fact]
    public void Lookup_RequiresWholeWord()
    {
        // 词形变化不在命中范围内，这条边界是故意钉死的：
        // 真要支持复数/时态，得单独加词形还原，而不是让 SQL 模糊匹配。
        Assert.Null(_dictionary.Lookup("variables"));
        Assert.Null(_dictionary.Lookup("queries"));
    }

    [Fact]
    public void DisplayText_NoLongerCarriesSourceFooter()
    {
        var entry = _dictionary.Lookup("variable");
        Assert.NotNull(entry);

        var text = entry!.ToDisplayText();
        Assert.Contains("变量", text);
        Assert.DoesNotContain("本地词典（ECDICT）", text);
    }

    [Theory]
    [InlineData("variable", true)]
    [InlineData("race condition", true)]
    [InlineData("a b c d", true)]
    [InlineData("a b c d e", false)]          // 超过 4 个词视为句子
    [InlineData("第一行\n第二行", false)]      // 含换行
    [InlineData("", false)]
    public void IsDictionaryCandidate_Boundaries(string text, bool expected)
    {
        Assert.Equal(expected, LocalDictionaryService.IsDictionaryCandidate(text));
    }

    [Fact]
    public void IsDictionaryCandidate_LengthLimitIs40()
    {
        Assert.True(LocalDictionaryService.IsDictionaryCandidate(new string('a', 40)));
        Assert.False(LocalDictionaryService.IsDictionaryCandidate(new string('a', 41)));
    }

    [Fact]
    public async Task DictionaryHit_ReportsSourceAndSkipsFallback()
    {
        var (service, chat, _) = BuildChain(enabled: true, skip: false, dictPath: _dictionary.DatabasePath!);
        var context = new QueryContext();

        var text = await Collect(service.QueryStreamAsync("variable", context));

        Assert.Equal(AnswerSource.Dictionary, context.Source);
        Assert.Equal(0, chat.Calls);
        Assert.Contains("变量", text);
    }

    [Fact]
    public async Task DisabledInSettings_GoesToModel()
    {
        var (service, chat, _) = BuildChain(enabled: false, skip: false, dictPath: _dictionary.DatabasePath!);
        var context = new QueryContext();

        await Collect(service.QueryStreamAsync("variable", context));

        Assert.Equal(AnswerSource.Ai, context.Source);
        Assert.Equal(1, chat.Calls);
    }

    [Fact]
    public async Task SkipDictionary_GoesToModelEvenWhenEnabled()
    {
        var (service, chat, _) = BuildChain(enabled: true, skip: true, dictPath: _dictionary.DatabasePath!);
        var context = new QueryContext { SkipDictionary = true };

        await Collect(service.QueryStreamAsync("variable", context));

        Assert.Equal(AnswerSource.Ai, context.Source);
        Assert.Equal(1, chat.Calls);
    }

    [Fact]
    public void Stats_SeparateCandidatesFromRejectedInputs()
    {
        var queries = new List<string>
        {
            "variable",            // 命中
            "Variable",            // 命中（大小写不敏感）
            "variables",           // 候选但未命中
            "库存",                 // 候选但未命中（词库只有英文）
            "a b c d e",           // 超 4 个词
            "第一行\n第二行",        // 含换行
            new string('x', 41),   // 超 40 字
        };

        var report = DictionaryStats.Build(queries, _dictionary, enabled: true);

        Assert.Equal(7, report.Total);
        Assert.Equal(4, report.Candidates);
        Assert.Equal(2, report.Hits);
        Assert.Equal(1, report.SkippedNewline);
        Assert.Equal(1, report.SkippedTooLong);
        Assert.Equal(1, report.SkippedTooManyWords);
        Assert.Equal(0.5, report.HitRate, 3);

        Assert.Contains(report.Misses, m => m.Text == "variables");
        Assert.Contains(report.Misses, m => m.Text == "库存");

        // 报告要能把「命中率低」说成人话，而不是只给数字
        Assert.Contains("命中率", report.ToText());
    }

    private static (IQueryService Chain, FakeChatQuery Chat, LocalDictionaryService Dictionary) BuildChain(
        bool enabled, bool skip, string dictPath)
    {
        var settings = new AppSettings { UseLocalDictionary = enabled };
        var dictionary = new LocalDictionaryService(dictPath);
        var chat = new FakeChatQuery();

        IQueryService chain = new DictionaryQueryService(dictionary, settings, chat);
        return (chain, chat, dictionary);
    }

    private static async Task<string> Collect(IAsyncEnumerable<string> stream)
    {
        var sb = new StringBuilder();
        await foreach (var chunk in stream)
            sb.Append(chunk);

        return sb.ToString();
    }

    /// <summary>假模型：只记被调了几次，回答一个固定串。</summary>
    private sealed class FakeChatQuery : IQueryService
    {
        public int Calls { get; private set; }

        public async IAsyncEnumerable<string> QueryStreamAsync(
            string text,
            QueryContext? context = null,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            Calls++;
            await Task.Yield();
            yield return "模型回答";
        }
    }
}
