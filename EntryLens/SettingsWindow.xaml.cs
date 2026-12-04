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

        // Key 直接回填到密码框：用户能看到已配置，也能直接改成新的
        var effectiveKey = _settings.EffectiveApiKey;
        if (!string.IsNullOrWhiteSpace(effectiveKey))
        {
            ApiKeyBox.Password = effectiveKey;
        }

        ApiKeyHint.Text = string.IsNullOrWhiteSpace(effectiveKey)
            ? "还没有填写 Key，填写后才能使用 AI 查询。"
            : "已填写 Key。需要更换时直接输入新的即可。";

        TextModelBox.Text = _settings.TextModel;
        MaxTokensBox.Text = _settings.MaxTokens.ToString();

        // 界面只保留两个引擎：微信 OCR（0）/ RapidOCR（1）
        RecognizeModeBox.SelectedIndex =
            _settings.ImageRecognition == ImageRecognitionMode.RapidOcr ? 1 : 0;

        LanguageBox.SelectedIndex =
            _settings.AnswerLanguage == AnswerLanguage.English ? 1 : 0;
        CustomPromptBox.Text = _settings.CustomPrompt ?? string.Empty;

        // 弹窗文字大小：小 110 / 标准 135 / 大 160
        ZoomBox.SelectedIndex = _settings.PopupZoom switch
        {
            <= 120 => 0,
            >= 150 => 2,
            _ => 1,
        };

        AutoStartCheck.IsChecked = _autoStart.IsEnabled();
        StartMinimizedCheck.IsChecked = _settings.StartMinimized;

        OcrEngineText.Text = _ocr.DescribeAll();

        var version = typeof(SettingsWindow).Assembly.GetName().Version;
        AboutText.Text = $"EntryLens {version?.ToString(3) ?? "0.9"}\n作者：ZNmer";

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

        var mode = RecognizeModeBox.SelectedIndex == 1
            ? ImageRecognitionMode.RapidOcr
            : ImageRecognitionMode.WeChatOcr;

        var engineId = mode == ImageRecognitionMode.RapidOcr ? "rapid" : "wechat";
        var engine = _ocr.Find(engineId);

        if (engine is { IsAvailable: false })
        {
            var fallback = _ocr.PickAvailable(exceptId: engineId);
            ShowHint(
                fallback is null
                    ? $"{engine.DisplayName} 组件缺失，截图识别会失败。建议重新下载一次完整安装包。"
                    : $"{engine.DisplayName} 组件缺失，截图时会自动改用 {fallback.DisplayName}。",
                critical: fallback is null);
            return;
        }

        TestResultText.Visibility = Visibility.Collapsed;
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
        _settings.MaxTokens = maxTokens;

        // 弹窗文字大小：小 110 / 标准 135 / 大 160
        _settings.PopupZoom = ZoomBox.SelectedIndex switch { 0 => 110, 2 => 160, _ => 135 };

        _settings.AnswerLanguage = LanguageBox.SelectedIndex == 1
            ? AnswerLanguage.English
            : AnswerLanguage.Chinese;
        _settings.CustomPrompt = CustomPromptBox.Text.Trim();

        _settings.ImageRecognition = RecognizeModeBox.SelectedIndex == 1
            ? ImageRecognitionMode.RapidOcr
            : ImageRecognitionMode.WeChatOcr;

        _settings.AutoStart = AutoStartCheck.IsChecked == true;
        _settings.StartMinimized = StartMinimizedCheck.IsChecked == true;

        _settings.Save();

        // 自启动写注册表
        _autoStart.Apply(_settings.AutoStart);

        // 换 Key/模型/提示词后缓存必须失效，否则会命中旧答案
        if (_cache is MemoryCache mc)
            mc.Compact(1.0);

        Log.Information(
            "设置已保存：端点={Endpoint} 文本模型={Text} 识别方式={Mode} 语言={Lang} 自定义提示词={HasPrompt} 弹窗缩放={Zoom} 自启动={Auto}",
            _settings.ApiEndpoint, _settings.TextModel, _settings.ImageRecognition,
            _settings.AnswerLanguage, !string.IsNullOrEmpty(_settings.CustomPrompt),
            _settings.PopupZoom, _settings.AutoStart);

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

