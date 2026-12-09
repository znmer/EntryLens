using System.Reflection;
using Serilog;
using Velopack;
using Velopack.Locators;

namespace EntryLens.Services;

/// <summary>
/// 自动更新（Velopack）：更新源是自建静态目录（腾讯云 COS，匿名只读），
/// 下载与替换由 Update.exe 完成。
///
/// 只在<b>安装版</b>可用。直接跑 publish 目录（开发、便携包解压）时没有 Update.exe，
/// <see cref="CanUpdate"/> 为 false，界面隐藏更新入口。
///
/// 只负责「查、下、装」三件事；什么时候查、装完要不要重启由 <see cref="UpdateCoordinator"/> 决定。
///
/// 数据安全：current\ 被整体替换，所以 config.json 与 data\ 都放在安装根目录，
/// 见 <see cref="AppPaths"/>。
/// </summary>
public sealed class UpdateService
{
    /// <summary>
    /// 静态更新源。桶里放 <c>releases.win.json</c> 与本版 <c>*.nupkg</c>，匿名可读。
    ///
    /// 为什么不直接用 GitHub：Velopack 的 GithubSource 要先请求 api.github.com 拿
    /// releases.win.json，再去 github.com/.../releases/download/... 下包。国内实测
    /// api 通（1.3s）而下载域名超时（20s，连 TCP 都握不上），检查更新必然失败。
    /// 静态源只发普通 GET，没有这一步跳转。
    /// </summary>
    private const string StaticFeedUrl = "https://entrylens-1553053251.cos.ap-guangzhou.myqcloud.com/win/";

    /// <summary>
    /// 检查超时。网络差时请求会一路卡到 HttpClient 默认的 100 秒，
    /// 期间界面只能干等——8 秒还没回就当失败，让用户看到一句准话。
    /// </summary>
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(8);

    private readonly UpdateManager? _manager;

    /// <summary>
    /// 实际用的更新源，只给日志和自检看。
    /// 之前日志里写死「没设环境变量就算 github」，换了源之后这句会误导排障。
    /// </summary>
    public string SourceDescription { get; private set; } = "未初始化";

    public UpdateService()
    {
        CurrentVersion = ReadCurrentVersion();

        if (!AppPaths.IsInstalled)
            return;

        try
        {
            // 调试/自测时可用环境变量指向本地目录或别的 HTTP 源，正式行为走自建静态源。
            var overrideSource = Environment.GetEnvironmentVariable("ENTRYLENS_UPDATE_SOURCE");
            var source = string.IsNullOrWhiteSpace(overrideSource) ? StaticFeedUrl : overrideSource;
            SourceDescription = source;
            _manager = new UpdateManager(source);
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

    /// <summary>查到但还没装的新版本（null = 没查过 / 已是最新）。</summary>
    public UpdateInfo? Pending { get; private set; }

    /// <summary>新版本已下载并解包完毕，随时可以换上去。</summary>
    public bool IsReady { get; private set; }

    /// <summary>待装版本的版本号，形如 <c>1.1.9</c>。</summary>
    public string PendingVersion => Pending?.TargetFullRelease.Version.ToString() ?? "";

    /// <summary>
    /// 待装版本的更新说明（Markdown）。来自打包时写入的 release notes，
    /// 老版本发布的包里没有这个字段，返回空串由界面兜底。
    /// </summary>
    public string PendingNotes
    {
        get
        {
            try
            {
                return Pending?.TargetFullRelease.NotesMarkdown ?? "";
            }
            catch
            {
                return "";
            }
        }
    }

    /// <summary>
    /// 查最新版。返回 null = 已是最新；抛异常 = 网络或源不可用（调用方自行转成文案）。
    /// 超时按失败处理，见 <see cref="CheckTimeout"/>。
    /// </summary>
    public async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        if (_manager is null)
            return null;

        var check = _manager.CheckForUpdatesAsync();

        try
        {
            Pending = await check.WaitAsync(CheckTimeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Log.Warning("检查更新超时（{Seconds} 秒），按失败处理", CheckTimeout.TotalSeconds);

            // 底层请求还在跑，别让它把异常抛到没人接的地方
            _ = check.ContinueWith(
                t => _ = t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);

            throw;
        }

        if (Pending is not null)
            IsReady = false;

        return Pending;
    }

    /// <summary>下载并准备好新版本（不重启）。进度回调来自后台线程。</summary>
    public async Task DownloadAsync(UpdateInfo update, Action<int>? onProgress, CancellationToken ct = default)
    {
        if (_manager is null)
            return;

        await _manager
            .DownloadUpdatesAsync(update, onProgress, ct)
            .ConfigureAwait(false);

        Pending = update;
        IsReady = true;
    }

    /// <summary>
    /// 把已下载的版本换上去并重启（会先杀掉当前进程，属正常流程）。
    /// <paramref name="silent"/> 为 true 时给新进程带一个标记，让它继续待在托盘里不弹窗，
    /// 用户看不到这次重启。
    /// </summary>
    public void ApplyAndRestart(bool silent)
    {
        if (_manager is null || Pending is null)
            return;

        var args = silent ? new[] { AppSettings.SilentRestartArg } : null;
        Log.Information("应用更新 {Version}（静默={Silent}），即将重启", PendingVersion, silent);

        _manager.ApplyUpdatesAndRestart(Pending.TargetFullRelease, args);
    }

    /// <summary>
    /// 等当前进程退出后再装。退出程序时用，避免把正在用的窗口直接掐掉。
    /// </summary>
    public void ApplyOnExit()
    {
        if (_manager is null || Pending is null || !IsReady)
            return;

        try
        {
            Log.Information("退出时应用更新 {Version}", PendingVersion);
            _manager.WaitExitThenApplyUpdates(
                Pending.TargetFullRelease,
                silent: true,
                restart: true,
                restartArgs: new[] { AppSettings.SilentRestartArg });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "安排退出后更新失败");
        }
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
