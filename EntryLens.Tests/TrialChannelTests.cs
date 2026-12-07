using System.Text;
using EntryLens.Services;
using Xunit;

namespace EntryLens.Tests;

/// <summary>
/// 试用通道的联调测试。默认跳过——它要真的联网花额度，不能进 CI。
/// 本地验证时：ENTRYLENS_LIVE=1 dotnet test --filter TrialChannel
/// </summary>
public class TrialChannelTests
{
    private static bool Live =>
        Environment.GetEnvironmentVariable("ENTRYLENS_LIVE") == "1";

    [Fact]
    public async Task 试用通道能流式返回正文()
    {
        if (!Live) return;

        var preset = ProviderCatalog.Find("trial");
        var settings = new AppSettings
        {
            ProviderId = preset.Id,
            ApiEndpoint = preset.ChatEndpoint,
            TextModel = preset.Models[0].Id,
            DeviceId = "test-runner",
        };

        var service = new ChatQueryService(settings);
        var chunks = 0;
        var text = new StringBuilder();

        await foreach (var chunk in service.QueryStreamAsync("用一句话说明什么是递归"))
        {
            chunks++;
            text.Append(chunk);
        }

        // 只收到一整块说明走成了非流式，界面就没有打字机效果了
        Assert.True(chunks > 1, $"应分段返回，实际 {chunks} 段");
        Assert.True(text.Length > 10, $"回答太短：{text}");
    }

    [Fact]
    public async Task 试用通道的连通性测试不该报没填Key()
    {
        if (!Live) return;

        var preset = ProviderCatalog.Find("trial");
        var settings = new AppSettings
        {
            ProviderId = preset.Id,
            ApiEndpoint = preset.ChatEndpoint,
            TextModel = preset.Models[0].Id,
            DeviceId = "test-runner",
        };

        // 设置页的「测试」按钮走的就是这一条：以前它按「必须有 Key」判断，
        // 在这里必然返回「还没有填写 API Key」
        var (ok, message) = await new ChatQueryService(settings).TestConnectionAsync();

        Assert.True(ok, message);
        Assert.DoesNotContain("API Key", message);
    }

    [Fact]
    public void 新装默认走试用通道()
    {
        // 装完按热键就该出答案：默认落在这条通道上，用户不用先注册领 Key
        var settings = new AppSettings();

        Assert.Equal("trial", settings.ProviderId);
        Assert.True(settings.Provider.IsDemo);
        Assert.True(settings.ReadyToQuery);

        // 地址与模型必须跟着厂商走，否则会拿试用的厂商名去打别家的地址
        Assert.Equal(settings.Provider.ChatEndpoint, settings.ApiEndpoint);
        Assert.Equal(settings.Provider.Models[0].Id, settings.TextModel);
    }

    [Fact]
    public void 试用通道不需要填Key()
    {
        var settings = new AppSettings { ProviderId = "trial", ApiEndpoint = "" };

        Assert.True(settings.ReadyToQuery);
        Assert.Equal("", settings.EffectiveApiKey);
        Assert.True(settings.Provider.IsDemo);
        Assert.False(settings.Provider.NeedsKey);
    }
}
