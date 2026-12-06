using System.Reflection;
using Serilog;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace EntryLens.Services;

/// <summary>
/// 自动更新（Velopack）：更新源是 GitHub Release，下载与替换由 Update.exe 完成。
///
/// 只在<b>安装版</b>可用。直接跑 publish 目录（开发、便携包解压）时没有 Update.exe，
/// <see cref="CanUpdate"/> 为 false，界面隐藏更新入口。
///
/// 数据安全：current\ 被整体替换，所以 config.json 与 data\ 都放在安装根目录，
/// 见 <see cref="AppPaths"/>。
/// </summary>
public sealed class UpdateService
{
    private const string RepoUrl = "https://github.com/znmer/EntryLens";

    private readonly UpdateManager? _manager;

    public UpdateService()
    {
        CurrentVersion = ReadCurrentVersion();

        if (!AppPaths.IsInstalled)
            return;

        try
        {
            // 调试/自测时可指向本地目录或自建 HTTP 源，正式行为仍走 GitHub Release
            var overrideSource = Environment.GetEnvironmentVariable("ENTRYLENS_UPDATE_SOURCE");
            _manager = string.IsNullOrWhiteSpace(overrideSource)
                ? new UpdateManager(new GithubSource(RepoUrl, null, false))
                : new UpdateManager(overrideSource);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "初始化更新管理器失败，本次不提供更新");
        }
    }

    /// <summary>当前版本，形如 <c>1.0.0</c>。</summary>
    public string CurrentVersion { get; }

    /// <summary>是否处于安装版（有 Update.exe）。</summary>
    public bool CanUpdate => _manager is not null;

    /// <summary>
    /// 查最新版。返回 null = 已是最新；抛异常 = 网络或源不可用（调用方自行转成文案）。
    /// </summary>
    public async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        if (_manager is null)
            return null;

        return await _manager.CheckForUpdatesAsync().ConfigureAwait(false);
    }

    /// <summary>下载并准备好新版本（不重启）。进度回调来自后台线程。</summary>
    public async Task DownloadAsync(UpdateInfo update, Action<int>? onProgress, CancellationToken ct = default)
    {
        if (_manager is null)
            return;

        await _manager
            .DownloadUpdatesAsync(update, onProgress, ct)
            .ConfigureAwait(false);
    }

    /// <summary>把已下载的版本换上去并重启（会先杀掉当前进程，属正常流程）。</summary>
    public void ApplyAndRestart(UpdateInfo update)
    {
        if (_manager is null)
            return;

        _manager.ApplyUpdatesAndRestart(update.TargetFullRelease);
    }

    private static string ReadCurrentVersion()
    {
        try
        {
            // 安装态以 sq.version 里的「已安装版本」为准；读程序集版本在热替换调试时会骗人
            var installed = VelopackLocator.Current?.CurrentlyInstalledVersion;
            if (installed is not null)
                return installed.ToString();

            var version = Assembly.GetEntryAssembly()?.GetName().Version;
            return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
        }
        catch
        {
            return "0.0.0";
        }
    }
}
