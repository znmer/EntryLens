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
/// 本地词典服务：查 ECDICT SQLite 词库（项目书 v1「本地词典拦截」）。
///
/// 设计成「可选增强」：词库文件不在时 <see cref="IsAvailable"/> 为 false，
/// 上层自动跳过本地词典、直接走 AI，不影响主流程。
/// </summary>
public sealed class LocalDictionaryService
{
    /// <summary>词库文件名（ECDICT 官方 SQLite 版解压后即 stardict.db）。</summary>
    private static readonly string[] CandidateFileNames =
    [
        "stardict.db",
        "ecdict.db",
        "ecdict-sqlite.db",
    ];

    private string? _dbPath;
    private string _connectionString = "";

    /// <summary>指定词库路径（测试用；正式流程一律自动查找）。</summary>
    private readonly string? _forcedPath;

    /// <summary>是否可用（词库文件存在）。</summary>
    public bool IsAvailable { get; private set; }

    /// <summary>实际使用的词库路径（便于排查）。</summary>
    public string? DatabasePath => _dbPath;

    /// <summary>词库里的词条数（0 表示不可用；设置页显示用）。</summary>
    public int EntryCount { get; private set; }

    public LocalDictionaryService()
    {
        Reload();
    }

    /// <summary>测试用：直接指向某个词库文件，不走自动查找。</summary>
    internal LocalDictionaryService(string dbPath)
    {
        _forcedPath = dbPath;
        Reload();
    }

    /// <summary>
    /// 重新找一次词库并统计词条数。设置页点「重新检测」或换了词库文件后调用，
    /// 不用重启程序。
    /// </summary>
    public void Reload()
    {
        _dbPath = _forcedPath ?? LocateDatabase();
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

    /// <summary>
    /// 查找词库，按优先级：
    /// 1. exe 同目录 dict/（便携模式，用户手动放的完整词库优先）
    /// 2. 数据目录 dict/（默认程序目录\data\dict，程序自动建的内置词库）
    /// 3. 开发机约定目录
    /// </summary>
    private static string? LocateDatabase()
    {
        var roots = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "dict"),
            Path.Combine(AppContext.BaseDirectory, "Dictionary"),
            DictionaryBootstrapper.DefaultDirectory,
            // 开发机约定目录（见 MEMORY.md 的 DevEnv 布局）
            @"D:\DevEnv\05_DataAndBackup\dict",
        };

        foreach (var root in roots)
        {
            foreach (var name in CandidateFileNames)
            {
                var path = Path.Combine(root, name);
                if (File.Exists(path))
                    return path;
            }
        }

        return null;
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

