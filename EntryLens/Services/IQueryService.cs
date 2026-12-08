namespace EntryLens.Services;

/// <summary>答案来源：决定弹窗里显示哪个标签、点「追问」时该追问还是换 AI 重答。</summary>
public enum AnswerSource
{
    /// <summary>大模型（含缓存后的模型答案）。</summary>
    Ai,

    /// <summary>本地词库直接命中，没走模型。</summary>
    Dictionary,
}

/// <summary>
/// 单次查询的上下文：调用方建一个传进链里，链路把「这次是谁答的」写回来。
/// 用显式参数而不是全局状态，是因为弹窗可以叠好几层、同时有在途请求。
/// </summary>
public sealed class QueryContext
{
    /// <summary>答案来源，由命中的那一层写入。</summary>
    public AnswerSource Source { get; set; } = AnswerSource.Ai;

    /// <summary>跳过本地词典，强制走模型（弹窗里「问问 AI」用）。</summary>
    public bool SkipDictionary { get; set; }
}

/// <summary>
/// AI 查询统一抽象。调用方只依赖此接口，本地词典 / 云端大模型 / 服务端 Agent 可整条替换。
/// 实现链（见 App.ConfigureServices）：DictionaryQueryService → CachedQueryService → ChatQueryService。
/// </summary>
public interface IQueryService
{
    /// <summary>
    /// 流式查询。逐段 yield 返回答案文本，首段即渲染，不等待全文。
    /// </summary>
    /// <param name="text">取词原文。</param>
    /// <param name="context">本次查询的来源/旁路设置；不传表示默认走完整链路。</param>
    /// <param name="ct">取消标记（重复触发时取消在途请求）。</param>
    IAsyncEnumerable<string> QueryStreamAsync(
        string text,
        QueryContext? context = null,
        CancellationToken ct = default);
}
