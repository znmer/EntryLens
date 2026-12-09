using EntryLens.Services;
using EntryLens.Views;
using Xunit;

namespace EntryLens.Tests;

/// <summary>
/// 更新相关的纯逻辑测试。
///
/// 真正的联网检查与安装只能靠 `--updatetest`（安装态 + 真实 Release）验证，
/// 这里只挡住那些改了不会被发现的部分：更新说明的清洗、开关默认值。
/// </summary>
public class UpdateTests
{
    [Fact]
    public void 更新说明去掉井号与列表符号()
    {
        var text = UpdateDialog.ToPlainText("## 1.1.8\n\n- 新增开关\n- 修复问题");

        Assert.DoesNotContain("##", text);
        Assert.Contains("1.1.8", text);
        Assert.Contains("· 新增开关", text);
        Assert.Contains("· 修复问题", text);
    }

    [Fact]
    public void 更新说明去掉加粗与行内代码()
    {
        var text = UpdateDialog.ToPlainText("**重要**：`--dictstat` 已加入");

        Assert.Equal("重要：--dictstat 已加入", text);
    }

    [Fact]
    public void 更新说明把连续空行压成一个()
    {
        var text = UpdateDialog.ToPlainText("第一行\n\n\n\n第二行");

        Assert.Equal("第一行\n\n第二行", text);
    }

    [Fact]
    public void 更新说明为空时返回空串()
    {
        Assert.Equal("", UpdateDialog.ToPlainText(""));
        Assert.Equal("", UpdateDialog.ToPlainText("   \n  "));
    }

    [Fact]
    public void 自动更新默认开启()
    {
        // 初期希望用户尽快拿到新版，所以默认静默装；不想要的自己去关
        Assert.True(new AppSettings().AutoUpdate);
    }

    [Fact]
    public void 忽略版本默认为空()
    {
        Assert.Equal("", new AppSettings().IgnoredUpdateVersion);
    }

    [Fact]
    public void 静默重启参数是独立短横线标记()
    {
        // 新进程靠它判断「别弹主窗口」，改了要同时改 App.OnStartup
        Assert.Equal("--silent-restart", AppSettings.SilentRestartArg);
    }
}
