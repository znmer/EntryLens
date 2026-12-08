using System.Runtime.CompilerServices;

namespace EntryLens.Services;

/// <summary>
/// 本地词典优先装饰器：命中词典直接返回（1ms 级），未命中转发给内层（AI）。
///
/// 这是项目书 4.3「本地词典吃掉大部分术语请求」的落点：
/// 划词场景里相当比例是单个术语，这类请求不必走大模型。
///
/// 链式关系：Dictionary( Cached( DeepSeek ) )
///   词典最快 → 其次缓存 → 最后才是真实请求
/// </summary>
public sealed class DictionaryQueryService : IQueryService
{
    private readonly LocalDictionaryService _dictionary;
    private readonly AppSettings _settings;
    private readonly IQueryService _fallback;

    public DictionaryQueryService(LocalDictionaryService dictionary, AppSettings settings, IQueryService fallback)
    {
        _dictionary = dictionary;
        _settings = settings;
        _fallback = fallback;
    }

    public async IAsyncEnumerable<string> QueryStreamAsync(
        string text,
        QueryContext? context = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        // 开关与「跳过词典」都在这里拦：设置页关掉、或弹窗点了「问问 AI」，都直达模型
        var enabled = _settings.UseLocalDictionary && _dictionary.IsAvailable;
        var skipped = context?.SkipDictionary == true;

        if (enabled && !skipped && LocalDictionaryService.IsDictionaryCandidate(text))
        {
            // SQLite 查询是同步的，放到线程池避免卡 UI（词库大时可能几十毫秒）
            var entry = await Task.Run(() => _dictionary.Lookup(text), ct).ConfigureAwait(false);

            if (entry is not null)
            {
                if (context is not null)
                    context.Source = AnswerSource.Dictionary;

                yield return entry.ToDisplayText();
                yield break;
            }
        }

        if (context is not null)
            context.Source = AnswerSource.Ai;

        await foreach (var chunk in _fallback.QueryStreamAsync(text, context, ct).WithCancellation(ct))
            yield return chunk;
    }
}

