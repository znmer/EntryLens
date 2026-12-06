using System.IO;
using System.Text;
using System.Text.Json;
using EntryLens.Helpers;

namespace EntryLens.Services;

/// <summary>单次取词记录（一行 JSON，追加写入，便于长期累积）。</summary>
public sealed record CaptureRecord(
    DateTime At,
    CaptureSource Source,
    long CaptureMs,
    bool Success,
    int TextLength,
    long? FirstTokenMs);

/// <summary>统计快照。</summary>
public sealed record CaptureStats(
    int Total,
    int Success,
    int UiaHits,
    int ClipboardHits,
    int OcrHits,
    long AvgCaptureMs,
    long P95CaptureMs,
    long? AvgFirstTokenMs,
    long? P95FirstTokenMs)
{
    public double SuccessRate => Total == 0 ? 0 : (double)Success / Total * 100;

    public double UiaRate => Total == 0 ? 0 : (double)UiaHits / Total * 100;
    public double ClipboardRate => Total == 0 ? 0 : (double)ClipboardHits / Total * 100;
    public double OcrRate => Total == 0 ? 0 : (double)OcrHits / Total * 100;

    public static CaptureStats Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, null, null);
}

/// <summary>
/// 取词埋点统计：为项目书第 7 节「取词成功率 / 分级命中率 / P95 延迟」提供真实数据。
///
/// 存储用 JSONL（一行一条、只追加），不做数据库——数据量小、易导出、崩溃不丢历史。
/// </summary>
public sealed class CaptureStatsService
{
    private const int MaxInMemory = 5000;

    private readonly List<CaptureRecord> _records = new();
    private readonly string _filePath;
    private readonly object _gate = new();

    public CaptureStatsService()
    {
        var dir = Path.Combine(AppPaths.Root, "stats");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "captures.jsonl");

        Load();
    }

    public string FilePath => _filePath;

    public void Record(CaptureRecord record)
    {
        lock (_gate)
        {
            _records.Add(record);
            if (_records.Count > MaxInMemory)
                _records.RemoveRange(0, _records.Count - MaxInMemory);

            try
            {
                File.AppendAllText(_filePath, JsonSerializer.Serialize(record) + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // 落盘失败不影响使用，内存统计仍然有效
            }
        }
    }

    public CaptureStats Snapshot()
    {
        lock (_gate)
        {
            if (_records.Count == 0)
                return CaptureStats.Empty;

            var total = _records.Count;
            var success = _records.Count(r => r.Success);
            var uia = _records.Count(r => r.Success && r.Source == CaptureSource.Uia);
            var clip = _records.Count(r => r.Success && r.Source == CaptureSource.Clipboard);
            var ocr = _records.Count(r => r.Success && r.Source == CaptureSource.Ocr);

            var captureTimes = _records.Select(r => r.CaptureMs).OrderBy(x => x).ToArray();
            var firstTokenTimes = _records.Where(r => r.FirstTokenMs.HasValue)
                                          .Select(r => r.FirstTokenMs!.Value)
                                          .OrderBy(x => x)
                                          .ToArray();

            return new CaptureStats(
                total,
                success,
                uia,
                clip,
                ocr,
                (long)captureTimes.Average(),
                Percentile(captureTimes, 0.95),
                firstTokenTimes.Length == 0 ? null : (long)firstTokenTimes.Average(),
                firstTokenTimes.Length == 0 ? null : Percentile(firstTokenTimes, 0.95));
        }
    }

    /// <summary>
    /// 导出 CSV（给用户拿去贴简历/做图表）。
    /// </summary>
    public string ExportCsv()
    {
        var dir = Path.Combine(AppPaths.Root, "stats");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"captures-{DateTime.Now:yyyyMMdd-HHmmss}.csv");

        lock (_gate)
        {
            var sb = new StringBuilder();
            sb.AppendLine("time,source,capture_ms,success,text_length,first_token_ms");

            foreach (var r in _records)
            {
                sb.AppendLine(string.Join(',',
                    r.At.ToString("yyyy-MM-dd HH:mm:ss"),
                    r.Source,
                    r.CaptureMs,
                    r.Success ? 1 : 0,
                    r.TextLength,
                    r.FirstTokenMs?.ToString() ?? ""));
            }

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        return path;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _records.Clear();
            try
            {
                File.Delete(_filePath);
            }
            catch
            {
                // 忽略
            }
        }
    }

    private void Load()
    {
        if (!File.Exists(_filePath))
            return;

        try
        {
            foreach (var line in File.ReadLines(_filePath))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                var record = JsonSerializer.Deserialize<CaptureRecord>(line);
                if (record is not null)
                    _records.Add(record);
            }

            if (_records.Count > MaxInMemory)
                _records.RemoveRange(0, _records.Count - MaxInMemory);
        }
        catch
        {
            // 文件损坏时忽略历史，从空开始
        }
    }

    /// <summary>升序数组的百分位（最近秩法）。</summary>
    private static long Percentile(long[] sortedAsc, double p)
    {
        if (sortedAsc.Length == 0)
            return 0;

        var index = (int)Math.Ceiling(p * sortedAsc.Length) - 1;
        index = Math.Clamp(index, 0, sortedAsc.Length - 1);
        return sortedAsc[index];
    }
}

