using System.IO;
using Microsoft.Data.Sqlite;

namespace TermQueryTool.Services;

/// <summary>
/// 词典初始化：首次运行时用 <see cref="BuiltInDictionary"/> 建一个本地 SQLite 词库，
/// 保证「本地词典拦截」不依赖任何手动下载就能用。
///
/// 表结构对齐 ECDICT 官方 stardict 表的核心列，
/// 想升级成完整词库（76 万条）时，把官方 stardict.db 覆盖到 dict/ 下即可，代码零改动。
/// </summary>
public static class DictionaryBootstrapper
{
    public const string FileName = "stardict.db";

    /// <summary>
    /// 自动生成的词库放在用户数据目录，避免在 exe 所在目录（可能在桌面）留下文件夹。
    /// </summary>
    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TermQueryTool",
        "dict");

    /// <summary>
    /// 确保词库存在。返回 true 表示本次新建了词库。
    /// </summary>
    public static bool Ensure(string? directory = null)
    {
        try
        {
            var dir = directory ?? DefaultDirectory;
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, FileName);

            if (File.Exists(path) && new FileInfo(path).Length > 0)
                return false;

            using var connection = new SqliteConnection($"Data Source={path}");
            connection.Open();

            using (var create = connection.CreateCommand())
            {
                create.CommandText =
                    """
                    CREATE TABLE IF NOT EXISTS stardict (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        word TEXT NOT NULL COLLATE NOCASE,
                        sw TEXT COLLATE NOCASE,
                        phonetic TEXT,
                        definition TEXT,
                        translation TEXT,
                        pos TEXT
                    );
                    CREATE UNIQUE INDEX IF NOT EXISTS idx_stardict_word ON stardict(word COLLATE NOCASE);
                    """;
                create.ExecuteNonQuery();
            }

            using var transaction = connection.BeginTransaction();
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText =
                "INSERT OR IGNORE INTO stardict (word, sw, phonetic, translation) VALUES ($w, $sw, $p, $t)";

            var pWord = insert.Parameters.Add("$w", SqliteType.Text);
            var pSw = insert.Parameters.Add("$sw", SqliteType.Text);
            var pPhonetic = insert.Parameters.Add("$p", SqliteType.Text);
            var pTranslation = insert.Parameters.Add("$t", SqliteType.Text);

            foreach (var entry in BuiltInDictionary.Entries)
            {
                pWord.Value = entry.Word;
                pSw.Value = entry.Word;
                pPhonetic.Value = (object?)entry.Phonetic ?? DBNull.Value;
                pTranslation.Value = entry.Translation;
                insert.ExecuteNonQuery();
            }

            transaction.Commit();
            return true;
        }
        catch
        {
            // 建库失败（目录不可写等）不影响主流程，词典层会自动降级到 AI
            return false;
        }
    }

    /// <summary>当前词条数量（0 表示词库不可用）。</summary>
    public static int CountEntries(string? directory = null)
    {
        try
        {
            var path = Path.Combine(directory ?? DefaultDirectory, FileName);
            if (!File.Exists(path))
                return 0;

            using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly");
            connection.Open();

            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM stardict";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
        catch
        {
            return 0;
        }
    }
}
