using System.Windows;
using System.Windows.Threading;
using Serilog;
using Velopack;

namespace EntryLens.Services;

/// <summary>
/// 更新的编排层：什么时候查、查到之后静默装还是弹窗问、什么时候重启。
///
/// 两条路：
/// <list type="bullet">
/// <item>自动更新开（默认）：启动时查，查到就在后台下好，等主窗口收起来、没有在途查询时
/// 换版本重启。用户下次打开就是新版，中间不会收到任何提示。</item>
/// <item>自动更新关：启动照样查，但查到后只在主窗口可见时弹窗问一句；用户点「忽略此次更新」
/// 就不再为这个版本打扰，下一个版本照常提醒。</item>
/// </list>
///
/// 检查本身永远在启动时发生——关掉开关关的是「静默安装」，不是「检查」。
/// </summary>
public sealed class UpdateCoordinator
{
    /// <summary>启动后等一会儿再查，别和预热、首跑引导抢网络和磁盘。</summary>
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);

    /// <summary>静默装版本的轮询间隔：只在主窗口收起且没有在途查询时才动手。</summary>
    private static readonly TimeSpan IdlePollInterval = TimeSpan.FromSeconds(20);

    private readonly AppSettings _settings;
    private readonly ResultPopupStack _popups;
    private readonly DispatcherTimer? _idleTimer;

    /// <summary>空闲条件是否已经连续满足一次（避免刚收起窗口就重启）。</summary>
    private bool _idleConfirmed;

    private bool _applying;
    private bool _started;

    /// <summary>已经为哪个版本弹过窗。RestoreFromTray 每次切页都会调，靠它去重。</summary>
    private string _promptedVersion = "";

    public UpdateCoordinator(AppSettings settings, ResultPopupStack popups)
    {
        _settings = settings;
        _popups = popups;
        Update = new UpdateService();

        if (!Update.CanUpdate)
            return;

        _idleTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = IdlePollInterval,
        };
        _idleTimer.Tick += (_, _) => TryApplySilently();
    }

    /// <summary>底层查询与安装能力（设置页直接读它的状态）。</summary>
    public UpdateService Update { get; }

    /// <summary>查到新版本、需要弹窗询问时触发（只在自动更新关掉时用）。</summary>
    public event Action<UpdateInfo>? PromptRequested;

    /// <summary>静默更新准备就绪，马上会重启——给设置页一次刷新状态的机会。</summary>
    public event Action? StateChanged;

    /// <summary>启动时调一次。不抛异常，失败只记日志。</summary>
    public async Task StartAsync()
    {
        if (_started || !Update.CanUpdate)
            return;

        _started = true;

        try
        {
            await Task.Delay(StartupDelay).ConfigureAwait(false);

            var info = await Update.CheckAsync().ConfigureAwait(false);

            if (info is null)
            {
                Log.Information("启动检查更新：已是最新（{Version}）", Update.CurrentVersion);
                return;
            }

            Log.Information(
                "启动检查更新：发现 {New}（当前 {Current}）",
                info.TargetFullRelease.Version,
                Update.CurrentVersion);

            if (_settings.AutoUpdate)
                await DownloadSilentlyAsync(info).ConfigureAwait(false);

            // 关掉自动更新：主窗口这会儿正开着就直接问，收在托盘里就等用户下次打开
            // （RestoreFromTray 会再调一次 OnMainWindowShown）。
            else if (Application.Current is { Dispatcher: { } dispatcher })
            {
                dispatcher.BeginInvoke(new Action(() =>
                {
                    if (Application.Current.MainWindow is { IsVisible: true })
                        OnMainWindowShown();
                }));
            }
        }
        catch (TimeoutException)
        {
            Log.Warning("启动检查更新超时，本次跳过");
        }
        catch (Exception ex)
        {
            // 检查失败不该打扰用户：托盘常驻程序每天开一次，网络时好时坏很正常
            Log.Warning(ex, "启动检查更新失败");
        }
    }

    /// <summary>
    /// 主窗口显示出来时调。关掉自动更新的话，在这里弹窗问；
    /// 忽略过的版本问都不问，直接放过。
    /// </summary>
    public void OnMainWindowShown()
    {
        if (!Update.CanUpdate || _settings.AutoUpdate)
            return;

        var info = Update.Pending;
        if (info is null)
            return;

        var version = info.TargetFullRelease.Version.ToString();
        if (string.Equals(version, _settings.IgnoredUpdateVersion, StringComparison.OrdinalIgnoreCase))
        {
            Log.Debug("更新 {Version} 已被忽略，不再提示", version);
            return;
        }

        // 同一次运行里只问一次：主窗口每切一页都会走到这里
        if (string.Equals(version, _promptedVersion, StringComparison.OrdinalIgnoreCase))
            return;

        _promptedVersion = version;
        PromptRequested?.Invoke(info);
    }

    /// <summary>「稍后」：本次运行不再问，下次启动照常检查。</summary>
    public void Defer() => Log.Debug("用户选择稍后更新");

    /// <summary>「忽略此次更新」：这个版本以后都别再弹。</summary>
    public void IgnoreCurrent()
    {
        var version = Update.PendingVersion;
        if (string.IsNullOrEmpty(version))
            return;

        _settings.IgnoredUpdateVersion = version;
        _settings.Save();
        Log.Information("已忽略版本 {Version}，下一个版本仍会提醒", version);
    }

    /// <summary>设置页手动点「立即更新」时走这里：下载（带进度）并重启，不静默。</summary>
    public async Task DownloadAndRestartAsync(UpdateInfo info, Action<int>? onProgress)
    {
        await Update.DownloadAsync(info, onProgress).ConfigureAwait(false);
        Update.ApplyAndRestart(silent: false);
    }

    /// <summary>程序退出前调：已经下好但还没装的版本，趁退出的时候装上。</summary>
    public void ApplyOnExit()
    {
        if (_applying)
            return;

        Update.ApplyOnExit();
    }

    private async Task DownloadSilentlyAsync(UpdateInfo info)
    {
        try
        {
            Log.Information("静默更新：开始后台下载 {Version}", info.TargetFullRelease.Version);
            await Update.DownloadAsync(info, null).ConfigureAwait(false);
            Log.Information("静默更新：{Version} 已就绪，等空闲时机应用", info.TargetFullRelease.Version);

            StateChanged?.Invoke();
            _idleTimer?.Start();
        }
        catch (Exception ex)
        {
            // 下载失败不打扰用户，设置页里仍然能手动重试
            Log.Warning(ex, "静默更新下载失败");
        }
    }

    /// <summary>
    /// 静默换版本。条件苛刻一点：主窗口收起、没有在途的查询弹窗，
    /// 而且条件连续两轮都成立。宁可晚一点装，也不要在用户正看着的时候闪一下。
    /// </summary>
    private void TryApplySilently()
    {
        if (_applying || !Update.IsReady)
            return;

        var window = Application.Current?.MainWindow;
        var idle = window is { IsVisible: false } && _popups.Windows.Count == 0;

        if (!idle)
        {
            _idleConfirmed = false;
            return;
        }

        if (!_idleConfirmed)
        {
            _idleConfirmed = true;
            return;
        }

        _applying = true;
        _idleTimer?.Stop();

        Log.Information("静默更新：界面空闲，应用 {Version} 并重启", Update.PendingVersion);
        Update.ApplyAndRestart(silent: true);
    }
}
