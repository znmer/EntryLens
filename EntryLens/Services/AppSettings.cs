using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EntryLens.Services;

/// <summary>截图后用什么识别文字。</summary>
public enum ImageRecognitionMode
{
    // 0/1/2 是 0.9.2 及更早版本的选项，已从界面移除；
    // 保留枚举名只为让老 config.json 能正常反序列化，Load() 会把它们统一迁移成 WeChatOcr。

    /// <summary>【已移除】系统内建 OCR。</summary>
    SystemOcr = 0,

    /// <summary>【已移除】视觉大模型直接读图。</summary>
    VisionModel = 1,

    /// <summary>【已移除】本地引擎优先、失败再交给视觉模型。</summary>
    SystemOcrThenVision = 2,

    /// <summary>微信 OCR——和微信「截图识字」同一套引擎，中文/中英混排质量最好，完全离线。</summary>
    WeChatOcr = 3,

    /// <summary>RapidOCR——PaddleOCR 的 ONNX 版，开源可分发，作为备选引擎。</summary>
    RapidOcr = 4,
}

/// <summary>AI 回答使用的语言。</summary>
public enum AnswerLanguage
{
    Chinese = 0,
    English = 1,
}

/// <summary>回答详细度。只影响系统提示里的篇幅要求，不换模型。</summary>
public enum AnswerStyle
{
    /// <summary>只给结论，一两句话。</summary>
    Concise = 0,

    /// <summary>先结论再补充（默认）。</summary>
    Normal = 1,

    /// <summary>给例子、边界情况、相关概念。</summary>
    Detailed = 2,
}

/// <summary>界面主题。</summary>
public enum ThemeMode
{
    /// <summary>跟随 Windows 的浅色/深色设置。</summary>
    System = 0,

    Light = 1,
    Dark = 2,
}

/// <summary>
/// 应用配置。存到 exe 同目录 config.json（便携）。
/// </summary>
public sealed class AppSettings
{
    /// <summary>
    /// 静默更新重启后带给新进程的标记。新进程看到它就不显示主窗口，
    /// 用户不会察觉程序在后台换过版本。
    /// </summary>
    public const string SilentRestartArg = "--silent-restart";

    // 便携版：exe 同目录；安装版：安装根目录（更新只替换 current，不会覆盖配置）
    private static readonly string ConfigPath = AppPaths.ConfigFile;

    /// <summary>
    /// 配置结构版本。用于「老配置升级到新默认」这类一次性迁移。
    /// 老版本 config.json 里没有这个字段（反序列化后为 null），据此判断需要迁移。
    /// v2：移除系统 OCR / 视觉模型 / 本地优先三项；新增外观、回答语言、自定义提示词。
    /// v3：接口改为「厂商 + 模型」，新增 ProviderId。
    /// </summary>
    public const int CurrentConfigVersion = 3;

    /// <summary>配置版本号；null 表示这是升级前留下的老配置。</summary>
    public int? ConfigVersion { get; set; }

    // ===== 触发 =====

    /// <summary>热键修饰键（Ctrl=2, Alt=1, Shift=4, Win=8，可组合相加）。</summary>
    public uint HotKeyModifiers { get; set; } = 0;

    /// <summary>热键主键虚拟键码。默认 F8=0x77。</summary>
    public uint HotKeyVk { get; set; } = 0x77;

    /// <summary>是否启用鼠标触发（中键/侧键）。</summary>
    public bool MouseTriggerEnabled { get; set; } = false;

    /// <summary>
    /// 鼠标触发按钮位标志：Middle=1, XButton1=2, XButton2=4，可相加。
    /// 默认只开侧键 XButton1（后退键），避免中键干扰滚轮点击。
    /// </summary>
    public int MouseTriggerButtons { get; set; } = 2;

    /// <summary>
    /// 前台处于全屏（独占全屏游戏、全屏视频、演示模式）时暂停所有触发：
    /// 键盘热键临时注销（按键完整还给全屏程序），鼠标触发键既不拦截也不取词。
    /// 默认关闭——全屏浏览器（F11）看网页时也想要取词的人不少，需要的人自己开。
    /// </summary>
    public bool PauseInFullScreen { get; set; } = false;

    /// <summary>
    /// 全屏白名单：这些程序的窗口铺满屏幕时，快捷键照常可用。
    /// 存 exe 完整路径（忽略大小写）。按路径而不是按进程名，是为了避免同名程序蒙对；
    /// 代价是游戏换了安装位置就得重新添加一次。
    /// </summary>
    public List<string> FullScreenWhitelist { get; set; } = new();

    // ===== 接口 =====

    /// <summary>
    /// 服务商标识（见 <see cref="ProviderCatalog"/>）。空或未知视为自定义。
    /// 存这个而不是只存地址，是因为「切厂商」要连带换模型、Key 申请入口与参数习惯。
    ///
    /// 默认给试用通道：装完按热键就能出答案，不用先去注册、领 Key、填地址。
    /// 已有配置的升级用户不受影响（ProviderId 早已落盘）。
    /// </summary>
    public string ProviderId { get; set; } = "trial";

    /// <summary>
    /// 本机标识，试用通道拿它做单设备限流。首次运行生成，删掉配置就等于换了台机器。
    /// 不做硬件指纹：隐私上麻烦，而且真正的成本闸门是全局额度。
    /// </summary>
    public string DeviceId { get; set; } = "";

    /// <summary>
    /// 聊天补全端点（OpenAI 兼容）。切厂商时由界面写入，自定义时用户手填。
    /// 默认值随 <see cref="ProviderId"/> 走，否则新装会拿着试用的厂商名去打 DeepSeek 的地址。
    /// </summary>
    public string ApiEndpoint { get; set; } = ProviderCatalog.Find("trial").ChatEndpoint;

    /// <summary>
    /// 按厂商分别保存的 Key（键是 <see cref="ProviderCatalog"/> 里的 Id）。
    /// 分开存是因为切厂商很常见，每次都重粘 Key 太难受。
    /// </summary>
    public Dictionary<string, string> ApiKeys { get; set; } = new();

    /// <summary>
    /// 自定义厂商的 Key（自定义没有 Id 可挂）。
    /// 老版本的配置里这里存的是 DeepSeek 的 Key，Load 时会搬进 <see cref="ApiKeys"/>。
    /// </summary>
    public string ApiKey { get; set; } = "";

    /// <summary>文本模型（用于解释查询）。试用通道的 el-lite 是服务端别名，不代表具体模型。</summary>
    public string TextModel { get; set; } = "el-lite";

    // ===== 回答（用户可调） =====

    /// <summary>回答语言。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AnswerLanguage AnswerLanguage { get; set; } = AnswerLanguage.Chinese;

    /// <summary>回答详细度：简洁 / 标准 / 详细。接本地小模型时调成简洁最有用。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AnswerStyle AnswerStyle { get; set; } = AnswerStyle.Normal;

    /// <summary>
    /// 用户自定义的额外提示词，会追加到系统提示里（例如「优先给编程领域含义」）。
    /// 留空则只用内置提示词。
    /// </summary>
    public string CustomPrompt { get; set; } = "";

    // ===== 图片识别 =====

    /// <summary>截图识别方式（界面只提供微信 OCR / RapidOCR 两种）。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ImageRecognitionMode ImageRecognition { get; set; } = ImageRecognitionMode.WeChatOcr;

    // ===== 结果弹窗 =====

    /// <summary>结果弹窗宽度（DIP；用户拖动右下角把手后自动记忆）。</summary>
    public double PopupWidth { get; set; } = 460;

    /// <summary>结果弹窗高度（DIP）。</summary>
    public double PopupHeight { get; set; } = 330;

    /// <summary>
    /// 结果弹窗正文缩放（百分比，100 = 原大小）。110 = 新「标准」——
    /// 旧版默认 135 实际观感偏大，重做挡位后把原来那档「小」提成了标准。
    /// </summary>
    public int PopupZoom { get; set; } = 110;

    /// <summary>
    /// 点击弹窗外面任意位置时自动关闭。默认关：
    /// 划词时手一动就点空，答案跟着消失，比挡住视线更烦。要关就点右上角 ✕ 或再按一次热键。
    /// </summary>
    public bool ClickOutsideToClose { get; set; }

    /// <summary>
    /// 边生成边显示（流式）。关掉后等整段回答生成完再一次性显示，
    /// 适合不喜欢文字跳动、或想一次看完整段的人。
    /// </summary>
    public bool StreamOutput { get; set; } = true;

    /// <summary>查询页的 Markdown 风格：空字符串 = 内置默认（跟随界面深浅色），否则是主题 id。</summary>
    public string MarkdownTheme { get; set; } = "";

    // ===== 词典 =====

    /// <summary>
    /// 优先查本地词库（单词/短语命中就直接返回词条，不走模型）。
    /// 默认关：程序不自带词库，用不用、用哪一本由用户自己决定。
    /// </summary>
    public bool UseLocalDictionary { get; set; } = false;

    /// <summary>
    /// 用户选定的词库文件（SQLite，ECDICT 的 stardict.db 即可）。
    /// 空字符串 = 还没选，词典功能不可用。
    /// </summary>
    public string DictionaryPath { get; set; } = "";

    // ===== 启动 =====

    /// <summary>开机自启动。</summary>
    public bool AutoStart { get; set; } = false;

    /// <summary>启动后最小化到托盘（不弹主窗口）。</summary>
    public bool StartMinimized { get; set; } = false;

    // ===== 更新 =====

    /// <summary>
    /// 自动更新：启动时检查，查到就在后台下好并装上，下次打开就是新版，中间不打扰。
    /// 关掉后仍然检查，但改成弹窗问一句，装不装由用户自己定。
    /// 默认关：后台替换正在跑的程序，得用户自己点同意。
    /// </summary>
    public bool AutoUpdate { get; set; }

    /// <summary>
    /// 用户点过「忽略此次更新」的版本（形如 1.1.9）。
    /// 只压掉弹窗，不拦静默更新——忽略的是打扰，不是更新本身。
    /// </summary>
    public string IgnoredUpdateVersion { get; set; } = "";

    // ===== 外观 =====

    /// <summary>界面主题（跟随系统 / 浅色 / 深色）。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ThemeMode Theme { get; set; } = ThemeMode.System;

    /// <summary>主界面左侧标签栏宽度（DIP；拖动分割线后自动记忆）。</summary>
    public double NavWidth { get; set; } = 232;

    /// <summary>历史页左侧列表宽度（DIP；拖动中间分割线后自动记忆）。</summary>
    public double HistoryListWidth { get; set; } = 310;

    // ===== 派生 =====

    /// <summary>当前选中的厂商（找不到就是自定义）。</summary>
    [JsonIgnore]
    public ProviderPreset Provider => ProviderCatalog.Find(ProviderId);

    /// <summary>
    /// 各厂商惯用的环境变量名。老用户习惯 DEEPSEEK_API_KEY，继续沿用；
    /// 换成别家时，用别家的标准变量名比让用户再学一个统一名要顺手。
    /// </summary>
    private static readonly Dictionary<string, string> ProviderEnvVars = new(StringComparer.OrdinalIgnoreCase)
    {
        ["deepseek"] = "DEEPSEEK_API_KEY",
        ["openai"] = "OPENAI_API_KEY",
        ["anthropic"] = "ANTHROPIC_API_KEY",
        ["google"] = "GEMINI_API_KEY",
        ["xai"] = "XAI_API_KEY",
        ["mistral"] = "MISTRAL_API_KEY",
        ["groq"] = "GROQ_API_KEY",
        ["openrouter"] = "OPENROUTER_API_KEY",
        ["moonshot"] = "MOONSHOT_API_KEY",
        ["zhipu"] = "ZHIPUAI_API_KEY",
        ["dashscope"] = "DASHSCOPE_API_KEY",
        ["ark"] = "ARK_API_KEY",
        ["qianfan"] = "QIANFAN_API_KEY",
        ["minimax"] = "MINIMAX_API_KEY",
        ["hunyuan"] = "HUNYUAN_API_KEY",
        ["siliconflow"] = "SILICONFLOW_API_KEY",
    };

    /// <summary>取某家厂商的 Key（自定义走老字段 <see cref="ApiKey"/>）。</summary>
    public string KeyFor(string providerId)
    {
        if (string.IsNullOrEmpty(providerId) ||
            string.Equals(providerId, ProviderCatalog.CustomId, StringComparison.OrdinalIgnoreCase))
        {
            return ApiKey;
        }

        return ApiKeys.TryGetValue(providerId, out var key) ? key : "";
    }

    /// <summary>写入某家厂商的 Key。空字符串等于删除。</summary>
    public void SetKey(string providerId, string value)
    {
        if (string.IsNullOrEmpty(providerId) ||
            string.Equals(providerId, ProviderCatalog.CustomId, StringComparison.OrdinalIgnoreCase))
        {
            ApiKey = value;
            return;
        }

        if (string.IsNullOrWhiteSpace(value))
            ApiKeys.Remove(providerId);
        else
            ApiKeys[providerId] = value;
    }

    /// <summary>当前厂商对应的环境变量名（界面要告诉用户「Key 是从哪来的」）。</summary>
    [JsonIgnore]
    public string ProviderEnvVarName =>
        ProviderEnvVars.TryGetValue(ProviderId ?? "", out var name) ? name : "ENTRYLENS_API_KEY";

    /// <summary>实际生效的 Key：配置优先，其次该厂商的环境变量，最后是一个通用变量。</summary>
    [JsonIgnore]
    public string EffectiveApiKey
    {
        get
        {
            // 本地模型（Ollama）和试用通道都不认 Authorization，
            // 别去翻环境变量凑一个假 Key
            if (!Provider.NeedsKey)
                return "";

            var key = KeyFor(ProviderId);
            if (!string.IsNullOrWhiteSpace(key))
                return key;

            if (ProviderEnvVars.TryGetValue(ProviderId ?? "", out var name))
            {
                var fromProvider = Environment.GetEnvironmentVariable(name);
                if (!string.IsNullOrWhiteSpace(fromProvider))
                    return fromProvider;
            }

            return Environment.GetEnvironmentVariable("ENTRYLENS_API_KEY") ?? "";
        }
    }

    /// <summary>
    /// 当前配置能不能直接查。首跑引导靠它判断：没 Key 又选了云端厂商时，
    /// 不要在弹窗里甩一句「还没有填写 API Key」就结束，得把用户领到该去的地方。
    /// </summary>
    [JsonIgnore]
    public bool ReadyToQuery => !Provider.NeedsKey || !string.IsNullOrWhiteSpace(EffectiveApiKey);

    /// <summary>热键的可读描述。</summary>
    [JsonIgnore]
    public string HotKeyDescription => HotKeyService.Describe(HotKeyModifiers, (int)HotKeyVk);

    /// <summary>鼠标触发的可读描述。</summary>
    [JsonIgnore]
    public string MouseTriggerDescription
    {
        get
        {
            var parts = new List<string>();
            if ((MouseTriggerButtons & 1) != 0) parts.Add("中键");
            if ((MouseTriggerButtons & 2) != 0) parts.Add("侧键(后退)");
            if ((MouseTriggerButtons & 4) != 0) parts.Add("侧键(前进)");
            return parts.Count == 0 ? "未设置" : string.Join(" / ", parts);
        }
    }

    // ===== 持久化 =====

    public static AppSettings Load()
    {
        AppSettings? loaded = null;
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                loaded = JsonSerializer.Deserialize<AppSettings>(json);
            }
        }
        catch
        {
            // 读取失败用默认
        }

        if (loaded is null)
            return new AppSettings();

        if (loaded.NormalizeForRead())
            loaded.Save();

        return loaded;
    }

    /// <summary>
    /// 把反序列化出来的配置修正到当前版本：已移除的识别方式、越界的尺寸、老的单 Key，
    /// 以及 v3 的「按地址反查厂商」。刻意不碰文件、不读环境变量，单测可以直接调它。
    /// </summary>
    /// <returns>是否发生了改动——调用方据此决定要不要写回配置。</returns>
    internal bool NormalizeForRead()
    {
        var changed = false;

        // 已移除的三种识别方式（系统 OCR / 视觉模型 / 本地优先→视觉模型）统一迁到微信 OCR。
        // 不再按版本号判断：手改过的 config.json 也能被纠正回来。
        if (ImageRecognition is ImageRecognitionMode.SystemOcr
            or ImageRecognitionMode.VisionModel
            or ImageRecognitionMode.SystemOcrThenVision)
        {
            Serilog.Log.Information("识别方式 {Mode} 已移除，自动改为微信 OCR", ImageRecognition);
            ImageRecognition = ImageRecognitionMode.WeChatOcr;
            changed = true;
        }

        // 缩放值越界（手改配置）时回落到默认
        if (PopupZoom is < 80 or > 200)
        {
            PopupZoom = 110;
            changed = true;
        }

        // 旧版默认 135 在新挡位里偏大：只搬「从没动过」的那批（正好等于旧默认值），
        // 用户明确选过的大字号（160 等）原样保留。
        if (PopupZoom == 135)
        {
            PopupZoom = 110;
            changed = true;
        }

        CustomPrompt ??= "";
        MarkdownTheme ??= "";
        IgnoredUpdateVersion ??= "";
        FullScreenWhitelist ??= new();

        // 试用通道要按设备限流，老配置里没有这个字段，补一个
        if (string.IsNullOrEmpty(DeviceId))
        {
            DeviceId = Guid.NewGuid().ToString("N");
            changed = true;
        }

        // v3：接口从「一个地址」变成「厂商 + 模型」。老配置只有地址，靠地址反查认领厂商，
        // 认不出来就落到自定义——不能默认成 deepseek，否则别家的地址会被悄悄改掉。
        if (ConfigVersion is null || ConfigVersion < 3)
        {
            var matched = ProviderCatalog.MatchByEndpoint(ApiEndpoint);
            ProviderId = matched?.Id ?? ProviderCatalog.CustomId;

            // deepseek-v4-flash 已退役（旧名仍被接受但按新模型计费），换成现名
            if (string.Equals(TextModel, "deepseek-v4-flash", StringComparison.OrdinalIgnoreCase))
                TextModel = "deepseek-flash";

            changed = true;
        }

        ProviderId ??= "";
        ApiKeys ??= new Dictionary<string, string>();

        // 老配置只有一个 ApiKey，认领完厂商后搬进字典；自定义继续用 ApiKey 字段
        if (ApiKeys.Count == 0 &&
            !string.IsNullOrWhiteSpace(ApiKey) &&
            !string.Equals(ProviderId, ProviderCatalog.CustomId, StringComparison.OrdinalIgnoreCase))
        {
            ApiKeys[ProviderId] = ApiKey;
            ApiKey = "";
            changed = true;
        }

        // 标签栏宽度越界（手改配置 / 之前是别的显示器）时回落到默认
        if (NavWidth is < 180 or > 420)
        {
            NavWidth = 232;
            changed = true;
        }

        // 历史列表宽度同上；上限比默认宽得多，但还是要挡住明显不合理的值
        if (HistoryListWidth is < 120 or > 640)
        {
            HistoryListWidth = 310;
            changed = true;
        }

        if (ConfigVersion is null || ConfigVersion < CurrentConfigVersion)
        {
            ConfigVersion = CurrentConfigVersion;
            changed = true;
        }

        return changed;
    }

    public void Save()
    {
        try
        {
            // 写盘前补齐版本号，避免新生成的配置被下次启动误判成「老配置」
            ConfigVersion ??= CurrentConfigVersion;

            var json = JsonSerializer.Serialize(
                this, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Converters = { new JsonStringEnumConverter() },
                });
            File.WriteAllText(ConfigPath, json);
        }
        catch
        {
            // 保存失败忽略，不影响功能
        }
    }
}

