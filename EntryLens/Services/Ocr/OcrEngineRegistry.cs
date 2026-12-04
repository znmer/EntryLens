using Serilog;

namespace EntryLens.Services.Ocr;

/// <summary>
/// 本地 OCR 引擎登记处。集中决定：
/// 1) 按 Id 取某个引擎（设置页选定后走这条）；
/// 2) 选定引擎不可用时，挑另一个可用引擎兜底。
///
/// 0.9.3 起只剩微信 OCR 与 RapidOCR：系统 OCR 与视觉模型通道已移除。
/// 顺序即优先级：微信 OCR（中文最准）→ RapidOCR（开源备选）。
/// </summary>
public sealed class OcrEngineRegistry
{
    /// <summary>按质量从高到低排列。</summary>
    private readonly List<ITextRecognizer> _engines;

    public OcrEngineRegistry(WeChatOcrRecognizer wechat, RapidOcrRecognizer rapid)
    {
        _engines = new List<ITextRecognizer> { wechat, rapid };
    }

    public IReadOnlyList<ITextRecognizer> All => _engines;

    public ITextRecognizer? Find(string id)
        => _engines.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>挑一个可用的引擎；<paramref name="exceptId"/> 用于排除刚判定不可用的那个。</summary>
    public ITextRecognizer? PickAvailable(string? exceptId = null)
    {
        var picked = _engines.FirstOrDefault(e =>
            e.IsAvailable && !string.Equals(e.Id, exceptId, StringComparison.OrdinalIgnoreCase));

        if (picked is null)
            Log.Warning("没有任何可用的本地 OCR 引擎");
        else
            Log.Debug("兜底选用引擎：{Engine}（{Id}）", picked.DisplayName, picked.Id);

        return picked;
    }

    /// <summary>设置页展示用：逐个列出状态。</summary>
    public string DescribeAll()
        => string.Join(Environment.NewLine, _engines.Select(e => "· " + e.StatusText));
}
