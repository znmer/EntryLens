using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;

namespace EntryLens.Services;

/// <summary>可下载的词库。</summary>
/// <param name="Id">稳定的短标识，用来拼临时文件名。</param>
/// <param name="Name">列表里显示的名字。</param>
/// <param name="Note">一句话说明：词条量、语言、许可。</param>
/// <param name="Url">直链（要能匿名下载）。</param>
/// <param name="DownloadBytes">下载体积，用于在进度里显示总量（服务器没给 Content-Length 时兜底）。</param>
/// <param name="FileName">解压后落地的文件名。</param>
public sealed record DictionaryPackage(
    string Id,
    string Name,
    string Note,
    string Url,
    long DownloadBytes,
    string FileName);

/// <summary>
/// 内置词库目录。
///
/// 只有一项，界面直接下这一项，不再给用户挑。
///
/// 为什么是 ECDICT：它的许可是 MIT，可以合法分发；MDX 那些（牛津、朗文）是有版权的，
/// 只能让用户自己去找，程序不能碰。
/// </summary>
public static class DictionaryCatalog
{
    public static IReadOnlyList<DictionaryPackage> All { get; } =
    [
        new DictionaryPackage(
            "ecdict",
            "ECDICT 英汉词库（340 万词条）",
            "含音标与释义，仅英文单词。MIT 许可，源自 GitHub skywind3000/ECDICT。",
            "https://github.com/skywind3000/ECDICT/releases/download/1.0.28/ecdict-sqlite-28.zip",
            216_765_132,
            "stardict.db"),
    ];

    /// <summary>界面默认下载的那一本。</summary>
    public static DictionaryPackage Default => All[0];
}

/// <summary>下载进度。<paramref name="Total"/> 为 0 表示服务器没给总量。</summary>
public readonly record struct DownloadProgress(long Received, long Total, string Phase)
{
    /// <summary>0~100；总量未知时返回 0（界面改用「已下载 X MB」）。</summary>
    public double Percent => Total <= 0 ? 0 : Math.Clamp(Received * 100.0 / Total, 0, 100);

    /// <summary>如「72.4 MB / 207 MB」。</summary>
    public string SizeText => Total <= 0
        ? DictionaryDownloader.SizeText(Received)
        : $"{DictionaryDownloader.SizeText(Received)} / {DictionaryDownloader.SizeText(Total)}";
}

/// <summary>
/// 词库下载器：下载 → 解压出 .db → 校验表结构 → 返回可用路径。
///
/// 只做「把文件变成能用的词库」，不写设置、不动界面。
/// 失败一律抛异常，让界面说清楚原因（国内连 GitHub 失败是常态，不能静默）。
/// </summary>
public sealed class DictionaryDownloader
{
    private const string UserAgent = "EntryLens/1.2 (+https://github.com/znmer/EntryLens)";

    /// <summary>
    /// 下载并安装一个词库，返回 (落地路径, 词条数)。
    /// </summary>
    public async Task<(string Path, int Entries)> DownloadAsync(
        DictionaryPackage package,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(AppPaths.Dictionary);

        var zipPath = Path.Combine(AppPaths.Dictionary, package.Id + ".zip.part");
        var dbPath = Path.Combine(AppPaths.Dictionary, package.FileName);

        try
        {
            await DownloadFileAsync(package, zipPath, progress, ct);

            var entries = await ExtractDatabaseAsync(package, zipPath, dbPath, progress, ct);
            return (dbPath, entries);
        }
        finally
        {
            // 中途失败也把半截包删掉，否则下次看着像「已经下过」
            TryDelete(zipPath);
        }
    }

    private static async Task DownloadFileAsync(
        DictionaryPackage package, string zipPath,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);

        using var response = await http.GetAsync(
            package.Url, HttpCompletionOption.ResponseHeadersRead, ct);

        // GitHub 的资产地址会 302 到 objects.githubusercontent.com，
        // HttpClient 默认跟随；最终仍失败就把状态码带出来，别只说「下载失败」。
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"下载源返回 {(int)response.StatusCode}");

        var total = response.Content.Headers.ContentLength ?? package.DownloadBytes;

        await using var source = await response.Content.ReadAsStreamAsync(ct);
        await using var target = File.Create(zipPath);

        var buffer = new byte[81920];
        long received = 0;
        var lastReport = -1L;

        while (true)
        {
            var read = await source.ReadAsync(buffer, ct);
            if (read <= 0)
                break;

            await target.WriteAsync(buffer.AsMemory(0, read), ct);
            received += read;

            // 0.1 MB 一次足够顺滑，又不至于每读一包都往 UI 线程丢一次
            if (received - lastReport >= 100 * 1024)
            {
                lastReport = received;
                progress?.Report(new DownloadProgress(received, total, "下载中"));
            }
        }

        progress?.Report(new DownloadProgress(received, total, "下载完成"));
    }

    /// <summary>从 zip 里取出 .db 并校验，返回词条数。</summary>
    private static async Task<int> ExtractDatabaseAsync(
        DictionaryPackage package, string zipPath, string dbPath,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(zipPath);

        // 包里的文件名可能带中文（ECDICT 的说明文件），所以按扩展名找而不是按名字
        var entry = zip.Entries.FirstOrDefault(e =>
            e.FullName.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("压缩包里没有 .db 文件");

        progress?.Report(new DownloadProgress(0, entry.Length, "解压中"));

        await using (var input = entry.Open())
        await using (var output = File.Create(dbPath))
        {
            var buffer = new byte[81920];
            long written = 0;
            var lastReport = -1L;

            while (true)
            {
                var read = await input.ReadAsync(buffer, ct);
                if (read <= 0)
                    break;

                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                written += read;

                if (written - lastReport >= 1024 * 1024)
                {
                    lastReport = written;
                    progress?.Report(new DownloadProgress(written, entry.Length, "解压中"));
                }
            }
        }

        progress?.Report(new DownloadProgress(entry.Length, entry.Length, "校验中"));

        // 下好了不代表能用：可能是半截包、也可能以后换了格式
        var entries = LocalDictionaryService.Inspect(dbPath)
            ?? throw new InvalidDataException("下载的文件不是可用的词库");

        return entries;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // 删不掉就留给下次覆盖，不影响功能
        }
    }

    /// <summary>体积文案：1024 进制，保留一位小数。</summary>
    internal static string SizeText(long bytes)
    {
        const double kb = 1024, mb = kb * 1024, gb = mb * 1024;

        return bytes switch
        {
            >= (long)gb => $"{bytes / gb:0.0} GB",
            >= (long)mb => $"{bytes / mb:0.0} MB",
            >= (long)kb => $"{bytes / kb:0.0} KB",
            _ => $"{bytes} B",
        };
    }
}
