using System.Runtime.CompilerServices;

namespace TermQueryTool.Services;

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
    private readonly IQueryService _fallback;

    public DictionaryQueryService(LocalDictionaryService dictionary, IQueryService fallback)
    {
        _dictionary = dictionary;
        _fallback = fallback;
    }

    public async IAsyncEnumerable<string> QueryStreamAsync(
        string text,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        if (_dictionary.IsAvailable && LocalDictionaryService.IsDictionaryCandidate(text))
        {
            // SQLite 查询是同步的，放到线程池避免卡 UI（词库大时可能几十毫秒）
            var entry = await Task.Run(() => _dictionary.Lookup(text), ct).ConfigureAwait(false);

            if (entry is not null)
            {
                yield return entry.ToDisplayText();
                yield break;
            }
        }

        await foreach (var chunk in _fallback.QueryStreamAsync(text, ct).WithCancellation(ct))
            yield return chunk;
    }
}
