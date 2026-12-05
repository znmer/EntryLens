namespace EntryLens.Services;

/// <summary>
/// AI 查询统一抽象。调用方只依赖此接口，本地词典 / 云端大模型 / 服务端 Agent 可整条替换。
/// 实现链（见 App.ConfigureServices）：DictionaryQueryService → CachedQueryService → DeepSeekQueryService。
/// </summary>
public interface IQueryService
{
    /// <summary>
    /// 流式查询。逐段 yield 返回答案文本，首段即渲染，不等待全文。
    /// </summary>
    /// <param name="text">取词原文。</param>
    /// <param name="ct">取消标记（重复触发时取消在途请求）。</param>
    IAsyncEnumerable<string> QueryStreamAsync(string text, CancellationToken ct = default);
}
