using Serilog;

namespace TermQueryTool.Services.Ocr;

/// <summary>
/// 本地 OCR 引擎登记处。集中决定：
/// 1) 按 Id 取某个引擎（设置页选定后走这条）；
/// 2) 「本地优先」模式下挑哪个引擎（按质量排：微信 → RapidOCR → 系统）。
/// </summary>
public sealed class OcrEngineRegistry
{
    /// <summary>按质量从高到低排好序，PickPreferredLocal 直接用这个顺序。</summary>
    private readonly List<ITextRecognizer> _engines;

    public OcrEngineRegistry(
        ScreenOcrService system,
        WeChatOcrRecognizer wechat,
        RapidOcrRecognizer rapid)
    {
        _engines = new List<ITextRecognizer> { wechat, rapid, system };
    }

    public IReadOnlyList<ITextRecognizer> All => _engines;

    public ITextRecognizer? Find(string id)
        => _engines.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>挑当前可用的最优本地引擎；全不可用返回 null。</summary>
    public ITextRecognizer? PickPreferredLocal()
    {
        var picked = _engines.FirstOrDefault(e => e.IsAvailable);
        if (picked is null)
            Log.Warning("没有任何可用的本地 OCR 引擎");
        else
            Log.Debug("本地优先模式选用引擎：{Engine}（{Id}）", picked.DisplayName, picked.Id);

        return picked;
    }

    /// <summary>设置页展示用：逐个列出状态。</summary>
    public string DescribeAll()
        => string.Join(Environment.NewLine, _engines.Select(e => "· " + e.StatusText));
}
