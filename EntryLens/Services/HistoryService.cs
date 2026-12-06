using System.IO;
using Microsoft.Data.Sqlite;
using Serilog;

namespace EntryLens.Services;

/// <summary>一条查询历史。</summary>
/// <param name="Id">数据库自增主键。</param>
/// <param name="CreatedAt">查询发生时间（本地时区）。</param>
/// <param name="Query">查询词（划词内容或 OCR 结果）。</param>
/// <param name="Answer">完整回答（Markdown 原文）。</param>
/// <param name="Source">取词来源：Uia / Clipboard / Ocr / Popup。</param>
/// <param name="AppName">当时的前台进程名，用来回答「我刚才在哪个软件里查的」。</param>
public sealed record HistoryEntry(
    long Id,
    DateTime CreatedAt,
    string Query,
    string Answer,
    string Source,
    string AppName)
{
    /// <summary>今天显示时间，更早显示日期 —— 列表里一列就够用。</summary>
    public string TimeText => CreatedAt.Date == DateTime.Today
        ? CreatedAt.ToString("HH:mm")
        : CreatedAt.ToString("MM-dd HH:mm");

    /// <summary>列表里的两行预览（答案压成单行并剥掉 Markdown 标记，避免长表格撑破列表）。</summary>
    public string AnswerPreview
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Answer))
                return "（无内容）";

            var flat = Answer
                .Replace("\r", " ")
                .Replace("\n", " ")
                .Replace("**", "")
                .Replace("__", "")
                .Replace("`", "")
                .Replace("|", " ")
                .Replace("#", "")
                .Split(' ', StringSplitOptions.RemoveEmptyEntries);

            var joined = string.Join(' ', flat);
            return Truncate(joined, 120);
        }
    }

    /// <summary>
    /// 列表里的单行预览。查询词常是整段多行文字（划一段代码或一段报错），
    /// 直接绑原文会把列表撑成一面墙，还会把右侧详情挤得没法看——这里压成一行并截断。
    /// </summary>
    public string QueryPreview
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Query))
                return "（空）";

            var flat = Query
                .Replace("\r", " ")
                .Replace("\n", " ")
                .Replace("\t", " ")
                .Split(' ', StringSplitOptions.RemoveEmptyEntries);

            var joined = string.Join(' ', flat);
            return Truncate(joined, 120);
        }
    }

    /// <summary>
    /// 按字符截断并补省略号。不能直接写 <c>text[..limit]</c>：emoji 在 UTF-16 里是代理对，
    /// 切在中间会留下半个字符，列表里显示成乱码方框。切到边界时往前多取一格，保住整个字符。
    /// </summary>
    private static string Truncate(string text, int limit)
    {
        if (text.Length <= limit)
            return text;

        var take = limit;
        if (char.IsHighSurrogate(text[take - 1]) && char.IsLowSurrogate(text[take]))
            take++;

        return text[..take] + "…";
    }

    /// <summary>来源的中文标签。</summary>
    public string SourceLabel => Source switch
    {
        "Uia" => "划词",
        "Clipboard" => "复制",
        "Ocr" => "截图识别",
        "Popup" => "弹窗续查",
        _ => string.IsNullOrWhiteSpace(Source) ? "—" : Source,
    };

    public string AppLabel => string.IsNullOrWhiteSpace(AppName) ? "" : AppName;
}

/// <summary>
/// 查询历史（SQLite）。库文件在 <see cref="AppPaths.HistoryFile"/>（默认程序目录\data\history.db）。
///
/// 写入在后台线程串行执行 —— 历史只是"顺带记一笔"，绝不能拖慢取词主链路。
/// 容量策略：保留最近 <see cref="MaxEntries"/> 条，超出自动裁剪最旧的。
/// </summary>
public sealed class HistoryService
{
    /// <summary>最多保留多少条（约几十 KB 到几 MB，取决于答案长度）。</summary>
    public const int MaxEntries = 500;

    private readonly string _dbPath;
    private readonly object _gate = new();

    public HistoryService()
    {
        System.IO.Directory.CreateDirectory(AppPaths.Root);
        _dbPath = AppPaths.HistoryFile;

        EnsureSchema();
    }

    public string DatabasePath => _dbPath;

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_dbPath}");
        connection.Open();
        return connection;
    }

    private void EnsureSchema()
    {
        try
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS history (
                    id         INTEGER PRIMARY KEY AUTOINCREMENT,
                    created_at INTEGER NOT NULL,
                    query      TEXT    NOT NULL,
                    answer     TEXT    NOT NULL DEFAULT '',
                    source     TEXT    NOT NULL DEFAULT '',
                    app_name   TEXT    NOT NULL DEFAULT ''
                );
                CREATE INDEX IF NOT EXISTS ix_history_created ON history(created_at DESC);
                """;
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "初始化历史记录库失败：{Path}", _dbPath);
        }
    }

    /// <summary>
    /// 记一笔历史。不抛异常（历史失败不影响查询），调用方可以 fire-and-forget。
    /// </summary>
    public void Add(string query, string answer, string source, string appName)
    {
        if (string.IsNullOrWhiteSpace(query))
            return;

        try
        {
            lock (_gate)
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO history (created_at, query, answer, source, app_name)
                    VALUES ($created, $query, $answer, $source, $app);
                    """;
                cmd.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToUnixTimeMilliseconds());
                cmd.Parameters.AddWithValue("$query", query.Trim());
                cmd.Parameters.AddWithValue("$answer", answer ?? "");
                cmd.Parameters.AddWithValue("$source", source ?? "");
                cmd.Parameters.AddWithValue("$app", appName ?? "");
                cmd.ExecuteNonQuery();

                cmd.CommandText = """
                    DELETE FROM history
                    WHERE id NOT IN (SELECT id FROM history ORDER BY created_at DESC LIMIT $keep);
                    """;
                cmd.Parameters.AddWithValue("$keep", MaxEntries);
                cmd.ExecuteNonQuery();
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "写入历史记录失败");
        }
    }

    /// <summary>
    /// 按关键词搜索（对查询词和答案做 LIKE），最新的在前。
    /// 关键词为空时返回最近的全部。
    /// </summary>
    public IReadOnlyList<HistoryEntry> Search(string? keyword, int limit = 200)
    {
        try
        {
            lock (_gate)
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();

                var hasKeyword = !string.IsNullOrWhiteSpace(keyword);
                cmd.CommandText = hasKeyword
                    ? """
                      SELECT id, created_at, query, answer, source, app_name FROM history
                      WHERE query LIKE $kw OR answer LIKE $kw
                      ORDER BY created_at DESC LIMIT $limit;
                      """
                    : """
                      SELECT id, created_at, query, answer, source, app_name FROM history
                      ORDER BY created_at DESC LIMIT $limit;
                      """;

                if (hasKeyword)
                    cmd.Parameters.AddWithValue("$kw", $"%{keyword!.Trim()}%");
                cmd.Parameters.AddWithValue("$limit", limit);

                return Read(cmd);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "读取历史记录失败");
            return Array.Empty<HistoryEntry>();
        }
    }

    public int Count()
    {
        try
        {
            lock (_gate)
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(1) FROM history;";
                return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
            }
        }
        catch
        {
            return 0;
        }
    }

    public void Delete(long id)
    {
        try
        {
            lock (_gate)
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM history WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                cmd.ExecuteNonQuery();
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "删除历史记录失败：{Id}", id);
        }
    }

    public void Clear()
    {
        try
        {
            lock (_gate)
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM history;";
                cmd.ExecuteNonQuery();
            }

            Log.Information("历史记录已清空");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "清空历史记录失败");
        }
    }

    private static List<HistoryEntry> Read(SqliteCommand cmd)
    {
        var list = new List<HistoryEntry>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new HistoryEntry(
                reader.GetInt64(0),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)).LocalDateTime,
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5)));
        }
        return list;
    }
}
