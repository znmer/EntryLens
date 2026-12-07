using EntryLens.Services;
using Xunit;

namespace EntryLens.Tests;

/// <summary>
/// 配置迁移是唯一会「静默改掉用户数据」的地方：认错厂商会带走 Key，迁错枚举会让截图识别失效。
/// 这些用例之前只能靠手改 config.json 再肉眼验，现在锁在这里。
/// </summary>
public class SettingsMigrationTests
{
    private static AppSettings V2(string endpoint, string legacyKey = "sk-legacy", string model = "deepseek-flash")
        => new()
        {
            ConfigVersion = 2,
            ApiEndpoint = endpoint,
            ApiKey = legacyKey,
            TextModel = model,
        };

    [Fact]
    public void V2_DeepSeek地址_认领厂商并把旧Key搬进字典()
    {
        var settings = V2("https://api.deepseek.com/chat/completions");

        Assert.True(settings.NormalizeForRead());

        Assert.Equal("deepseek", settings.ProviderId);
        Assert.Equal("sk-legacy", settings.ApiKeys["deepseek"]);
        Assert.Equal("", settings.ApiKey);
        Assert.Equal(AppSettings.CurrentConfigVersion, settings.ConfigVersion);
    }

    [Fact]
    public void V2_认不出的地址_落到自定义且Key留在原字段()
    {
        // 认不出来时绝不能默认成 deepseek——那会把别家的地址和 Key 一起悄悄改掉
        var settings = V2("http://192.168.1.9:8080/v1/chat/completions");

        settings.NormalizeForRead();

        Assert.Equal(ProviderCatalog.CustomId, settings.ProviderId);
        Assert.Empty(settings.ApiKeys);
        Assert.Equal("sk-legacy", settings.ApiKey);
    }

    [Fact]
    public void V2_已经填过字典的Key不被覆盖()
    {
        var settings = V2("https://api.deepseek.com/chat/completions");
        settings.ApiKeys["deepseek"] = "sk-new";

        settings.NormalizeForRead();

        Assert.Equal("sk-new", settings.ApiKeys["deepseek"]);
        Assert.Equal("sk-legacy", settings.ApiKey);
    }

    [Fact]
    public void V2_已退役的模型名换成现名()
    {
        var settings = V2("https://api.deepseek.com/chat/completions", model: "deepseek-v4-flash");

        settings.NormalizeForRead();

        Assert.Equal("deepseek-flash", settings.TextModel);
    }

    [Fact]
    public void 已移除的识别方式统一迁到微信OCR()
    {
        var settings = new AppSettings
        {
            ImageRecognition = ImageRecognitionMode.VisionModel,
            ConfigVersion = AppSettings.CurrentConfigVersion,
        };

        Assert.True(settings.NormalizeForRead());
        Assert.Equal(ImageRecognitionMode.WeChatOcr, settings.ImageRecognition);
    }

    [Theory]
    [InlineData(135, 110)] // 旧默认值搬档
    [InlineData(160, 160)] // 用户明确选过的大字号原样保留
    [InlineData(300, 110)] // 手改越界回落
    public void 缩放值按规则归一(int input, int expected)
    {
        var settings = new AppSettings
        {
            PopupZoom = input,
            ConfigVersion = AppSettings.CurrentConfigVersion,
        };

        settings.NormalizeForRead();

        Assert.Equal(expected, settings.PopupZoom);
    }

    [Theory]
    [InlineData(100, 232)]
    [InlineData(500, 232)]
    [InlineData(300, 300)]
    public void 标签栏宽度越界回落(int input, int expected)
    {
        var settings = new AppSettings
        {
            NavWidth = input,
            ConfigVersion = AppSettings.CurrentConfigVersion,
        };

        settings.NormalizeForRead();

        Assert.Equal(expected, settings.NavWidth);
    }

    [Fact]
    public void 老配置没有版本号_补齐到当前版本()
    {
        var settings = new AppSettings { ConfigVersion = null };

        Assert.True(settings.NormalizeForRead());
        Assert.Equal(AppSettings.CurrentConfigVersion, settings.ConfigVersion);
    }

    [Fact]
    public void 当前版本且各项都在范围内_不报告改动()
    {
        // 这个断言保护的是「不要每次启动都写盘」：多余的 Save 会在只读目录里刷警告
        var settings = new AppSettings
        {
            ConfigVersion = AppSettings.CurrentConfigVersion,
            DeviceId = "已有设备标识",
        };

        Assert.False(settings.NormalizeForRead());
    }

    [Fact]
    public void 没有设备标识时补一个且只补一次()
    {
        // 试用通道按设备限流，这个字段必须落盘；但补过之后不该再报改动
        var settings = new AppSettings { ConfigVersion = AppSettings.CurrentConfigVersion };

        Assert.True(settings.NormalizeForRead());
        Assert.False(string.IsNullOrWhiteSpace(settings.DeviceId));
        Assert.False(settings.NormalizeForRead());
    }
}
