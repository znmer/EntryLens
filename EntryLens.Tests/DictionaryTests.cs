using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using EntryLens.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace EntryLens.Tests;

/// <summary>
/// 本地词典：候选边界、开关、来源标记。
/// 这一层没有联网也没有 UI，测试跑得很快，正好用来钉住「什么输入会进词库」这条线。
///
/// 词库由测试自己造——程序本身不带词库，用户选哪个文件才决定有什么词。
/// </summary>
public sealed class DictionaryTests : IDisposable
{
    private static readonly (string Word, string Phonetic, string Translation)[] Sample =
    [
        ("variable", "ˈveəriəbl", "n. 变量\nadj. 可变的"),
        ("race condition", "", "n. 竞态条件"),
        ("query", "ˈkwɪəri", "n. 查询\nv. 询问"),
    ];

    private readonly string _dir;
    private readonly string _dbPath;
    private readonly AppSettings _settings;
    private readonly LocalDictionaryService _dictionary;

    public DictionaryTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "entrylens-dict-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _dbPath = Path.Combine(_dir, "stardict.db");

        CreateDictionary(_dbPath, Sample);

        _settings = new AppSettings { DictionaryPath = _dbPath, UseLocalDictionary = true };
        _dictionary = new LocalDictionaryService(_settings);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // 临时目录清不掉不影响结论
        }
    }

    [Fact]
    public void ConfiguredDictionary_ReportsEntryCount()
    {
        Assert.True(_dictionary.IsAvailable);
        Assert.Equal(Sample.Length, _dictionary.EntryCount);
        Assert.Equal(_dbPath, _dictionary.DatabasePath);
    }

    [Fact]
    public void NoDictionaryConfigured_IsUnavailable()
    {
        var service = new LocalDictionaryService(new AppSettings());

        Assert.False(service.IsAvailable);
        Assert.Equal(0, service.EntryCount);
        Assert.Null(service.DatabasePath);
    }

    [Fact]
    public void MissingFile_IsUnavailableInsteadOfThrowing()
    {
        var service = new LocalDictionaryService(new AppSettings
        {
            DictionaryPath = Path.Combine(_dir, "not-here.db"),
        });

        Assert.False(service.IsAvailable);
    }

    [Fact]
    public void Inspect_RejectsFileWithoutStardictTable()
    {
        // 用户很可能选中 zip 或别的 .db，得当场说清楚，而不是静默降级
        var bogus = Path.Combine(_dir, "bogus.db");
        File.WriteAllBytes(bogus, Encoding.UTF8.GetBytes("not a database"));

        Assert.Null(LocalDictionaryService.Inspect(bogus));
        Assert.Equal(Sample.Length, LocalDictionaryService.Inspect(_dbPath));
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
        var (service, chat) = BuildChain(enabled: true, skip: false);
        var context = new QueryContext();

        var text = await Collect(service.QueryStreamAsync("variable", context));

        Assert.Equal(AnswerSource.Dictionary, context.Source);
        Assert.Equal(0, chat.Calls);
        Assert.Contains("变量", text);
    }

    [Fact]
    public async Task DisabledInSettings_GoesToModel()
    {
        var (service, chat) = BuildChain(enabled: false, skip: false);
        var context = new QueryContext();

        await Collect(service.QueryStreamAsync("variable", context));

        Assert.Equal(AnswerSource.Ai, context.Source);
        Assert.Equal(1, chat.Calls);
    }

    [Fact]
    public async Task EnabledButNoDictionary_GoesToModel()
    {
        // 开关开着但没选词库：等价于没开，不能拦住查询
        _settings.DictionaryPath = "";
        _dictionary.Reload();

        var (service, chat) = BuildChain(enabled: true, skip: false);
        var context = new QueryContext();

        await Collect(service.QueryStreamAsync("variable", context));

        Assert.Equal(AnswerSource.Ai, context.Source);
        Assert.Equal(1, chat.Calls);
    }

    [Fact]
    public async Task SkipDictionary_GoesToModelEvenWhenEnabled()
    {
        var (service, chat) = BuildChain(enabled: true, skip: true);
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

    private (IQueryService Chain, FakeChatQuery Chat) BuildChain(bool enabled, bool skip)
    {
        _settings.UseLocalDictionary = enabled;

        var chat = new FakeChatQuery();
        IQueryService chain = new DictionaryQueryService(_dictionary, _settings, chat);
        return (chain, chat);
    }

    private static void CreateDictionary(
        string path, (string Word, string Phonetic, string Translation)[] entries)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();

        using (var create = connection.CreateCommand())
        {
            create.CommandText =
                """
                CREATE TABLE stardict (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    word TEXT NOT NULL COLLATE NOCASE,
                    sw TEXT COLLATE NOCASE,
                    phonetic TEXT,
                    definition TEXT,
                    translation TEXT,
                    pos TEXT
                );
                """;
            create.ExecuteNonQuery();
        }

        using var insert = connection.CreateCommand();
        insert.CommandText =
            "INSERT INTO stardict (word, sw, phonetic, translation) VALUES ($w, $w, $p, $t)";

        foreach (var entry in entries)
        {
            insert.Parameters.Clear();
            insert.Parameters.AddWithValue("$w", entry.Word);
            insert.Parameters.AddWithValue("$p", entry.Phonetic);
            insert.Parameters.AddWithValue("$t", entry.Translation);
            insert.ExecuteNonQuery();
        }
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
