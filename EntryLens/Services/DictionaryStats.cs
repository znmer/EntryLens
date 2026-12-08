using System.IO;
using System.Text;
using Microsoft.Data.Sqlite;

namespace EntryLens.Services;

/// <summary>
/// 本地词典的真实贡献度：拿历史里用户真正划过/问过的文本，按运行时同一套候选判定
/// 和同一条 SQL 跑一遍，算出「有多少条会进词典分支、其中多少条真的命中」。
///
/// 为什么要这个：词库该不该扩、规则该不该加，凭感觉都容易错。这个数字一出来，
/// 「换 76 万条 ECDICT」到底能救几条，就能对着 miss 清单逐条判断。
/// </summary>
public sealed record DictionaryStatsReport(
    DateTime GeneratedAt,
    int Total,
    int Candidates,
    int Hits,
    int SkippedNewline,
    int SkippedTooLong,
    int SkippedTooManyWords,
    IReadOnlyList<(string Text, int Count)> Misses,
    bool Enabled,
    bool Available,
    string? DatabasePath,
    int EntryCount)
{
    /// <summary>进词典分支的比例。</summary>
    public double CandidateRate => Total == 0 ? 0 : (double)Candidates / Total;

    /// <summary>进分支后真正命中的比例（决定「词库值不值得留」的就是它）。</summary>
    public double HitRate => Candidates == 0 ? 0 : (double)Hits / Candidates;

    public string ToText(int topMisses = 20)
    {
        var sb = new StringBuilder();

        sb.AppendLine("EntryLens 本地词典统计");
        sb.AppendLine($"生成时间  {GeneratedAt:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"词典开关  {(Enabled ? "开" : "关")}");
        sb.AppendLine($"词库文件  {(Available ? DatabasePath : "未找到")}");
        sb.AppendLine($"词条数    {EntryCount}");
        sb.AppendLine(new string('-', 46));

        if (Total == 0)
        {
            sb.AppendLine("历史里还没有查询记录，先正常用几天再看。");
            return sb.ToString();
        }

        sb.AppendLine($"历史查询      {Total}");
        sb.AppendLine($"进词典分支    {Candidates}  ({CandidateRate:P0})");
        sb.AppendLine($"命中          {Hits}  ({HitRate:P1})");
        sb.AppendLine($"漏给 AI       {Candidates - Hits}");
        sb.AppendLine();
        sb.AppendLine("未进分支的原因");
        sb.AppendLine($"  含换行      {SkippedNewline}");
        sb.AppendLine($"  超 40 字    {SkippedTooLong}");
        sb.AppendLine($"  超 4 个词   {SkippedTooManyWords}");

        if (Misses.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"漏掉的输入（前 {Math.Min(topMisses, Misses.Count)} 条，按次数）");
            foreach (var (text, count) in Misses.Take(topMisses))
                sb.AppendLine($"  {count,3}  {Compact(text)}");
        }

        sb.AppendLine();
        sb.AppendLine("结论");

        if (!Available)
            sb.AppendLine("  词库不可用，所有查询都走 AI。");
        else if (!Enabled)
            sb.AppendLine("  词典已关闭，这些数字只代表「开着会怎样」。");
        else if (HitRate < 0.05)
            sb.AppendLine($"  命中率 {HitRate:P1}：词库对当前使用场景贡献很小。" +
                          "看上面的漏词，是补词条/加规则，还是干脆关掉，比换大词库更划算。");
        else if (HitRate < 0.3)
            sb.AppendLine($"  命中率 {HitRate:P1}：有一部分生效，按漏词清单补词条收益最直接。");
        else
            sb.AppendLine($"  命中率 {HitRate:P1}：词库在正常工作，可以再考虑扩词条。");

        return sb.ToString();
    }

    private static string Compact(string text)
    {
        var one = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return one.Length <= 52 ? one : one[..52] + "…";
    }
}

public static class DictionaryStats
{
    /// <summary>报告文件名（放在数据目录，和日志同级）。</summary>
    public const string FileName = "dictstat.txt";

    public static string OutputPath => Path.Combine(AppPaths.Root, FileName);

    /// <summary>只用查询文本，不碰回答；历史库不存在时返回空报告。</summary>
    public static DictionaryStatsReport Collect(LocalDictionaryService dictionary, bool enabled)
        => Build(ReadQueries(), dictionary, enabled);

    /// <summary>
    /// 拿一批查询文本做统计。候选取值规则必须和运行时完全一致，
    /// 否则报出来的命中率是另一个功能的数据。
    /// </summary>
    internal static DictionaryStatsReport Build(
        IReadOnlyList<string> queries, LocalDictionaryService dictionary, bool enabled)
    {
        var candidates = 0;
        var hits = 0;
        var newline = 0;
        var tooLong = 0;
        var tooManyWords = 0;
        var misses = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var query in queries)
        {
            var trimmed = query.Trim();

            if (trimmed.Contains('\n'))
            {
                newline++;
                continue;
            }

            if (trimmed.Length > 40)
            {
                tooLong++;
                continue;
            }

            if (trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 4)
            {
                tooManyWords++;
                continue;
            }

            candidates++;

            if (dictionary.Lookup(trimmed) is not null)
            {
                hits++;
                continue;
            }

            misses[trimmed] = misses.TryGetValue(trimmed, out var n) ? n + 1 : 1;
        }

        var top = misses
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key.Length)
            .Select(kv => (kv.Key, kv.Value))
            .ToList();

        return new DictionaryStatsReport(
            DateTime.Now,
            queries.Count,
            candidates,
            hits,
            newline,
            tooLong,
            tooManyWords,
            top,
            enabled,
            dictionary.IsAvailable,
            dictionary.DatabasePath,
            dictionary.EntryCount);
    }

    /// <summary>写文件并返回路径；写不进去只返回 null（统计失败不该影响程序）。</summary>
    public static string? Write(DictionaryStatsReport report, out string text)
    {
        text = report.ToText();

        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            File.WriteAllText(OutputPath, text, new UTF8Encoding(false));
            return OutputPath;
        }
        catch
        {
            return null;
        }
    }

    private static List<string> ReadQueries()
    {
        var result = new List<string>();

        try
        {
            if (!File.Exists(AppPaths.HistoryFile))
                return result;

            using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = AppPaths.HistoryFile,
                    Mode = SqliteOpenMode.ReadOnly,
                }.ToString());

            connection.Open();

            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT query FROM history";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (!reader.IsDBNull(0) && reader.GetString(0).Length > 0)
                    result.Add(reader.GetString(0));
            }
        }
        catch
        {
            // 历史库损坏/表不存在：当成空统计，不打断 --dictstat
        }

        return result;
    }
}
