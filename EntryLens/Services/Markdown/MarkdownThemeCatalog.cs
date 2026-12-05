using System.IO;
using Serilog;

namespace EntryLens.Services.Markdown;

/// <summary>
/// 找可用主题：Typora 的主题目录 + 程序目录下的 themes 文件夹。
/// 解析结果按「文件最后修改时间」缓存，改 css 后点一下刷新就能生效。
/// </summary>
public sealed class MarkdownThemeCatalog
{
    private readonly Dictionary<string, (DateTime Stamp, MarkdownTheme Theme)> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<MarkdownTheme> _themes = new();

    /// <summary>Typora 的自定义主题目录（Roaming 下的那个）。</summary>
    public string TyporaFolder { get; }

    /// <summary>程序目录下的 themes 文件夹——方便把主题随包一起发。</summary>
    public string LocalFolder { get; }

    public MarkdownThemeCatalog()
    {
        TyporaFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Typora", "themes");
        LocalFolder = Path.Combine(AppContext.BaseDirectory, "themes");

        Refresh();
    }

    public IReadOnlyList<MarkdownTheme> Themes => _themes;

    /// <summary>刷新已发现的主题；解析失败的文件跳过并记日志，不影响其它主题。</summary>
    public void Refresh()
    {
        _themes.Clear();

        foreach (var file in EnumerateCssFiles())
        {
            var id = Path.GetFileNameWithoutExtension(file);
            if (_themes.Any(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)))
                continue;

            try
            {
                var stamp = File.GetLastWriteTimeUtc(file);
                if (!_cache.TryGetValue(file, out var cached) || cached.Stamp != stamp)
                {
                    var theme = TyporaThemeParser.ParseFile(file, id);
                    _cache[file] = (stamp, theme);
                    cached = (stamp, theme);
                }

                _themes.Add(cached.Theme);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "主题解析失败：{File}", file);
            }
        }

        Log.Information("Markdown 主题：发现 {Count} 套（{Names}）",
            _themes.Count, string.Join("、", _themes.Select(t => t.DisplayName)));
    }

    /// <summary>按 id 取主题；找不到则回退到默认。</summary>
    public MarkdownTheme Resolve(string? id, bool darkUi)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            var hit = _themes.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
            if (hit is not null)
                return hit;
        }

        return MarkdownTheme.CreateDefault(darkUi);
    }

    private IEnumerable<string> EnumerateCssFiles()
    {
        foreach (var dir in new[] { TyporaFolder, LocalFolder })
        {
            if (!Directory.Exists(dir))
                continue;

            // 只看顶层：Typora 主题目录下还有同名文件夹装字体，里面没有可用主题
            foreach (var file in Directory.EnumerateFiles(dir, "*.css", SearchOption.TopDirectoryOnly).OrderBy(f => f))
                yield return file;
        }
    }
}
