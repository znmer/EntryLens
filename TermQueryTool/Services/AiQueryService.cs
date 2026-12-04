using System.Runtime.CompilerServices;

namespace TermQueryTool.Services;

/// <summary>
/// AI 查询统一抽象。桌面端只依赖此接口，本地词典/云端大模型/服务端 Agent 一行切换。
/// 对齐项目书 5「Microsoft.Extensions.AI IChatClient 统一」思想，这里自写轻量接口避免引重包。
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

/// <summary>
/// 假实现：模拟大模型流式逐字输出，用于先跑通「取词 → 流式渲染」链路。
/// 接真 API 时新增一个实现类替换即可，接口不变。
/// </summary>
public sealed class FakeQueryService : IQueryService
{
    private readonly Random _random = new();

    public async IAsyncEnumerable<string> QueryStreamAsync(string text, [EnumeratorCancellation] CancellationToken ct = default)
    {
        // 模拟「首字延迟」——项目书 4.3 说这是延迟大头，这里给个可见的等待
        await Task.Delay(150, ct);

        var answer = BuildAnswer(text);

        // 按 1~3 字切块模拟流式输出
        for (var i = 0; i < answer.Length;)
        {
            ct.ThrowIfCancellationRequested();
            var step = _random.Next(1, 4);
            var chunk = answer.Substring(i, Math.Min(step, answer.Length - i));
            yield return chunk;
            i += step;
            await Task.Delay(12, ct);
        }
    }

    private string BuildAnswer(string text)
    {
        var trimmed = text.Trim();
        var preview = trimmed.Length > 50 ? trimmed[..50] + "…" : trimmed;
        return $"「{preview}」\n\n" +
               "这是假查询服务的流式回答，用于验证取词链路。\n" +
               "接入真实大模型后，这里会返回 AI 对所选内容的解释。\n\n" +
               "（流式输出中，逐字渲染……）";
    }
}
