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
/// 模型：服务商、模型、Key、连通性测试、回答语言与长度、额外提示词、截图识别引擎。
///
/// 界面上只让用户选「服务商 + 模型」，接口地址按厂商自动填，藏在「接口地址」按钮后面——
/// 多数人不需要知道地址，改中转或自建网关的人才需要。
///
/// 保存策略：下拉即存；可编辑的模型框与 Key 在失焦时提交并校验 ——
/// 边打边存会把「输了一半的地址」写进配置，但也没有「保存」按钮（和 Win11 设置一致）。
/// </summary>
public partial class ModelPage : UserControl
{
    /// <summary>国内厂商排在前面：这个软件的用户大多在国内。</summary>
    private static readonly HashSet<string> DomesticIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "deepseek", "moonshot", "zhipu", "dashscope", "ark", "minimax", "hunyuan", "qianfan", "siliconflow",
    };

    private readonly AppSettings _settings;
    private readonly ChatQueryService _ai;
    private readonly OcrEngineRegistry _ocr;
    private readonly IMemoryCache _cache;

    private bool _loading;

    public event Action? SettingsChanged;

    public ModelPage(AppSettings settings, ChatQueryService ai, OcrEngineRegistry ocr, IMemoryCache cache)
    {
        _settings = settings;
        _ai = ai;
        _ocr = ocr;
        _cache = cache;

        InitializeComponent();

        LoadProviders();
        BuildFreeTierLinks();
        LoadInterface();
        LoadAnswer();
        LoadOcrEngines();
        RefreshWelcome();
    }

    // ===== 服务商与模型 =====

    private void LoadProviders()
    {
        // 试用通道排最前：它是「什么都不想配」的人唯一的入口，藏在中段等于没有
        var providers = ProviderCatalog.All
            .OrderBy(p => p.IsDemo ? 0 : DomesticIds.Contains(p.Id) ? 1 : 2)
            .Append(ProviderCatalog.Custom)
            .ToList();

        ProviderBox.ItemsSource = providers;
    }

    /// <summary>把当前配置铺回「接口」卡片。</summary>
    private void LoadInterface()
    {
        _loading = true;

        var provider = _settings.Provider;
        ProviderBox.SelectedItem = (ProviderBox.ItemsSource as IEnumerable<ProviderPreset>)?
            .FirstOrDefault(p => p.Id == provider.Id) ?? ProviderCatalog.Custom;

        EndpointBox.Text = _settings.ApiEndpoint;

        ApiKeyBox.Password = _settings.KeyFor(provider.Id);
        KeyHintMark.Hint = BuildKeyHint(provider);

        // 本机模型与试用通道都不要 Key：整块（标题 + 输入框 + 分隔线）一起收起来，
        // 留一个空行只会让人以为「还差一步没填」。
        KeySection.Visibility = provider.NeedsKey ? Visibility.Visible : Visibility.Collapsed;

        // 试用通道的地址是我们自己的中转，给用户看只会多出一堆「这是什么」的疑问
        var advancedVisibility = provider.IsDemo ? Visibility.Collapsed : Visibility.Visible;
        AdvancedSection.Visibility = advancedVisibility;
        AdvancedDivider.Visibility = advancedVisibility;

        // 试用通道只有一个内置模型，没有列表可刷；也别让人把模型名改坏（改了就 400）
        RefreshModelsBtn.Visibility = provider.IsDemo ? Visibility.Collapsed : Visibility.Visible;
        ModelBox.IsEnabled = !provider.IsDemo;

        // 「申请入口」只在有申请页地址时给：自定义那家没有官网可去
        KeyPortalLink.Visibility = string.IsNullOrWhiteSpace(provider.KeyUrl)
            ? Visibility.Collapsed
            : Visibility.Visible;

        LoadModels(provider);

        RefreshModelsBtn.IsEnabled = ProviderCatalog.ModelsEndpointFor(_settings.ApiEndpoint) is not null;

        _loading = false;
    }

    private string BuildKeyHint(ProviderPreset provider)
    {
        if (provider.IsLocal)
            return "跑在本机，不需要 Key。确认 Ollama 已启动（ollama serve），模型名用 ollama list 里那一列。";

        if (provider.IsDemo)
            return "内置通道，不用填 Key，选中就能用。";

        var stored = _settings.KeyFor(provider.Id);
        var fromEnv = string.IsNullOrWhiteSpace(stored) && !string.IsNullOrWhiteSpace(_settings.EffectiveApiKey);

        if (fromEnv)
            return $"当前用的是环境变量 {_settings.ProviderEnvVarName}。";

        if (provider.Id == ProviderCatalog.CustomId)
            return "填你自己接口的 Key；明文存在 config.json。";

        return $"{provider.KeyHint}；明文存在 config.json。";
    }

    /// <summary>
    /// 铺模型下拉。命中预设就选中（显示友好名），否则把原始 model id 填进输入框 ——
    /// 用户手填过的模型名要能原样看到，不能悄悄被换掉。
    /// </summary>
    private void LoadModels(ProviderPreset provider)
    {
        var model = _settings.TextModel;

        ModelBox.ItemsSource = provider.Models.Length > 0
            ? provider.Models
            : Array.Empty<ModelPreset>();

        var preset = provider.Models.FirstOrDefault(m => string.Equals(m.Id, model, StringComparison.Ordinal));
        if (preset is not null)
        {
            ModelBox.SelectedItem = preset;
            ModelBox.Text = preset.Label;
        }
        else
        {
            ModelBox.SelectedItem = null;
            ModelBox.Text = model;
        }

        UpdateModelHint();
    }

    private void Provider_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
            return;

        if (ProviderBox.SelectedItem is not ProviderPreset provider)
            return;

        if (provider.Id == _settings.ProviderId)
            return;

        // 先把输入框里还没失焦的 Key 存给旧厂商，切回来时才不会丢
        _settings.SetKey(_settings.ProviderId, ApiKeyBox.Password);

        _settings.ProviderId = provider.Id;

        if (provider.Id != ProviderCatalog.CustomId)
        {
            _settings.ApiEndpoint = provider.ChatEndpoint;

            // 当前模型不在新厂商的预设里，就用它的第一个（各家的模型名互不通用）
            if (provider.Models.Length > 0 &&
                !provider.Models.Any(m => string.Equals(m.Id, _settings.TextModel, StringComparison.Ordinal)))
            {
                _settings.TextModel = provider.Models[0].Id;
            }
        }

        // 本地模型思考也占 token，默认 400 常常「想完了、正文没了」。切过来时抬到 2000，
        // 云端仍沿用用户原来的设置——不要在用户没察觉时改云端的花费习惯。
        if (provider.IsLocal && _settings.MaxTokens < 1000)
            _settings.MaxTokens = 2000;

        LoadInterface();
        LoadAnswer();
        Commit($"已切换到 {provider.Name}");
    }

    /// <summary>
    /// 下拉选中一项：显示说明并立刻存（不必等失焦）。
    /// 延后一拍再读 Text——SelectionChanged 比文本框更新早，当场比较会永远不相等，
    /// 结果就是「选了没保存，非得点别处才生效」。
    /// </summary>
    private void Model_Changed(object sender, SelectionChangedEventArgs e)
    {
        UpdateModelHint();

        if (_loading)
            return;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_loading)
                return;

            if (ModelBox.SelectedItem is not ModelPreset preset)
                return;

            if (!string.Equals(ModelBox.Text, preset.Label, StringComparison.Ordinal))
                return;

            if (preset.Id == _settings.TextModel)
                return;

            _settings.TextModel = preset.Id;
            Commit("模型已切换");
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void Model_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        var value = ModelBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            ModelBox.Text = _settings.TextModel;
            SetTestResult("模型名不能为空。", State.Warning);
            return;
        }

        // 选中预设时框里是友好名，要换回真正的 model id
        var id = ModelBox.SelectedItem is ModelPreset preset &&
                 string.Equals(value, preset.Label, StringComparison.Ordinal)
            ? preset.Id
            : value;

        if (id == _settings.TextModel)
            return;

        _settings.TextModel = id;
        Commit("模型已切换");
    }

    private void UpdateModelHint()
    {
        var text = ModelBox.Text.Trim();

        if (ModelBox.SelectedItem is ModelPreset preset &&
            string.Equals(text, preset.Label, StringComparison.Ordinal))
        {
            ModelHintMark.Hint = string.IsNullOrEmpty(preset.Note)
                ? $"发送的模型名 {preset.Id}"
                : $"{preset.Note}；发送的模型名 {preset.Id}";
            return;
        }

        ModelHintMark.Hint = string.IsNullOrWhiteSpace(text)
            ? "填模型名，或从列表里选一个。"
            : $"发送的模型名 {text}";
    }

    // ===== 模型列表刷新 =====

    private async void RefreshModels_Click(object sender, RoutedEventArgs e)
    {
        var url = ProviderCatalog.ModelsEndpointFor(_settings.ApiEndpoint);
        if (url is null)
        {
            SetTestResult("这个地址推不出模型列表，只能手填模型名。", State.Warning);
            return;
        }

        var key = string.IsNullOrWhiteSpace(ApiKeyBox.Password)
            ? _settings.EffectiveApiKey
            : ApiKeyBox.Password;

        // 本地模型和试用通道没有 Key，直接读 /v1/models
        if (string.IsNullOrWhiteSpace(key) && _settings.Provider.NeedsKey)
        {
            SetTestResult("先填 Key，再刷新列表。", State.Warning);
            return;
        }

        RefreshModelsBtn.IsEnabled = false;
        SetTestResult("正在读取模型列表…", State.Normal);

        try
        {
            var ids = await _ai.FetchModelsAsync(url, key);
            if (ids.Count == 0)
            {
                SetTestResult("接口没有返回模型，可能不支持列表。", State.Warning);
                return;
            }

            var provider = _settings.Provider;
            var current = _settings.TextModel;

            // 预设里有的沿用友好名，没有的直接用 id
            var models = ids
                .Select(id => provider.Models.FirstOrDefault(m => m.Id == id) ?? new ModelPreset(id, id))
                .ToList();

            _loading = true;
            ModelBox.ItemsSource = models;
            var hit = models.FirstOrDefault(m => m.Id == current);
            ModelBox.SelectedItem = hit;
            ModelBox.Text = hit is not null ? hit.Label : current;
            _loading = false;

            UpdateModelHint();

            SetTestResult($"从接口读到 {ids.Count} 个模型，列表已更新。", State.Success);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "刷新模型列表失败");
            SetTestResult($"没读成：{ex.Message}", State.Error);
        }
        finally
        {
            RefreshModelsBtn.IsEnabled = true;
        }
    }

    // ===== 接口地址（展开才显示） =====

    private void Advanced_Click(object sender, RoutedEventArgs e)
    {
        var expand = AdvancedPanel.Visibility != Visibility.Visible;
        AdvancedPanel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        AdvancedBtn.Content = expand ? "收起" : "接口地址";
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
            OcrHintMark.Hint = "这个引擎的组件不在程序目录里，截图识别会自动换用另一个。";
            return;
        }

        OcrHintMark.Hint = "微信 OCR 对中文更准；RapidOCR 是备选。";
    }

    // ===== 欢迎引导 =====

    /// <summary>
    /// 没 Key 就把引导卡摆出来，有 Key 就收起来。
    ///
    /// 为什么不做「首次启动才显示一次」的标记：没 Key 的软件根本用不了，
    /// 每次启动都提示不算打扰；而有 Key 的人永远看不到它，不需要额外状态。
    /// </summary>
    private void RefreshWelcome()
    {
        // 本地模型不需要 Key，横幅自然不该出现（否则「还差一步」会一直挂着）
        WelcomeBanner.Visibility = _settings.ReadyToQuery
            ? Visibility.Collapsed
            : Visibility.Visible;

        var provider = _settings.Provider;
        WelcomeHint.Text = provider.Id == ProviderCatalog.CustomId
            ? "在下面填好接口地址与 Key，点「测试」确认能用。"
            : "点下面的名字去注册，拿到 Key 粘到输入框，点「测试」确认。";

        // 没有申请页地址的（自定义）就不摆按钮：点了也无处可去，之前是退到 DeepSeek 的申请页，容易误导
        WelcomePortalBtn.Visibility = string.IsNullOrWhiteSpace(provider.KeyUrl)
            ? Visibility.Collapsed
            : Visibility.Visible;

        FreeTierPanel.Visibility = FreeTierPanel.Children.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>
    /// 没 Key 时摆在横幅里的「免费额度」直达链接：点名字就切到那家并打开申请页。
    ///
    /// 只放国内能直连的几家在前——大部分人的卡点是「不知道该去哪家」，
    /// 而不是「必须零配置」，把注册这一步的搜寻成本省掉就够了。
    /// </summary>
    private void BuildFreeTierLinks()
    {
        FreeTierPanel.Children.Clear();

        var free = ProviderCatalog.All
            .Where(p => p.HasFreeTier && !p.IsLocal && !p.IsDemo)
            .OrderBy(p => DomesticIds.Contains(p.Id) ? 0 : 1)
            .Take(4)
            .ToList();

        for (var i = 0; i < free.Count; i++)
        {
            var provider = free[i];

            if (i > 0)
            {
                var dot = new TextBlock
                {
                    Text = "·",
                    FontSize = 12,
                    Margin = new Thickness(8, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                dot.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
                FreeTierPanel.Children.Add(dot);
            }

            var link = new TextBlock
            {
                Text = provider.Name,
                FontSize = 12,
                Cursor = System.Windows.Input.Cursors.Hand,
                TextDecorations = TextDecorations.Underline,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = provider.FreeTierNote,
            };
            link.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
            link.MouseLeftButtonUp += (_, _) => UseFreeTier(provider);
            FreeTierPanel.Children.Add(link);
        }
    }

    /// <summary>自检用：强制摆出「没 Key」的引导卡拍照，拍完收起。</summary>
    internal void ToggleWelcomePreviewForTest(bool show)
    {
        WelcomeBanner.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        FreeTierPanel.Visibility = show && FreeTierPanel.Children.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>切到这家（顺带把端点、默认模型换过去），再打开它的申请页。</summary>
    private void UseFreeTier(ProviderPreset provider)
    {
        if (ProviderBox.ItemsSource is IEnumerable<ProviderPreset> items)
        {
            var match = items.FirstOrDefault(p => p.Id == provider.Id);
            if (match is not null)
                ProviderBox.SelectedItem = match;
        }

        OpenUrl(provider.KeyUrl);
    }

    private void OpenKeyPortal_Click(object sender, RoutedEventArgs e)
        => OpenUrl(_settings.Provider.KeyUrl);

    private void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return;

        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "打开申请页失败");
            SetTestResult("没能打开浏览器，请手动访问服务商官网。", State.Warning);
        }
    }

    // ===== 回答设置 =====

    private void LoadAnswer()
    {
        _loading = true;

        MaxTokensBox.Text = _settings.MaxTokens.ToString();

        LanguageBox.SelectedIndex = _settings.AnswerLanguage == AnswerLanguage.English ? 1 : 0;
        StyleBox.SelectedIndex = (int)_settings.AnswerStyle;
        CustomPromptBox.Text = _settings.CustomPrompt ?? string.Empty;

        _loading = false;
    }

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

        // 地址换到别家去了就跟着换厂商；认不出来的落到「自定义」，
        // 否则界面显示 DeepSeek 而请求打到别处，出了错很难看出来
        var matched = ProviderCatalog.MatchByEndpoint(value);
        var targetId = matched?.Id ?? ProviderCatalog.CustomId;
        if (targetId != _settings.ProviderId)
        {
            _settings.ProviderId = targetId;
            LoadInterface();
        }

        RefreshModelsBtn.IsEnabled = ProviderCatalog.ModelsEndpointFor(_settings.ApiEndpoint) is not null;

        Commit("接口地址已更新");
    }

    private void ApiKey_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        var value = ApiKeyBox.Password;
        if (value == _settings.KeyFor(_settings.ProviderId))
            return;

        _settings.SetKey(_settings.ProviderId, value);
        KeyHintMark.Hint = BuildKeyHint(_settings.Provider);
        Commit(string.IsNullOrWhiteSpace(value) ? "Key 已清空" : "Key 已更新");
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

    private void Style_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
            return;

        var value = (AnswerStyle)Math.Clamp(StyleBox.SelectedIndex, 0, 2);
        if (value == _settings.AnswerStyle)
            return;

        // 换档要清缓存：同一句查询词在不同档位下答案不一样，不清会把旧篇幅直接返回
        _settings.AnswerStyle = value;
        Commit("回答详细度已切换");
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

    /// <summary>写盘 + 清缓存（换厂商/模型/Key/提示词后必须清，否则会命中旧答案）+ 通知外壳。</summary>
    private void Commit(string message)
    {
        _settings.Save();

        if (_cache is MemoryCache mc)
            mc.Compact(1.0);

        Log.Information("模型页设置已保存：厂商={Provider} 端点={Endpoint} 模型={Model} 语言={Lang} 提示词={HasPrompt}",
            _settings.ProviderId, _settings.ApiEndpoint, _settings.TextModel, _settings.AnswerLanguage,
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
