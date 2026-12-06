using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.Caching.Memory;
using Serilog;
using EntryLens.Services;
using EntryLens.Services.Ocr;

namespace EntryLens.Views;

/// <summary>
/// 模型：接口地址、API Key、文本模型、回答长度、连通性测试、回答语言、额外提示词、截图识别引擎。
///
/// 保存策略：文本框在失焦时提交并校验 —— 边打边存会把「输了一半的地址」写进配置，
/// 但也没有「保存」按钮（和 Win11 设置一致）。
/// </summary>
public partial class ModelPage : UserControl
{
    private readonly AppSettings _settings;
    private readonly DeepSeekQueryService _ai;
    private readonly OcrEngineRegistry _ocr;
    private readonly IMemoryCache _cache;

    private bool _loading;

    public event Action? SettingsChanged;

    public ModelPage(AppSettings settings, DeepSeekQueryService ai, OcrEngineRegistry ocr, IMemoryCache cache)
    {
        _settings = settings;
        _ai = ai;
        _ocr = ocr;
        _cache = cache;

        InitializeComponent();
        Load();
        RefreshWelcome();
    }

    /// <summary>
    /// 没 Key 就把引导卡摆出来，有 Key 就收起来。
    ///
    /// 为什么不做「首次启动才显示一次」的标记：没 Key 的软件根本用不了，
    /// 每次启动都提示不算打扰；而有 Key 的人永远看不到它，不需要额外状态。
    /// </summary>
    private void RefreshWelcome()
        => WelcomeBanner.Visibility = string.IsNullOrWhiteSpace(_settings.EffectiveApiKey)
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void OpenKeyPortal_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "https://platform.deepseek.com/api_keys",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "打开 Key 申请页失败");
            SetTestResult("没能打开浏览器，请手动访问 platform.deepseek.com。", State.Warning);
        }
    }

    private void Load()
    {
        _loading = true;

        EndpointBox.Text = _settings.ApiEndpoint;

        var effectiveKey = _settings.EffectiveApiKey;
        if (!string.IsNullOrWhiteSpace(effectiveKey))
            ApiKeyBox.Password = effectiveKey;

        KeyHint.Text = string.IsNullOrWhiteSpace(_settings.ApiKey)
            ? (string.IsNullOrWhiteSpace(effectiveKey)
                ? "还没有 Key。填写后才能查询；也可以改用环境变量 DEEPSEEK_API_KEY。"
                : "当前用的是环境变量 DEEPSEEK_API_KEY。")
            : "Key 保存在程序目录的 config.json（明文），请勿外传这个文件夹。";

        TextModelBox.Text = _settings.TextModel;
        MaxTokensBox.Text = _settings.MaxTokens.ToString();

        LanguageBox.SelectedIndex = _settings.AnswerLanguage == AnswerLanguage.English ? 1 : 0;
        CustomPromptBox.Text = _settings.CustomPrompt ?? string.Empty;

        LoadOcrEngines();

        _loading = false;
    }

    // ===== 截图识别引擎 =====

    private void LoadOcrEngines()
    {
        _loading = true;
        OcrBox.Items.Clear();

        var currentId = _settings.ImageRecognition == ImageRecognitionMode.RapidOcr ? "rapid" : "wechat";

        var index = 0;
        foreach (var engine in _ocr.All)
        {
            OcrBox.Items.Add(new ComboBoxItem { Content = engine.DisplayName, Tag = engine.Id });
            if (string.Equals(engine.Id, currentId, StringComparison.OrdinalIgnoreCase))
                index = OcrBox.Items.Count - 1;
        }

        OcrBox.SelectedIndex = index;
        _loading = false;

        UpdateOcrHint();
    }

    private void Ocr_Changed(object sender, SelectionChangedEventArgs e)
    {
        UpdateOcrHint();

        if (_loading)
            return;

        var id = SelectedOcrId();
        var mode = id == "rapid" ? ImageRecognitionMode.RapidOcr : ImageRecognitionMode.WeChatOcr;
        if (mode == _settings.ImageRecognition)
            return;

        _settings.ImageRecognition = mode;
        _settings.Save();

        Log.Information("截图识别引擎已改为 {Engine}", id);
        SettingsChanged?.Invoke();
    }

    private string SelectedOcrId()
        => (OcrBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "wechat";

    /// <summary>灰体说明只承担「前提/例外」：正常时一句话交代选哪个，缺组件时说明会自动换引擎。</summary>
    private void UpdateOcrHint()
    {
        var engine = _ocr.Find(SelectedOcrId());

        if (engine is { IsAvailable: false })
        {
            OcrHint.Text = "这个引擎的组件不在程序目录里，截图识别会自动换用另一个。";
            SetThemeForeground(OcrHint, "SystemFillColorCautionBrush", Color.FromRgb(0x9D, 0x5D, 0x00));
            return;
        }

        OcrHint.Text = "微信 OCR 对中文更准；RapidOCR 是备选。";
        SetThemeForeground(OcrHint, "TextFillColorSecondaryBrush", Color.FromRgb(0x60, 0x60, 0x60));
    }

    // ===== 提交 =====

    private void Endpoint_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        var value = EndpointBox.Text.Trim();
        if (value == _settings.ApiEndpoint)
            return;

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            SetTestResult("地址格式不对，需要 http:// 或 https:// 开头。", State.Warning);
            EndpointBox.Text = _settings.ApiEndpoint;
            return;
        }

        _settings.ApiEndpoint = value;
        Commit("接口地址已更新");
    }

    private void ApiKey_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        var value = ApiKeyBox.Password;
        if (value == _settings.ApiKey)
            return;

        _settings.ApiKey = value;
        Commit(string.IsNullOrWhiteSpace(value) ? "Key 已清空" : "Key 已更新");
    }

    private void Model_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        var value = TextModelBox.Text.Trim();
        if (value == _settings.TextModel)
            return;

        if (string.IsNullOrWhiteSpace(value))
        {
            SetTestResult("模型名不能为空。", State.Warning);
            TextModelBox.Text = _settings.TextModel;
            return;
        }

        _settings.TextModel = value;
        Commit("模型已切换");
    }

    private void MaxTokens_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        if (!int.TryParse(MaxTokensBox.Text.Trim(), out var value) || value is < 50 or > 8000)
        {
            SetTestResult("回答长度需要 50 到 8000 之间的整数。", State.Warning);
            MaxTokensBox.Text = _settings.MaxTokens.ToString();
            return;
        }

        if (value == _settings.MaxTokens)
            return;

        _settings.MaxTokens = value;
        Commit("回答长度已更新");
    }

    private void CustomPrompt_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        var value = CustomPromptBox.Text.Trim();
        if (value == (_settings.CustomPrompt ?? ""))
            return;

        _settings.CustomPrompt = value;
        Commit(string.IsNullOrEmpty(value) ? "已清除额外提示词" : "提示词已更新");
    }

    private void Language_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
            return;

        var value = LanguageBox.SelectedIndex == 1 ? AnswerLanguage.English : AnswerLanguage.Chinese;
        if (value == _settings.AnswerLanguage)
            return;

        _settings.AnswerLanguage = value;
        Commit("回答语言已切换");
    }

    /// <summary>写盘 + 清缓存（换 Key/模型/提示词后必须清，否则会命中旧答案）+ 通知外壳。</summary>
    private void Commit(string message)
    {
        _settings.Save();

        if (_cache is MemoryCache mc)
            mc.Compact(1.0);

        Log.Information("模型页设置已保存：端点={Endpoint} 模型={Model} 语言={Lang} 提示词={HasPrompt}",
            _settings.ApiEndpoint, _settings.TextModel, _settings.AnswerLanguage,
            !string.IsNullOrEmpty(_settings.CustomPrompt));

        SetTestResult(message, State.Normal);
        RefreshWelcome();
        SettingsChanged?.Invoke();
    }

    // ===== 测试连通 =====

    private async void TestBtn_Click(object sender, RoutedEventArgs e)
    {
        TestBtn.IsEnabled = false;
        SetTestResult("正在连接…", State.Normal);

        try
        {
            var (ok, message) = await _ai.TestConnectionAsync(
                EndpointBox.Text.Trim(), ApiKeyBox.Password);

            SetTestResult(message, ok ? State.Success : State.Error);
        }
        finally
        {
            TestBtn.IsEnabled = true;
        }
    }

    private enum State
    {
        Normal,
        Success,
        Warning,
        Error,
    }

    private void SetTestResult(string message, State state)
    {
        TestResultText.Text = message;
        TestResultText.Visibility = Visibility.Visible;

        var (key, fallback) = state switch
        {
            State.Success => ("SystemFillColorSuccessBrush", Color.FromRgb(0x0F, 0x7B, 0x0F)),
            State.Warning => ("SystemFillColorCautionBrush", Color.FromRgb(0x9D, 0x5D, 0x00)),
            State.Error => ("SystemFillColorCriticalBrush", Color.FromRgb(0xC4, 0x2B, 0x1C)),
            _ => ("TextFillColorSecondaryBrush", Color.FromRgb(0x60, 0x60, 0x60)),
        };

        SetThemeForeground(TestResultText, key, fallback);
    }

    /// <summary>
    /// 用资源引用而不是一次性赋值：赋值会把这支画笔钉死在当前主题上，
    /// 之后切到深色主题仍是浅色文字（设置页里那些「黑字埋进深色背景」就是这么来的）。
    /// </summary>
    private static void SetThemeForeground(FrameworkElement target, string key, Color fallback)
    {
        if (Application.Current.TryFindResource(key) is Brush)
            target.SetResourceReference(TextBlock.ForegroundProperty, key);
        else
            target.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(fallback));
    }
}
