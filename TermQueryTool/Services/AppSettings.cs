using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TermQueryTool.Services;

/// <summary>截图后用什么识别文字。</summary>
public enum ImageRecognitionMode
{
    /// <summary>系统内建 OCR（Windows.Media.Ocr）——免依赖、离线，但对中文小字和符号一般。</summary>
    SystemOcr = 0,

    /// <summary>视觉大模型（把图片直接发给模型）——能对付表格、公式、竖排、艺术字，但联网且计费。</summary>
    VisionModel = 1,

    /// <summary>
    /// 本地引擎优先，识别不到或失败时自动交给视觉模型。
    /// 本地引擎按质量顺序挑：微信 OCR → RapidOCR → 系统 OCR。
    /// （名字沿用旧版，配置值不变，避免老 config.json 反序列化失败）
    /// </summary>
    SystemOcrThenVision = 2,

    /// <summary>微信 OCR——和微信「截图识字」同一套引擎，中文/中英混排质量最好，完全离线。</summary>
    WeChatOcr = 3,

    /// <summary>RapidOCR——PaddleOCR 的 ONNX 版，开源可分发，质量接近微信。</summary>
    RapidOcr = 4,
}

/// <summary>
/// 应用配置。存到 exe 同目录 config.json（便携）。
/// </summary>
public sealed class AppSettings
{
    private static readonly string ConfigPath =
        Path.Combine(AppContext.BaseDirectory, "config.json");

    /// <summary>
    /// 配置结构版本。用于「老配置升级到新默认」这类一次性迁移。
    /// 老版本 config.json 里没有这个字段（反序列化后为 null），据此判断需要迁移。
    /// </summary>
    public const int CurrentConfigVersion = 1;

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

    // ===== 接口 =====

    /// <summary>聊天补全端点（OpenAI 兼容）。</summary>
    public string ApiEndpoint { get; set; } = "https://api.deepseek.com/chat/completions";

    /// <summary>
    /// API Key。留空则回退到环境变量 DEEPSEEK_API_KEY。
    /// 注意：以明文存在 config.json 里，仅作便携用途。
    /// </summary>
    public string ApiKey { get; set; } = "";

    /// <summary>文本模型（用于解释查询）。</summary>
    public string TextModel { get; set; } = "deepseek-v4-flash";

    /// <summary>视觉模型（用于截图识别）。</summary>
    public string VisionModel { get; set; } = "deepseek-v4-flash-vision-exp";

    /// <summary>单次回答的最大 token 数。</summary>
    public int MaxTokens { get; set; } = 400;

    // ===== 图片识别 =====

    /// <summary>截图识别方式。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ImageRecognitionMode ImageRecognition { get; set; } = ImageRecognitionMode.WeChatOcr;

    // ===== 结果弹窗 =====

    /// <summary>结果弹窗宽度（DIP；用户拖动右下角把手后自动记忆）。</summary>
    public double PopupWidth { get; set; } = 460;

    /// <summary>结果弹窗高度（DIP）。</summary>
    public double PopupHeight { get; set; } = 330;

    // ===== 启动 =====

    /// <summary>开机自启动。</summary>
    public bool AutoStart { get; set; } = false;

    /// <summary>启动后最小化到托盘（不弹主窗口）。</summary>
    public bool StartMinimized { get; set; } = false;

    // ===== 派生 =====

    /// <summary>实际生效的 Key：配置优先，其次环境变量。</summary>
    [JsonIgnore]
    public string EffectiveApiKey =>
        string.IsNullOrWhiteSpace(ApiKey)
            ? Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY") ?? ""
            : ApiKey;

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

        // ===== 一次性迁移：老配置默认是「系统 OCR」，新版本默认改成「微信 OCR」 =====
        // 只在配置里没有版本号（升级前的老文件）时执行一次，之后以用户的显式选择为准。
        if (loaded.ConfigVersion is null)
        {
            if (loaded.ImageRecognition == ImageRecognitionMode.SystemOcr
                && Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wco_data")))
            {
                loaded.ImageRecognition = ImageRecognitionMode.WeChatOcr;
                Serilog.Log.Information("检测到旧版配置：图片识别方式由「系统 OCR」迁移为「微信 OCR」（可在设置中改回）");
            }

            loaded.ConfigVersion = CurrentConfigVersion;
            loaded.Save();
        }

        return loaded;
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
