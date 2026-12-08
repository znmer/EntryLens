using System.IO;
using Microsoft.Data.Sqlite;

namespace EntryLens.Services;

/// <summary>本地词条。</summary>
public sealed record DictionaryEntry(string Word, string? Phonetic, string Translation, string? Definition)
{
    /// <summary>渲染成弹窗可读的 Markdown 风格文本。</summary>
    public string ToDisplayText()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(Word);
        if (!string.IsNullOrWhiteSpace(Phonetic))
            sb.Append("  /").Append(Phonetic!.Trim().Trim('/')).Append('/');
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(Translation))
            sb.AppendLine(Translation!.Trim());

        if (!string.IsNullOrWhiteSpace(Definition))
            sb.AppendLine().Append(Definition!.Trim());

        return sb.ToString();
    }
}

/// <summary>
/// 本地词典服务：查用户自己选的 ECDICT SQLite 词库。
///
/// 程序不自带词库。没选、选的文件不存在、或不是词库时 <see cref="IsAvailable"/> 为 false，
/// 上层自动跳过本地词典、直接走 AI，主流程不受影响。
/// </summary>
public sealed class LocalDictionaryService
{
    private readonly AppSettings _settings;

    private string? _dbPath;
    private string _connectionString = "";

    /// <summary>是否可用（用户选了词库且文件能打开）。</summary>
    public bool IsAvailable { get; private set; }

    /// <summary>实际使用的词库路径（便于排查）。</summary>
    public string? DatabasePath => _dbPath;

    /// <summary>词库里的词条数（0 表示不可用；设置页显示用）。</summary>
    public int EntryCount { get; private set; }

    public LocalDictionaryService(AppSettings settings)
    {
        _settings = settings;
        Reload();
    }

    /// <summary>
    /// 重新读一次设置里的词库路径并统计词条数。
    /// 用户换了词库文件后调用，不用重启程序。
    /// </summary>
    public void Reload()
    {
        _dbPath = Resolve(_settings.DictionaryPath);
        _connectionString = _dbPath is null
            ? string.Empty
            : new SqliteConnectionStringBuilder
            {
                DataSource = _dbPath,
                Mode = SqliteOpenMode.ReadOnly,
                Cache = SqliteCacheMode.Shared,
            }.ToString();

        IsAvailable = _dbPath is not null;
        EntryCount = 0;

        if (!IsAvailable)
            return;

        try
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();

            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM stardict";
            EntryCount = Convert.ToInt32(cmd.ExecuteScalar());
        }
        catch
        {
            // 文件在但打不开/表结构不对：按不可用处理，上层自动降级到 AI
            IsAvailable = false;
        }
    }

    /// <summary>设置里的路径 → 可用的词库文件路径；空或文件不存在返回 null。</summary>
    private static string? Resolve(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
            return null;

        var path = configured.Trim();
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// 检查一个文件是不是能用的词库，返回词条数；不是词库返回 null。
    /// 用户点「选择词库文件」时用它当场校验，免得选错文件后一路降级到 AI 却看不出原因。
    /// </summary>
    public static int? Inspect(string path)
    {
        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
            }.ToString());
            connection.Open();

            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM stardict";
            var count = Convert.ToInt32(cmd.ExecuteScalar());

            return count > 0 ? count : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 精确查询词条（不区分大小写）。未命中返回 null。
    /// </summary>
    public DictionaryEntry? Lookup(string word)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(word))
            return null;

        var query = word.Trim();
        if (query.Length is 0 or > 64 || query.Contains('\n'))
            return null;

        try
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();

            using var command = connection.CreateCommand();
            // ECDICT 主表 stardict；word 上无索引也能靠主键/索引命中，这里用 COLLATE NOCASE 兼容大小写
            command.CommandText =
                """
                SELECT word, phonetic, translation, definition
                FROM stardict
                WHERE word = $w COLLATE NOCASE
                LIMIT 1
                """;
            command.Parameters.AddWithValue("$w", query);

            using var reader = command.ExecuteReader();
            if (!reader.Read())
                return null;

            return new DictionaryEntry(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3));
        }
        catch
        {
            // 词库损坏/表结构不符时不抛给上层，静默降级到 AI
            return null;
        }
    }

    /// <summary>
    /// 是否为适合查词典的输入：单词或短语，不含换行、不太长。
    /// 长句/报错信息直接交给 AI，查词典没意义。
    /// </summary>
    public static bool IsDictionaryCandidate(string text)
    {
        var t = text.Trim();
        if (t.Length is 0 or > 40)
            return false;
        if (t.Contains('\n'))
            return false;

        // 词数超过 4 个视为句子
        return t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 4;
    }
}

