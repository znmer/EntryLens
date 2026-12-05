using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Serilog;

namespace EntryLens.Services;

/// <summary>
/// DeepSeek 真实实现（OpenAI 兼容，SSE 流式）。
/// 端点 / 模型 / Key 全部来自 <see cref="AppSettings"/>，设置页改完即时生效。
/// </summary>
public sealed class DeepSeekQueryService : IQueryService
{
    /// <summary>文本模型（缓存 key 需要区分模型，换模型后不吃旧缓存）。</summary>
    public string Model => _settings.TextModel;

    /// <summary>缓存命名空间：模型/语言/自定义提示词任一变化都要换一套缓存。</summary>
    public string CacheNamespace => $"ds:{_settings.TextModel}:{_settings.AnswerLanguage}:{_settings.CustomPrompt}";

    private readonly AppSettings _settings;

    /// <summary>
    /// 共享 HttpClient：
    /// - SocketsHttpHandler 显式管理连接池，PooledConnectionLifetime 让 DNS 变更能生效
    /// - 单例复用避免端口耗尽（.NET 反模式：每次 new HttpClient）
    /// </summary>
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            MaxConnectionsPerServer = 4,
            ConnectTimeout = TimeSpan.FromSeconds(10),
        };

        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
    }

    public DeepSeekQueryService(AppSettings settings)
    {
        _settings = settings;
    }

    private string RequireKey()
    {
        var key = _settings.EffectiveApiKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new InvalidOperationException(
                "还没有填写 API Key，无法使用 AI 查询。请到「设置」里填写。");
        }
        return key;
    }

    /// <summary>
    /// 预建连：启动时先打一次轻量请求，把 TCP/TLS 握手提前做掉，
    /// 用户第一次划词不必等握手（项目书 v1「启动预建连」）。失败静默。
    /// </summary>
    public async Task WarmUpAsync(CancellationToken ct = default)
    {
        try
        {
            var modelsUrl = new Uri(new Uri(_settings.ApiEndpoint), "/models").ToString();

            using var request = new HttpRequestMessage(HttpMethod.Get, modelsUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", RequireKey());

            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            Log.Information("预建连完成：{Status}", (int)response.StatusCode);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "预建连失败（不影响后续查询）");
        }
    }

    public async IAsyncEnumerable<string> QueryStreamAsync(
        string text, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var endpoint = _settings.ApiEndpoint;
        var model = _settings.TextModel;
        var stream = _settings.StreamOutput;

        var body = new
        {
            model,
            messages = new object[]
            {
                new { role = "system", content = BuildSystemPrompt() },
                new { role = "user", content = BuildPrompt(text) },
            },
            stream,
            max_tokens = _settings.MaxTokens,
            // 关思考模式：划词查询是「解释/提取」类格式型任务，官方建议关闭，
            // 直接出 content、跳过 reasoning_content，大幅降低首字延迟与 token。
            thinking = new { type = "disabled" },
        };

        Log.Information("提问：模型={Model} 文本长度={Len} 预览={Preview}",
            model, text.Length, Preview(text));

        using var request = BuildRequest(endpoint, RequireKey(), body, stream);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

        if (!response.IsSuccessStatusCode)
        {
            var bodyText = await response.Content.ReadAsStringAsync(ct);
            Log.Error("接口返回 {Status}：{Body}", (int)response.StatusCode, Truncate(bodyText, 500));
            throw new HttpRequestException(DescribeFailure((int)response.StatusCode, bodyText));
        }

        // 非流式：一次拿到整段回答，作为单段交给上层（界面渲染一次，没有打字机效果）
        if (!stream)
        {
            var json = await response.Content.ReadAsStringAsync(ct);
            var whole = ExtractMessage(json);
            if (!string.IsNullOrEmpty(whole))
                yield return whole;
            yield break;
        }

        await using var streamBody = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(streamBody);

        while (!reader.EndOfStream)
        {
            ct.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(line))
                continue;

            // SSE 数据行：data: {...}
            if (!line.StartsWith("data:", StringComparison.Ordinal))
                continue;

            var payload = line["data:".Length..].Trim();
            if (payload == "[DONE]")
                yield break;

            var delta = ExtractDelta(payload);
            if (!string.IsNullOrEmpty(delta))
                yield return delta;
        }
    }

    /// <summary>连通性自检：用当前配置测试。</summary>
    public Task<(bool Ok, string Message)> TestConnectionAsync(CancellationToken ct = default)
        => TestConnectionAsync(_settings.ApiEndpoint, _settings.EffectiveApiKey, ct);

    /// <summary>
    /// 连通性自检（设置页「测试」按钮用）：显式传入用户刚输入的地址与 Key，
    /// 不必先保存到磁盘也能验证是否可用。
    /// </summary>
    public async Task<(bool Ok, string Message)> TestConnectionAsync(
        string endpoint, string key, CancellationToken ct = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(key))
                return (false, "还没有填写 API Key。");

            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var endpointUri))
                return (false, "接口地址格式不正确，需要 http(s) 开头的完整地址。");

            var modelsUrl = new Uri(endpointUri, "/models").ToString();

            using var request = new HttpRequestMessage(HttpMethod.Get, modelsUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);

            using var response = await Http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);

            if (response.IsSuccessStatusCode)
            {
                Log.Information("连通性测试通过：{Url}", modelsUrl);
                return (true, "连接正常，Key 有效。");
            }

            if ((int)response.StatusCode is 401 or 403)
                return (false, "Key 无效或无权限（401/403）。");

            return (false, $"接口返回 {(int)response.StatusCode}：{Truncate(text, 200)}");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "连通性测试失败");
            return (false, $"请求失败：{ex.Message}");
        }
    }

    private static HttpRequestMessage BuildRequest(string endpoint, string apiKey, object body, bool stream)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        if (stream)
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        return request;
    }

    /// <summary>
    /// 把 HTTP 失败翻译成人能看懂的话。原始 JSON 记日志，界面上只显示要点，
    /// 避免 401 那种一长串 {"error":{...}} 直接糊在弹窗里。
    /// </summary>
    private static string DescribeFailure(int status, string body)
        => status switch
        {
            401 => "API Key 无效或已被吊销（401）。请到「设置」里重新填写。",
            403 => "当前 Key 没有访问权限（403）。",
            404 => "接口地址或模型名不存在（404）。请检查设置里的端点与模型名。",
            402 => "账户余额不足（402）。",
            429 => "请求太频繁或超出配额（429），稍后再试。",
            500 or 502 or 503 or 504 => $"服务端暂时不可用（{status}），稍后再试。",
            _ => $"接口返回 {status}：{Truncate(body, 200)}",
        };

    /// <summary>
    /// 组系统提示词：内置规则 + 用户可调的回答语言 + 自定义提示词。
    /// 内置默认值放在这里，设置页只暴露「语言」「自定义提示词」这类用户能理解的项。
    /// </summary>
    private string BuildSystemPrompt()
    {
        var sb = new StringBuilder();
        sb.AppendLine("你是划词查询助手。用户选中的可能是英文单词、术语、缩写、报错信息或代码片段。");
        sb.AppendLine("要求：");
        sb.AppendLine("1. 直接给出简洁解释，先一句话结论，再补充必要说明。");
        sb.AppendLine("2. 英文术语给出中文释义，专业术语给出通俗解释。");
        sb.AppendLine("3. 报错信息说明原因和常见解决办法。");
        sb.AppendLine("4. 用 Markdown 组织回答，适当使用小标题或列表，方便快速扫读。");
        sb.AppendLine("5. 不用寒暄，不重复原文，控制篇幅。");
        sb.AppendLine(_settings.AnswerLanguage == AnswerLanguage.English
            ? "6. 全程用英文回答。"
            : "6. 全程用中文回答。");

        var custom = _settings.CustomPrompt?.Trim();
        if (!string.IsNullOrEmpty(custom))
        {
            sb.AppendLine();
            sb.AppendLine("用户额外要求（优先遵守）：");
            sb.AppendLine(custom);
        }

        return sb.ToString();
    }

    private static string BuildPrompt(string text)
        => $"请解释以下内容：\n\n{text}";

    /// <summary>非流式响应：一次取出完整回答（choices[0].message.content）。</summary>
    private static string? ExtractMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var choices = doc.RootElement.GetProperty("choices");
            if (choices.GetArrayLength() == 0)
                return null;

            var message = choices[0].GetProperty("message");
            if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                return content.GetString();

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ExtractDelta(string json)
    {        try
        {
            using var doc = JsonDocument.Parse(json);
            var choices = doc.RootElement.GetProperty("choices");
            if (choices.GetArrayLength() == 0)
                return null;

            var delta = choices[0].GetProperty("delta");
            if (delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                return content.GetString();

            // 兜底：思考模式未关闭时，正文在 reasoning_content（仅作降级，正常应走 content）
            if (delta.TryGetProperty("reasoning_content", out var reasoning) && reasoning.ValueKind == JsonValueKind.String)
                return reasoning.GetString();

            return null;
        }
        catch (JsonException)
        {
            return null; // 非标准数据行，忽略
        }
    }

    private static string Preview(string text)
        => text.Length <= 40 ? text : text[..40] + "…";

    private static string Truncate(string s, int max)
        => string.IsNullOrEmpty(s) ? "" : (s.Length <= max ? s : s[..max] + "…");
}

