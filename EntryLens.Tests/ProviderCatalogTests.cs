using EntryLens.Services;
using Xunit;

namespace EntryLens.Tests;

public class ProviderCatalogTests
{
    [Fact]
    public void 本机Ollama能按地址认领()
    {
        var provider = ProviderCatalog.MatchByEndpoint("http://localhost:11434/v1/chat/completions");

        Assert.NotNull(provider);
        Assert.Equal("ollama", provider!.Id);
        Assert.True(provider.IsLocal);
    }

    [Fact]
    public void 本机Ollama不需要Key也允许发起_query()
    {
        var settings = new AppSettings { ProviderId = "ollama" };

        Assert.True(settings.ReadyToQuery);
        Assert.Equal("", settings.EffectiveApiKey);
    }

    [Theory]
    [InlineData("https://api.deepseek.com/chat/completions", "deepseek")]
    [InlineData("https://api.deepseek.com/v1/chat/completions", "deepseek")]
    [InlineData("https://api.openai.com/v1/chat/completions", "openai")]
    [InlineData("https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions", "dashscope")]
    [InlineData("https://ark.cn-beijing.volces.com/api/v3/chat/completions", "ark")]
    public void 按地址反查厂商(string endpoint, string expectedId)
    {
        Assert.Equal(expectedId, ProviderCatalog.MatchByEndpoint(endpoint)?.Id);
    }

    [Fact]
    public void 大小写和尾斜杠不影响匹配()
    {
        var matched = ProviderCatalog.MatchByEndpoint("HTTPS://API.DEEPSEEK.COM/chat/completions///");
        Assert.Equal("deepseek", matched?.Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("http://192.168.1.9:8080/v1/chat/completions")]
    [InlineData("https://example.com/v1/chat/completions")]
    public void 认不出的地址返回空(string? endpoint)
    {
        Assert.Null(ProviderCatalog.MatchByEndpoint(endpoint));
    }

    [Theory]
    [InlineData("https://api.deepseek.com/chat/completions", "https://api.deepseek.com/models")]
    [InlineData("https://api.openai.com/v1/chat/completions", "https://api.openai.com/v1/models")]
    [InlineData("https://x.com/v1/completions", "https://x.com/v1/models")]
    [InlineData("https://api.openai.com/v1/chat/completions/", "https://api.openai.com/v1/models")]
    public void 由聊天地址推出模型列表地址(string chat, string expected)
    {
        Assert.Equal(expected, ProviderCatalog.ModelsEndpointFor(chat));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://api.deepseek.com/v1")]
    [InlineData("https://api.deepseek.com/v1/chat")]
    public void 没有已知后缀时推不出模型地址(string? endpoint)
    {
        Assert.Null(ProviderCatalog.ModelsEndpointFor(endpoint));
    }

    [Fact]
    public void 未知厂商回落到自定义()
    {
        Assert.Equal(ProviderCatalog.CustomId, ProviderCatalog.Find("不存在的厂商").Id);
        Assert.Equal(ProviderCatalog.CustomId, ProviderCatalog.Find(null).Id);
        Assert.Equal(ProviderCatalog.CustomId, ProviderCatalog.Find("").Id);
    }

    [Theory]
    [InlineData("OpenAI", "openai")]
    [InlineData("DEEPSEEK", "deepseek")]
    [InlineData("dashscope", "dashscope")]
    public void 厂商Id不区分大小写(string id, string expected)
    {
        Assert.Equal(expected, ProviderCatalog.Find(id).Id);
    }

    [Fact]
    public void 每家Id唯一且都能找回同一个预设()
    {
        var ids = ProviderCatalog.All.Select(p => p.Id).ToList();

        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(ProviderCatalog.All, p => Assert.Same(p, ProviderCatalog.Find(p.Id)));
    }

    [Fact]
    public void 标了免费的厂商必须有申请页()
    {
        // 引导卡里的链接点下去就是打开 KeyUrl：没有地址的厂商摆上去等于死链
        var free = ProviderCatalog.All.Where(p => p.HasFreeTier).ToList();

        Assert.NotEmpty(free);
        Assert.All(free, p => Assert.False(
            string.IsNullOrWhiteSpace(p.KeyUrl), $"{p.Id} 标了免费但没有申请页"));
    }

    [Fact]
    public void 本机模型不算免费额度()
    {
        // Ollama 不用 Key，但它占显存、要自己装；摆进「先领免费额度」里会误导新人
        Assert.False(ProviderCatalog.Find("ollama").HasFreeTier);
    }

    [Fact]
    public void 除了自定义之外每家都有接口地址和模型()
    {
        Assert.All(ProviderCatalog.All, p =>
        {
            Assert.False(string.IsNullOrWhiteSpace(p.BaseUrl), $"{p.Id} 缺 BaseUrl");
            Assert.NotEmpty(p.Models);
        });
    }
}
