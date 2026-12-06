using System.IO;
using Velopack.Locators;

namespace EntryLens.Services;

/// <summary>
/// 运行期路径的唯一出处：历史库、本地词库、日志、自检图、配置文件全在这里解析。
///
/// 数据根目录优先级：
/// 1. 环境变量 <c>ENTRYLENS_DATA</c>（指定绝对/相对路径，便于把数据放到同步盘或 U 盘）；
/// 2. <b>Velopack 安装版</b> → <c>%AppData%\EntryLens\data</c>。
///    不能放在安装目录：<c>Setup.exe</c> 覆盖安装会「清理安装根目录」，把非程序文件一起删掉
///    （实测 `config.json` 与 `data\` 都消失）。放到 Roaming 后，覆盖安装与自动更新都不碰它，
///    卸载时由 <c>OnBeforeUninstallFastCallback</c> 删掉，仍然干净；
/// 3. 程序目录可写 → <c>程序目录\data</c>（便携，删掉程序文件夹即清空全部数据）；
/// 4. 程序目录只读（放在 Program Files 等）→ 退回 <c>%LocalAppData%\EntryLens</c>。
///
/// 配置文件（含 API Key）与数据同处，规则一致。
/// </summary>
public static class AppPaths
{
    /// <summary>数据文件夹名。</summary>
    public const string DataFolderName = "data";

    /// <summary>旧版本的数据根目录名（%LocalAppData% 下）。</summary>
    private const string LegacyFolderName = "EntryLens";

    /// <summary>安装版主程序名，用于拼开机自启要指向的垫片（stub）路径。</summary>
    private const string ExeName = "EntryLens.exe";

    private static readonly List<string> _notes = new();

    /// <summary>进程内只做一次的解析与迁移结果，供日志输出。</summary>
    public static IReadOnlyList<string> Notes => _notes;

    /// <summary>数据根目录。</summary>
    public static string Root { get; }

    /// <summary>配置文件路径（含 API Key）。</summary>
    public static string ConfigFile { get; }

    /// <summary>数据是否跟着程序目录走（false 表示不跟程序目录）。</summary>
    public static bool IsPortable { get; }

    /// <summary>是否运行在 Velopack 安装版里（决定「检查更新」可用与否）。</summary>
    public static bool IsInstalled { get; }

    /// <summary>
    /// 安装版的启动垫片路径（<c>%LocalAppData%\EntryLens\EntryLens.exe</c>）。
    /// 开机自启必须指它：它不在 <c>current\</c> 里，更新后依然有效。
    /// 便携版为 null。
    /// </summary>
    public static string? LauncherExe { get; }

    /// <summary>旧版本数据目录（只有当它还存在、且不是当前根目录时非空）。</summary>
    public static string? LegacyRoot { get; }

    /// <summary>
    /// 界面「程序文件夹」要显示的路径：安装版是安装根目录（<c>current</c> 的上一级，用户能认的那种），
    /// 便携版就是 exe 所在目录。
    /// </summary>
    public static string ProgramFolder =>
        LauncherExe is { } launcher
            ? Path.GetDirectoryName(launcher) ?? AppContext.BaseDirectory
            : AppContext.BaseDirectory;

    public static string Logs => Path.Combine(Root, "logs");

    public static string HistoryFile => Path.Combine(Root, "history.db");

    public static string Dictionary => Path.Combine(Root, "dict");

    /// <summary>自检截图输出目录（`--uitest` / `--selftest`）。</summary>
    public static string TestOutput => Path.Combine(Root, "uitest");

    static AppPaths()
    {
        var userDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            LegacyFolderName);

        var locator = TryInstalledLocator();

        string root;
        string configFile;
        string? launcher = null;
        var isPortable = false;
        var isInstalled = locator is not null;

        try
        {
            var custom = Environment.GetEnvironmentVariable("ENTRYLENS_DATA");
            if (!string.IsNullOrWhiteSpace(custom))
            {
                root = Path.GetFullPath(custom);
                configFile = Path.Combine(root, "config.json");
                Directory.CreateDirectory(root);
                _notes.Add($"数据目录由环境变量指定：{root}");
            }
            else if (locator is not null)
            {
                // 安装版：不能放安装目录——Setup 覆盖安装会清理根目录；放 Roaming，卸载钩子负责删
                var dataRoot = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    LegacyFolderName);
                root = Path.Combine(dataRoot, DataFolderName);
                configFile = Path.Combine(dataRoot, "config.json");
                launcher = Path.Combine(locator.RootAppDir, ExeName);
                Directory.CreateDirectory(root);
                _notes.Add($"安装版：配置与数据在 {dataRoot}（安装目录会被覆盖安装清理，这里不会）");
            }
            else
            {
                var beside = Path.Combine(AppContext.BaseDirectory, DataFolderName);
                if (CanWrite(beside))
                {
                    root = beside;
                    configFile = Path.Combine(AppContext.BaseDirectory, "config.json");
                    isPortable = true;
                }
                else
                {
                    root = userDir;
                    configFile = Path.Combine(AppContext.BaseDirectory, "config.json");
                    Directory.CreateDirectory(root);
                    _notes.Add($"程序目录不可写，数据放在用户目录：{root}");
                }
            }
        }
        catch (Exception ex)
        {
            root = Path.Combine(Path.GetTempPath(), LegacyFolderName);
            configFile = Path.Combine(root, "config.json");
            try { Directory.CreateDirectory(root); } catch { /* 兜底目录也建不出来就只能忍着 */ }
            _notes.Add($"数据目录解析失败（{ex.Message}），暂用临时目录：{root}");
        }

        Root = root;
        ConfigFile = configFile;
        LauncherExe = launcher;
        IsInstalled = isInstalled;
        IsPortable = isPortable;

        // 安装版下 userDir 就是安装根目录（里面是 current\、Update.exe），不能当"旧数据"去清扫
        LegacyRoot = isInstalled ? null : userDir;
    }

    /// <summary>
    /// 取已安装的 Velopack 上下文。未安装（直接跑 publish / 调试目录）时返回 null。
    /// 必须在 <c>VelopackApp.Build().Run()</c> 之后才可靠，所以只容错不抛。
    /// </summary>
    private static IVelopackLocator? TryInstalledLocator()
    {
        try
        {
            var locator = VelopackLocator.Current;
            if (locator is null)
                return null;

            // 没有已安装版本号 = 只是从解压目录直接跑，不算安装态
            return locator.CurrentlyInstalledVersion is null ? null : locator;
        }
        catch
        {
            return null;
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
    ///
    /// 安装版不参与这套清扫（<see cref="LegacyRoot"/> 为 null），只做一次防御：
    /// 万一旧包里把 config.json 误装进了 current\，把它提到安装根目录去，免得下次更新丢 Key。
    /// </summary>
    public static void Ensure()
    {
        try
        {
            Directory.CreateDirectory(Root);

            if (IsInstalled)
            {
                MigrateFromInstallRoot();
                RescueConfigFromCurrent();
            }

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

    /// <summary>
    /// 安装版：把更早版本放在安装根目录（<c>%LocalAppData%\EntryLens</c>）里的配置与数据搬到 Roaming。
    /// 1.1.2 及以前数据在安装根目录，而 <c>Setup.exe</c> 覆盖安装会清理根目录，所以必须搬走。
    /// </summary>
    private static void MigrateFromInstallRoot()
    {
        try
        {
            var installRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                LegacyFolderName);

            if (!Directory.Exists(installRoot))
                return;

            int moved = 0, failed = 0;

            moved += MoveFile(Path.Combine(installRoot, "config.json"), ConfigFile, ref failed);

            var oldData = Path.Combine(installRoot, DataFolderName);
            if (Directory.Exists(oldData))
            {
                foreach (var name in new[] { "history.db", "dict", "logs", "stats", "uitest" })
                {
                    var source = Path.Combine(oldData, name);
                    var target = Path.Combine(Root, name);

                    if (Directory.Exists(source))
                        moved += MoveDirectory(source, target, ref failed);
                    else
                        moved += MoveFile(source, target, ref failed);
                }
            }

            if (moved > 0)
                _notes.Add($"已把配置与数据从安装目录搬到 {Root}：{moved} 项");
            if (failed > 0)
                _notes.Add($"有 {failed} 项搬迁失败，仍留在 {installRoot}");
        }
        catch (Exception ex)
        {
            _notes.Add($"配置与数据迁移失败：{ex.Message}");
        }
    }

    /// <summary>安装版：把误留在 current\ 里的 config.json（含 Key）提到数据根。</summary>
    private static void RescueConfigFromCurrent()
    {
        try
        {
            if (File.Exists(ConfigFile))
                return;

            var beside = Path.Combine(AppContext.BaseDirectory, "config.json");
            if (!File.Exists(beside))
                return;

            File.Copy(beside, ConfigFile, overwrite: false);
            _notes.Add($"已把配置从程序目录提到安装根目录：{ConfigFile}");
        }
        catch
        {
            // 提不出来就下次启动再试，不影响使用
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
