using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.Caching.Memory;
using Serilog;
using EntryLens.Services;
using EntryLens.Services.Ocr;
using Wpf.Ui.Controls;

namespace EntryLens;

/// <summary>
/// 设置页：接口地址 / Key / 模型 / 图片识别方式 / 开机自启动。
/// 所有改动写进 config.json（exe 同目录），保存后立即生效。
/// </summary>
public partial class SettingsWindow : FluentWindow
{
    private readonly AppSettings _settings;
    private readonly DeepSeekQueryService _ai;
    private readonly OcrEngineRegistry _ocr;
    private readonly AutoStartService _autoStart;
    private readonly DiagnosticsService _diagnostics;
    private readonly IMemoryCache _cache;

    private bool _loaded;

    public SettingsWindow(
        AppSettings settings,
        DeepSeekQueryService ai,
        OcrEngineRegistry ocr,
        AutoStartService autoStart,
        DiagnosticsService diagnostics,
        IMemoryCache cache)
    {
        _settings = settings;
        _ai = ai;
        _ocr = ocr;
        _autoStart = autoStart;
        _diagnostics = diagnostics;
        _cache = cache;

        InitializeComponent();
        LoadCurrent();
    }

    private void LoadCurrent()
    {
        EndpointBox.Text = _settings.ApiEndpoint;

        // Key 不直接回填明文：有就用密码框显示等长的点，让用户知道已配置
        var effectiveKey = _settings.EffectiveApiKey;
        if (!string.IsNullOrWhiteSpace(effectiveKey))
        {
            ApiKeyBox.Password = effectiveKey;
        }

        ApiKeyHint.Text = string.IsNullOrWhiteSpace(_settings.ApiKey)
            ? (string.IsNullOrWhiteSpace(effectiveKey)
                ? "当前没有可用的 Key。留空会尝试读取环境变量 DEEPSEEK_API_KEY。"
                : "当前使用的是环境变量 DEEPSEEK_API_KEY。要换成别的 Key 就直接在这里填。")
            : "当前 Key 保存在 config.json（明文）。换成别的 Key 直接覆盖即可。";

        TextModelBox.Text = _settings.TextModel;
        VisionModelBox.Text = _settings.VisionModel;
        MaxTokensBox.Text = _settings.MaxTokens.ToString();

        RecognizeModeBox.SelectedIndex = (int)_settings.ImageRecognition;

        AutoStartCheck.IsChecked = _autoStart.IsEnabled();
        StartMinimizedCheck.IsChecked = _settings.StartMinimized;

        OcrEngineText.Text = _ocr.DescribeAll();

        PathsText.Text =
            $"配置：{System.IO.Path.Combine(AppContext.BaseDirectory, "config.json")}\n" +
            $"日志：{LogService.Directory}\n" +
            $"词库：{DictionaryBootstrapper.DefaultDirectory}";

        _loaded = true;
    }

    /// <summary>
    /// 取主题画笔；资源键在个别 WPF-UI 版本里可能缺失，用固定色兜底，避免设置页直接崩。
    /// </summary>
    private System.Windows.Media.Brush ThemeBrush(string key, System.Windows.Media.Color fallback)
        => TryFindResource(key) as System.Windows.Media.Brush
           ?? new System.Windows.Media.SolidColorBrush(fallback);

    private static readonly System.Windows.Media.Color ColorSecondary = System.Windows.Media.Color.FromRgb(0x60, 0x60, 0x60);
    private static readonly System.Windows.Media.Color ColorCritical = System.Windows.Media.Color.FromRgb(0xC4, 0x2B, 0x1C);
    private static readonly System.Windows.Media.Color ColorSuccess = System.Windows.Media.Color.FromRgb(0x0F, 0x7B, 0x0F);

    private void RecognizeMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded)
            return;

        var mode = (ImageRecognitionMode)Math.Max(0, RecognizeModeBox.SelectedIndex);
        var hasKey = !string.IsNullOrWhiteSpace(ApiKeyBox.Password)
                     || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY"));

        // 1) 选了某个本地引擎但它运行时条件不满足（缺目录/模型/语言包）→ 提前说清楚
        var engineId = mode switch
        {
            ImageRecognitionMode.WeChatOcr => "wechat",
            ImageRecognitionMode.RapidOcr => "rapid",
            ImageRecognitionMode.SystemOcr => "system",
            _ => null,
        };

        if (engineId is not null && _ocr.Find(engineId) is { } engine && !engine.IsAvailable)
        {
            ShowHint($"{engine.StatusText}。当前选它会导致截图识别回退到系统 OCR 或直接失败，建议先修好环境或换一个引擎。",
                critical: true);
            return;
        }

        // 2) 纯视觉模型没有 Key 必然失败；「本地优先 + 视觉兜底」只在本地识别失败时才用 Key，语气放软
        if (mode == ImageRecognitionMode.VisionModel && !hasKey)
        {
            ShowHint("这个模式完全依赖视觉模型，请先填 API Key，否则截图识别一定失败。", critical: true);
        }
        else if (mode == ImageRecognitionMode.SystemOcrThenVision && !hasKey)
        {
            ShowHint("本地引擎识别不到文字时会转视觉模型，没填 Key 就只剩本地这条路径。", critical: false);
        }
        else
        {
            TestResultText.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>在测试结果那一行显示提示（避免各处重复拼画笔）。</summary>
    private void ShowHint(string message, bool critical)
    {
        TestResultText.Visibility = Visibility.Visible;
        TestResultText.Foreground = critical
            ? ThemeBrush("SystemFillColorCriticalBrush", ColorCritical)
            : ThemeBrush("SystemFillColorCautionBrush", ColorSecondary);
        TestResultText.Text = message;
    }

    private async void TestBtn_Click(object sender, RoutedEventArgs e)
    {
        TestResultText.Visibility = Visibility.Visible;
        TestResultText.Foreground = ThemeBrush("TextFillColorSecondaryBrush", ColorSecondary);
        TestResultText.Text = "正在测试…";

        var (ok, message) = await _ai.TestConnectionAsync(EndpointBox.Text.Trim(), ApiKeyBox.Password);

        TestResultText.Foreground = ok
            ? ThemeBrush("SystemFillColorSuccessBrush", ColorSuccess)
            : ThemeBrush("SystemFillColorCriticalBrush", ColorCritical);
        TestResultText.Text = message;
    }

    private void OpenConfigBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = AppContext.BaseDirectory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "打开配置文件夹失败");
        }
    }

    private void ExportDiagnosticsBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = _diagnostics.Export();
            ShowHint($"诊断日志已导出到桌面：{System.IO.Path.GetFileName(path)}", critical: false);
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
                {
                    UseShellExecute = true,
                });
            }
            catch
            {
                // 打不开资源管理器就算了
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "导出诊断日志失败");
            ShowError($"导出诊断日志失败：{ex.Message}");
        }
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void SaveBtn_Click(object sender, RoutedEventArgs e)
    {
        // ===== 校验 =====
        var endpoint = EndpointBox.Text.Trim();
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            ShowError("接口地址格式不正确，需要 http:// 或 https:// 开头的完整地址。");
            return;
        }

        var textModel = TextModelBox.Text.Trim();
        var visionModel = VisionModelBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(textModel))
        {
            ShowError("文本模型不能为空。");
            return;
        }

        if (!int.TryParse(MaxTokensBox.Text.Trim(), out var maxTokens) || maxTokens < 50 || maxTokens > 8000)
        {
            ShowError("最大长度需要是 50 到 8000 之间的整数。");
            return;
        }

        // ===== 写入并持久化 =====
        _settings.ApiEndpoint = endpoint;
        _settings.ApiKey = ApiKeyBox.Password;
        _settings.TextModel = textModel;
        _settings.VisionModel = string.IsNullOrWhiteSpace(visionModel)
            ? "deepseek-v4-flash-vision-exp"
            : visionModel;
        _settings.MaxTokens = maxTokens;
        _settings.ImageRecognition = (ImageRecognitionMode)Math.Max(0, RecognizeModeBox.SelectedIndex);
        _settings.AutoStart = AutoStartCheck.IsChecked == true;
        _settings.StartMinimized = StartMinimizedCheck.IsChecked == true;

        _settings.Save();

        // 自启动写注册表
        _autoStart.Apply(_settings.AutoStart);

        // 换 Key/模型后缓存必须失效，否则会命中旧模型的答案
        if (_cache is MemoryCache mc)
            mc.Compact(1.0);

        Log.Information("设置已保存：端点={Endpoint} 文本模型={Text} 视觉模型={Vision} 识别方式={Mode} 自启动={Auto}",
            _settings.ApiEndpoint, _settings.TextModel, _settings.VisionModel,
            _settings.ImageRecognition, _settings.AutoStart);

        DialogResult = true;
        Close();
    }

    private void ShowError(string message)
    {
        TestResultText.Visibility = Visibility.Visible;
        TestResultText.Foreground = ThemeBrush("SystemFillColorCriticalBrush", ColorCritical);
        TestResultText.Text = message;
    }
}

