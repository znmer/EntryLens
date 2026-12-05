using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.Caching.Memory;
using Serilog;
using EntryLens.Services;

namespace EntryLens.Views;

/// <summary>
/// 模型：接口地址、API Key、文本模型、回答长度、连通性测试、回答语言、额外提示词。
///
/// 保存策略：文本框在失焦时提交并校验 —— 边打边存会把「输了一半的地址」写进配置，
/// 但也没有「保存」按钮（和 Win11 设置一致）。
/// </summary>
public partial class ModelPage : UserControl
{
    private readonly AppSettings _settings;
    private readonly DeepSeekQueryService _ai;
    private readonly IMemoryCache _cache;

    private bool _loading;

    public event Action? SettingsChanged;

    public ModelPage(AppSettings settings, DeepSeekQueryService ai, IMemoryCache cache)
    {
        _settings = settings;
        _ai = ai;
        _cache = cache;

        InitializeComponent();
        Load();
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

        _loading = false;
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
        TestResultText.Foreground = state switch
        {
            State.Success => ThemeBrush("SystemFillColorSuccessBrush", Color.FromRgb(0x0F, 0x7B, 0x0F)),
            State.Warning => ThemeBrush("SystemFillColorCautionBrush", Color.FromRgb(0x9D, 0x5D, 0x00)),
            State.Error => ThemeBrush("SystemFillColorCriticalBrush", Color.FromRgb(0xC4, 0x2B, 0x1C)),
            _ => ThemeBrush("TextFillColorSecondaryBrush", Color.FromRgb(0x60, 0x60, 0x60)),
        };
    }

    /// <summary>主题资源键在个别 WPF-UI 版本里可能缺失，用固定色兜底，避免页面直接崩。</summary>
    private Brush ThemeBrush(string key, Color fallback)
        => TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
}
