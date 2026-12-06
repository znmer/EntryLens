using System.IO;

namespace EntryLens.Services;

/// <summary>
/// 运行期数据目录的唯一出处：历史库、本地词库、日志、自检图全部落在同一个根目录下。
///
/// 取值优先级：
/// 1. 环境变量 <c>ENTRYLENS_DATA</c>（指定绝对/相对路径，便于把数据放到同步盘或 U 盘）；
/// 2. 程序目录可写 → <c>程序目录\data</c>（便携，删掉程序文件夹即清空全部数据）；
/// 3. 程序目录只读（放在 Program Files 等）→ 退回 <c>%LocalAppData%\EntryLens</c>。
///
/// 注意：<c>config.json</c> 不在这个目录里，它一直在程序目录（要跟 exe 一起搬走）。
/// </summary>
public static class AppPaths
{
    /// <summary>便携数据文件夹名（程序目录下）。</summary>
    public const string DataFolderName = "data";

    /// <summary>旧版本的数据根目录名（%LocalAppData% 下）。</summary>
    private const string LegacyFolderName = "EntryLens";

    private static readonly List<string> _notes = new();

    /// <summary>进程内只做一次的解析与迁移结果，供日志输出。</summary>
    public static IReadOnlyList<string> Notes => _notes;

    /// <summary>数据根目录。</summary>
    public static string Root { get; }

    /// <summary>数据是否跟着程序目录走（false 表示退回了 %LocalAppData%）。</summary>
    public static bool IsPortable { get; }

    /// <summary>旧版本数据目录（只有当它还存在时非空）。</summary>
    public static string? LegacyRoot { get; }

    public static string Logs => Path.Combine(Root, "logs");

    public static string HistoryFile => Path.Combine(Root, "history.db");

    public static string Dictionary => Path.Combine(Root, "dict");

    /// <summary>自检截图输出目录（`--uitest` / `--selftest`）。</summary>
    public static string TestOutput => Path.Combine(Root, "uitest");

    static AppPaths()
    {
        var legacy = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            LegacyFolderName);
        LegacyRoot = legacy;

        try
        {
            var custom = Environment.GetEnvironmentVariable("ENTRYLENS_DATA");
            if (!string.IsNullOrWhiteSpace(custom))
            {
                Root = Path.GetFullPath(custom);
                IsPortable = false;
                Directory.CreateDirectory(Root);
                _notes.Add($"数据目录由环境变量指定：{Root}");
                return;
            }

            var beside = Path.Combine(AppContext.BaseDirectory, DataFolderName);
            if (CanWrite(beside))
            {
                Root = beside;
                IsPortable = true;
                return;
            }

            Root = legacy;
            IsPortable = false;
            Directory.CreateDirectory(Root);
            _notes.Add($"程序目录不可写，数据放在用户目录：{Root}");
        }
        catch (Exception ex)
        {
            Root = Path.Combine(Path.GetTempPath(), LegacyFolderName);
            IsPortable = false;
            try { Directory.CreateDirectory(Root); } catch { /* 兜底目录也建不出来就只能忍着 */ }
            _notes.Add($"数据目录解析失败（{ex.Message}），暂用临时目录：{Root}");
        }
    }

    /// <summary>
    /// 目录可写性探测：能建目录、能写一个探针文件。只读盘（Program Files、光盘、只读共享）会失败。
    /// </summary>
    private static bool CanWrite(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".writable");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 启动时第一件事调用（早于日志初始化）：解析目录，并把旧版散在 %LocalAppData%\EntryLens 的
    /// 数据搬进当前根目录——搬完删空旧目录，做到「删程序文件夹 = 全清」。
    /// </summary>
    public static void Ensure()
    {
        try
        {
            Directory.CreateDirectory(Root);

            var legacy = LegacyRoot;
            if (string.IsNullOrEmpty(legacy) || !Directory.Exists(legacy))
                return;

            // 已经搬过（或本来就是旧目录作为根目录）就不再动
            if (string.Equals(
                    Path.GetFullPath(Root).TrimEnd('\\'),
                    Path.GetFullPath(legacy).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase))
                return;

            if (File.Exists(HistoryFile) || Directory.Exists(Logs) || Directory.Exists(Dictionary))
                return;

            int moved = 0, failed = 0;

            moved += MoveFile(Path.Combine(legacy, "history.db"), HistoryFile, ref failed);
            moved += MoveDirectory(Path.Combine(legacy, "dict"), Dictionary, ref failed);
            moved += MoveDirectory(Path.Combine(legacy, "logs"), Logs, ref failed);
            moved += MoveTestImages(legacy, ref failed);

            if (moved > 0)
                _notes.Add($"已把旧数据从 {legacy} 搬到 {Root}：{moved} 项");
            if (failed > 0)
                _notes.Add($"有 {failed} 项旧数据搬迁失败，仍留在 {legacy}");

            TryDeleteEmpty(legacy);
        }
        catch (Exception ex)
        {
            _notes.Add($"数据目录初始化失败：{ex.Message}");
        }
    }

    private static int MoveFile(string source, string target, ref int failed)
    {
        try
        {
            if (!File.Exists(source))
                return 0;

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (File.Exists(target))
                return 0;

            File.Move(source, target);
            return 1;
        }
        catch
        {
            failed++;
            return 0;
        }
    }

    private static int MoveDirectory(string source, string target, ref int failed)
    {
        try
        {
            if (!Directory.Exists(source))
                return 0;

            if (Directory.Exists(target))
            {
                // 目标已存在：逐个文件搬，同名跳过
                var count = 0;
                foreach (var file in Directory.GetFiles(source))
                {
                    count += MoveFile(file, Path.Combine(target, Path.GetFileName(file)), ref failed);
                }
                TryDeleteEmpty(source);
                return count;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(source, target);
            return 1;
        }
        catch
        {
            // 跨盘（ENTRYLENS_DATA 指到别的卷）时 Directory.Move 会失败，退回复制 + 删除
            try
            {
                if (!Directory.Exists(source))
                    return 0;

                CopyDirectory(source, target);
                Directory.Delete(source, recursive: true);
                return 1;
            }
            catch
            {
                failed++;
                return 0;
            }
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);

        foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, dir)));
        }

        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    /// <summary>旧目录里的自检截图（uitest-*.png）一并收进 uitest/。</summary>
    private static int MoveTestImages(string legacy, ref int failed)
    {
        var moved = 0;

        try
        {
            foreach (var file in Directory.GetFiles(legacy, "uitest-*.png"))
            {
                moved += MoveFile(file, Path.Combine(TestOutput, Path.GetFileName(file)), ref failed);
            }
        }
        catch
        {
            failed++;
        }

        return moved;
    }

    /// <summary>旧目录空了就删掉；里面还有别的东西就留着，让人自己看。</summary>
    private static void TryDeleteEmpty(string dir)
    {
        try
        {
            if (!Directory.Exists(dir))
                return;

            using (var probe = Directory.EnumerateFileSystemEntries(dir).GetEnumerator())
            {
                if (probe.MoveNext())
                {
                    _notes.Add($"旧目录 {dir} 仍有未搬迁的文件，保留原样");
                    return;
                }
            }

            Directory.Delete(dir);
            _notes.Add($"旧目录已清空并删除：{dir}");
        }
        catch
        {
            // 被占用就留着，下次启动再试
        }
    }
}
