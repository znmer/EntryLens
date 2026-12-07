namespace EntryLens.Services;

/// <summary>某一家厂商提供的一个可选模型。</summary>
/// <param name="Id">请求体里 model 字段的值。</param>
/// <param name="Label">下拉里显示的名字。</param>
/// <param name="Note">一句话说明（选中有值才显示）。</param>
public sealed record ModelPreset(string Id, string Label, string Note = "");

/// <summary>
/// 一家 OpenAI 兼容的服务商。接口地址在这里写死，界面上只让用户选厂商和模型。
///
/// 之所以每家都留 <see cref="KeyUrl"/> 和 <see cref="DocsUrl"/>：申请 Key 的入口各家不同，
/// 让用户自己去搜是最容易卡住的一步。
/// </summary>
public sealed record ProviderPreset(
    string Id,
    string Name,
    string BaseUrl,
    string KeyUrl,
    string DocsUrl,
    string KeyHint,
    bool SupportsModelList,
    bool DisableThinking,
    bool PreferMaxCompletionTokens,
    ModelPreset[] Models,
    bool LocalNoKey = false,
    // 有免费档时写一句说明（「GLM Flash 免费」这种），空串表示得自己充钱。
    // 界面上据此在服务商下拉里打「免费」标，并在没 Key 时优先推荐这几家。
    string FreeTierNote = "",
    // 走自己的中转（试用通道）：不用 Key，但也不是跑在本机，文案与超时都不同。
    bool DemoChannel = false)
{
    /// <summary>聊天的完整地址。</summary>
    public string ChatEndpoint => BaseUrl.TrimEnd('/') + "/chat/completions";

    /// <summary>模型列表地址（拿不到就返回 null，界面不给刷新按钮）。</summary>
    public string? ModelsEndpoint => SupportsModelList ? BaseUrl.TrimEnd('/') + "/models" : null;

    /// <summary>
    /// 跑在本机、不需要密钥（Ollama 这类）。界面据此隐藏 Key 输入，
    /// 查询链放宽到 300 秒超时——本地模型慢，60 秒会切在半句话上。
    /// </summary>
    public bool IsLocal => LocalNoKey;

    /// <summary>有免费档：新用户不花钱就能把它跑起来。没 Key 时界面优先推荐这几家。</summary>
    public bool HasFreeTier => !string.IsNullOrWhiteSpace(FreeTierNote);

    /// <summary>要不要用户自己填 Key。本机模型和内置试用通道都不用。</summary>
    public bool NeedsKey => !LocalNoKey && !DemoChannel;

    /// <summary>走内置试用通道：不用 Key，但请求要带设备标识。</summary>
    public bool IsDemo => DemoChannel;
}

/// <summary>
/// 内置服务商表。原则：只放能在官方文档里查到的地址与模型名，
/// 查不到的宁可不写——模型下拉是可编辑的，用户自己能填，但错的预设会白让人试一次。
///
/// 模型 IDs 会随厂商迭代变化，所以每家都尽量支持 /models 刷新（那才是长期正确的来源），
/// 这里只是离线兜底。
/// </summary>
public static class ProviderCatalog
{
    /// <summary>自定义（手填地址）的标识。</summary>
    public const string CustomId = "custom";

    public static readonly ProviderPreset Custom = new(
        CustomId,
        "自定义",
        BaseUrl: "",
        KeyUrl: "",
        DocsUrl: "",
        KeyHint: "填你自己的接口地址与 Key，需要兼容 OpenAI 的 chat/completions。",
        SupportsModelList: false,
        DisableThinking: false,
        PreferMaxCompletionTokens: false,
        Models: Array.Empty<ModelPreset>());

    public static readonly IReadOnlyList<ProviderPreset> All = new ProviderPreset[]
    {
        // ===== 内置试用 =====
        // 不写明背后是谁：界面上只叫「快速试用」，模型只是个别名。
        // 地址写在这里而不是配置里，用户点了就能用；要换域名得发版，这是刻意的。
        new("trial", "快速试用（限时）",
            "https://1553053251-e256bkxs7n.ap-guangzhou.tencentscf.com/v1",
            "",
            "",
            "",
            SupportsModelList: false, DisableThinking: false, PreferMaxCompletionTokens: false,
            new[]
            {
                new ModelPreset("el-lite", "标准"),
            },
            DemoChannel: true),

        // ===== 国外 =====
        new("openai", "OpenAI",
            "https://api.openai.com/v1",
            "https://platform.openai.com/api-keys",
            "https://platform.openai.com/docs/models",
            "sk- 开头", SupportsModelList: true, DisableThinking: false, PreferMaxCompletionTokens: true,
            new[]
            {
                new ModelPreset("gpt-6.2-sol", "GPT-6.2 Sol", "旗舰，复杂解释最稳"),
                new ModelPreset("gpt-6.1-terra", "GPT-6.1 Terra", "均衡档"),
                new ModelPreset("gpt-6-luna", "GPT-6 Luna", "便宜、快"),
                new ModelPreset("gpt-5.6", "GPT-5.6"),
                new ModelPreset("gpt-5.4", "GPT-5.4"),
            }),

        new("anthropic", "Anthropic（Claude）",
            "https://api.anthropic.com/v1",
            "https://console.anthropic.com/settings/keys",
            "https://platform.claude.com/docs",
            "sk-ant- 开头", SupportsModelList: false, DisableThinking: false, PreferMaxCompletionTokens: false,
            new[]
            {
                new ModelPreset("claude-opus-5-5", "Claude Opus 5.5", "最强，也最贵"),
                new ModelPreset("claude-sonnet-5-5", "Claude Sonnet 5.5", "速度与质量均衡"),
                new ModelPreset("claude-fable-5-2", "Claude Fable 5.2"),
            }),

        new("google", "Google（Gemini）",
            "https://generativelanguage.googleapis.com/v1beta/openai",
            "https://aistudio.google.com/apikey",
            "https://ai.google.dev/gemini-api/docs/models",
            "AIza 开头", SupportsModelList: true, DisableThinking: false, PreferMaxCompletionTokens: false,
            new[]
            {
                new ModelPreset("gemini-4-hydrogen", "Gemini 4 Hydrogen", "旗舰"),
                new ModelPreset("gemini-4-neon", "Gemini 4 Neon"),
                new ModelPreset("gemini-3.8-flash", "Gemini 3.8 Flash", "快、额度大方"),
                new ModelPreset("gemini-3-flash", "Gemini 3 Flash"),
                new ModelPreset("gemini-3.1-flash-lite", "Gemini 3.1 Flash Lite", "最便宜"),
            },
            FreeTierNote: "有免费档"),

        new("xai", "xAI（Grok）",
            "https://api.x.ai/v1",
            "https://console.x.ai",
            "https://docs.x.ai/docs/models",
            "xai- 开头", SupportsModelList: true, DisableThinking: false, PreferMaxCompletionTokens: false,
            new[]
            {
                new ModelPreset("grok-4.7", "Grok 4.7", "旗舰"),
                new ModelPreset("grok-4.6", "Grok 4.6"),
                new ModelPreset("grok-4.3", "Grok 4.3", "长文本性价比高"),
                new ModelPreset("grok-build-0.1", "Grok Build 0.1", "便宜"),
            }),

        new("mistral", "Mistral",
            "https://api.mistral.ai/v1",
            "https://console.mistral.ai/api-keys",
            "https://docs.mistral.ai/models",
            "32 位十六进制", SupportsModelList: true, DisableThinking: false, PreferMaxCompletionTokens: false,
            new[]
            {
                new ModelPreset("mistral-large-latest", "Mistral Large", "旗舰"),
                new ModelPreset("mistral-medium-latest", "Mistral Medium"),
                new ModelPreset("mistral-small-latest", "Mistral Small", "便宜、快"),
                new ModelPreset("magistral-medium-latest", "Magistral Medium", "会先推理再答"),
                new ModelPreset("codestral-latest", "Codestral", "偏代码"),
            }),

        new("groq", "Groq",
            "https://api.groq.com/openai/v1",
            "https://console.groq.com/keys",
            "https://console.groq.com/docs/models",
            "gsk_ 开头", SupportsModelList: true, DisableThinking: false, PreferMaxCompletionTokens: false,
            new[]
            {
                new ModelPreset("openai/gpt-oss-120b", "GPT-OSS 120B", "开源旗舰，速度极快"),
                new ModelPreset("openai/gpt-oss-20b", "GPT-OSS 20B", "最快最便宜"),
                new ModelPreset("qwen/qwen3.8-27b", "Qwen3.8 27B"),
                new ModelPreset("llama-3.3-70b-versatile", "Llama 3.3 70B"),
            },
            FreeTierNote: "有免费档"),

        new("openrouter", "OpenRouter（聚合）",
            "https://openrouter.ai/api/v1",
            "https://openrouter.ai/keys",
            "https://openrouter.ai/models",
            "sk-or- 开头", SupportsModelList: true, DisableThinking: false, PreferMaxCompletionTokens: false,
            new[]
            {
                new ModelPreset("openai/gpt-6.2-sol", "GPT-6.2 Sol"),
                new ModelPreset("anthropic/claude-sonnet-5-5", "Claude Sonnet 5.5"),
                new ModelPreset("google/gemini-4-hydrogen", "Gemini 4 Hydrogen"),
                new ModelPreset("deepseek/deepseek-v4-pro", "DeepSeek V4 Pro"),
                new ModelPreset("x-ai/grok-4.7", "Grok 4.7"),
            },
            FreeTierNote: "有 :free 模型"),

        // ===== 国内 =====
        new("deepseek", "DeepSeek（深度求索）",
            "https://api.deepseek.com",
            "https://platform.deepseek.com/api_keys",
            "https://api-docs.deepseek.com/zh-cn/",
            "sk- 开头", SupportsModelList: true, DisableThinking: true, PreferMaxCompletionTokens: false,
            new[]
            {
                new ModelPreset("deepseek-flash", "DeepSeek Flash", "默认，快且便宜"),
                new ModelPreset("deepseek-v4-pro", "DeepSeek V4 Pro", "更强，慢一点"),
            }),

        new("moonshot", "月之暗面（Kimi）",
            "https://api.moonshot.cn/v1",
            "https://platform.moonshot.cn/console/api-keys",
            "https://platform.moonshot.cn/docs",
            "sk- 开头", SupportsModelList: true, DisableThinking: false, PreferMaxCompletionTokens: true,
            new[]
            {
                new ModelPreset("kimi-k3.1-pro", "Kimi K3.1 Pro", "旗舰"),
                new ModelPreset("kimi-k3.1-pro-highspeed", "Kimi K3.1 Pro 高速版"),
                new ModelPreset("kimi-k3", "Kimi K3"),
                new ModelPreset("kimi-k2.7-code", "Kimi K2.7 Code", "偏代码"),
                new ModelPreset("kimi-k2.6", "Kimi K2.6"),
            }),

        new("zhipu", "智谱（GLM）",
            "https://open.bigmodel.cn/api/paas/v4",
            "https://open.bigmodel.cn/usercenter/apikeys",
            "https://docs.bigmodel.cn/cn/guide/start/model-overview",
            "形如 xxxx.yyyy", SupportsModelList: true, DisableThinking: false, PreferMaxCompletionTokens: false,
            new[]
            {
                new ModelPreset("glm-5.4", "GLM-5.4", "旗舰"),
                new ModelPreset("glm-5.3", "GLM-5.3"),
                new ModelPreset("glm-5.3-flash", "GLM-5.3 Flash", "快、便宜"),
                new ModelPreset("glm-4.7-flash", "GLM-4.7 Flash", "免费额度"),
            },
            FreeTierNote: "GLM-4.7 Flash 免费"),

        new("dashscope", "阿里（通义千问）",
            "https://dashscope.aliyuncs.com/compatible-mode/v1",
            "https://bailian.console.aliyun.com/?tab=model#/api-key",
            "https://help.aliyun.com/zh/model-studio/getting-started/models",
            "sk- 开头", SupportsModelList: true, DisableThinking: false, PreferMaxCompletionTokens: false,
            new[]
            {
                new ModelPreset("qwen4-max", "Qwen4 Max", "旗舰"),
                new ModelPreset("qwen3.8-flash", "Qwen3.8 Flash", "快、便宜"),
                new ModelPreset("qwen3.7-plus", "Qwen3.7 Plus"),
            }),

        new("ark", "字节（豆包）",
            "https://ark.cn-beijing.volces.com/api/v3",
            "https://console.volcengine.com/ark/region:cn-beijing/apikey",
            "https://www.volcengine.com/docs/82379",
            "形如 xxxx-xxxx", SupportsModelList: true, DisableThinking: true, PreferMaxCompletionTokens: false,
            new[]
            {
                new ModelPreset("doubao-seed-2-1-pro-260915", "Doubao Seed 2.1 Pro", "旗舰"),
            }),

        new("qianfan", "百度（文心 · 千帆）",
            "https://qianfan.baidubce.com/v2",
            "https://console.bce.baidu.com/qianfan/ais/console/applicationConsole/application",
            "https://cloud.baidu.com/doc/qianfan-api/index.html",
            "bce-v3/ 开头", SupportsModelList: false, DisableThinking: false, PreferMaxCompletionTokens: false,
            new[]
            {
                new ModelPreset("ernie-5.5-flash-preview", "ERNIE 5.5 Flash", "预览版，1M 上下文"),
                new ModelPreset("ernie-4.0-turbo-8k", "ERNIE 4.0 Turbo"),
                new ModelPreset("ernie-speed-8k", "ERNIE Speed", "便宜"),
            }),

        new("minimax", "MiniMax",
            "https://api.minimaxi.com/v1",
            "https://platform.minimaxi.com/user-center/basic-information/interface-key",
            "https://platform.minimaxi.com/document",
            "sk- 开头", SupportsModelList: false, DisableThinking: false, PreferMaxCompletionTokens: false,
            new[]
            {
                new ModelPreset("MiniMax-M3", "MiniMax M3", "1M 上下文"),
                new ModelPreset("MiniMax-M2.7", "MiniMax M2.7"),
                new ModelPreset("MiniMax-M2-her", "MiniMax M2-her", "角色扮演向"),
            }),

        new("hunyuan", "腾讯（混元）",
            "https://api.hunyuan.cloud.tencent.com/v1",
            "https://console.cloud.tencent.com/hunyuan/api-key",
            "https://cloud.tencent.com/document/product/1729",
            "sk- 开头", SupportsModelList: false, DisableThinking: false, PreferMaxCompletionTokens: false,
            new[]
            {
                new ModelPreset("hunyuan-turbos-latest", "混元 TurboS", "主力"),
                new ModelPreset("hunyuan-t1-latest", "混元 T1", "会先推理"),
                new ModelPreset("hunyuan-vision-latest", "混元 Vision"),
                new ModelPreset("hunyuan-lite", "混元 Lite", "免费额度"),
            },
            FreeTierNote: "混元 Lite 免费"),

        new("siliconflow", "硅基流动（SiliconFlow）",
            "https://api.siliconflow.cn/v1",
            "https://cloud.siliconflow.cn/account/ak",
            "https://docs.siliconflow.cn",
            "sk- 开头", SupportsModelList: true, DisableThinking: false, PreferMaxCompletionTokens: false,
            new[]
            {
                // 这家的模型名必须带厂商前缀：少写一段时 /models 照样 200，
                // 真正提问才回「Model does not exist」，所以预设一律写全。
                new ModelPreset("deepseek-ai/DeepSeek-V4-Flash", "DeepSeek V4 Flash", "默认，快且便宜"),
                new ModelPreset("deepseek-ai/DeepSeek-V4.1-Flash", "DeepSeek V4.1 Flash"),
                new ModelPreset("deepseek-ai/DeepSeek-V4-Pro", "DeepSeek V4 Pro", "更强，慢一点"),
                new ModelPreset("zai-org/GLM-5.3-Flash", "GLM-5.3 Flash", "快、便宜"),
                new ModelPreset("Qwen/Qwen3.8-27B", "Qwen3.8 27B", "按量计费"),
            },
            FreeTierNote: "新用户赠额度"),

        // ===== 本地 =====
        // Ollama 的 OpenAI 兼容层在 /v1，模型名就是 `ollama list` 里那一列。
        // 不用 Key，但要占住一个厂商位——否则用户只能去「自定义」手填，
        // 还得随便编一个假 Key 才能过 RequireKey。
        new("ollama", "Ollama（本机）",
            "http://localhost:11434/v1",
            KeyUrl: "",
            DocsUrl: "https://docs.ollama.com/api/openai-compatibility",
            KeyHint: "本地模型不用 Key，装好 Ollama 并 ollama pull 过模型即可。",
            SupportsModelList: true, DisableThinking: true, PreferMaxCompletionTokens: false,
            new[]
            {
                new ModelPreset("deepseek-r1:14b", "DeepSeek R1 14B", "本地推理，会先想再答"),
                new ModelPreset("qwen3:8b", "Qwen3 8B", "中文好，8G 显存够"),
                new ModelPreset("llama3.1:8b", "Llama 3.1 8B"),
                new ModelPreset("gemma3:12b", "Gemma 3 12B"),
            },
            LocalNoKey: true),
    };

    public static ProviderPreset Find(string? id)
        => All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Custom;

    /// <summary>
    /// 从完整聊天地址反查厂商。老配置里只有 ApiEndpoint，没有 ProviderId，
    /// 升级上来时靠这个认领，避免一升级就变成「自定义」。
    /// </summary>
    public static ProviderPreset? MatchByEndpoint(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
            return null;

        var normalized = endpoint.Trim().TrimEnd('/').ToLowerInvariant();

        // 长地址优先：万一某家的 BaseUrl 是另一家的前缀，先match更具体的那条
        foreach (var provider in All.OrderByDescending(p => p.BaseUrl.Length))
        {
            if (normalized.StartsWith(provider.BaseUrl.ToLowerInvariant(), StringComparison.Ordinal))
                return provider;
        }

        return null;
    }

    /// <summary>
    /// 由聊天地址推出模型列表地址。去掉末尾的 /chat/completions 再拼 /models ——
    /// 直接用 Uri 相对路径会丢掉 /v1，OpenAI 那类地址就查不到。
    /// </summary>
    public static string? ModelsEndpointFor(string? chatEndpoint)
    {
        if (string.IsNullOrWhiteSpace(chatEndpoint))
            return null;

        var trimmed = chatEndpoint.Trim().TrimEnd('/');
        foreach (var suffix in new[] { "/chat/completions", "/completions" })
        {
            if (trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return trimmed[..^suffix.Length] + "/models";
            }
        }

        return null;
    }
}
