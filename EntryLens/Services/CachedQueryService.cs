using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Caching.Memory;

namespace EntryLens.Services;

/// <summary>
/// 查询缓存装饰器（装饰器模式）：包在任意 IQueryService 外面，不改调用方代码。
///
/// 命中：整段一次性返回，几乎 0 延迟（项目书 4.3「LRU 缓存吃掉重复请求」）。
/// 未命中：转发给内层，边流式返回边收全文，结束后写入缓存。
///
/// 淘汰语义说明（不夸大）：MemoryCache 在达到 SizeLimit 时不保证严格 LRU，
/// 而是按条目优先级与最近访问时间做压缩淘汰，属近似 LRU；配合滑动+绝对过期控制内存。
/// </summary>
public sealed class CachedQueryService : IQueryService
{
    private readonly IQueryService _inner;
    private readonly IMemoryCache _cache;

    /// <summary>缓存命名空间按需计算（设置页换模型后不会误命中旧模型的缓存）。</summary>
    private readonly Func<string> _namespaceProvider;

    private const int MaxCacheableChars = 2000;   // 超长文本不缓存（避免大对象占内存）

    private static readonly MemoryCacheEntryOptions EntryOptions = new()
    {
        Size = 1,
        SlidingExpiration = TimeSpan.FromHours(2),
        AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(12),
        Priority = CacheItemPriority.Normal,
    };

    public CachedQueryService(IQueryService inner, IMemoryCache cache, Func<string>? namespaceProvider = null)
    {
        _inner = inner;
        _cache = cache;
        _namespaceProvider = namespaceProvider ?? (() => "q");
    }

    public async IAsyncEnumerable<string> QueryStreamAsync(
        string text,
        QueryContext? context = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var key = BuildKey(text);

        if (_cache.TryGetValue(key, out string? cached) && !string.IsNullOrEmpty(cached))
        {
            yield return cached;
            yield break;
        }

        var builder = new StringBuilder();
        var cacheable = text.Length <= MaxCacheableChars;

        await foreach (var chunk in _inner.QueryStreamAsync(text, context, ct).WithCancellation(ct))
        {
            if (cacheable)
                builder.Append(chunk);

            yield return chunk;
        }

        // 取消或抛异常时不会走到这里，不会写入半截答案
        if (cacheable && builder.Length > 0)
            _cache.Set(key, builder.ToString(), EntryOptions);
    }

    /// <summary>
    /// 缓存键：命名空间 + 规范化文本。规范化只做 Trim 与空白折叠，
    /// 不做大小写/全半角变换（避免把语义不同的输入混为一谈）。
    /// </summary>
    private string BuildKey(string text)
    {
        var normalized = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return $"{_namespaceProvider()}:{normalized}";
    }
}

