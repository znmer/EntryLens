using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Velopack;
using EntryLens.Helpers;
using EntryLens.Hooks;
using EntryLens.Services;
using EntryLens.Services.Ocr;

namespace EntryLens;

/// <summary>
/// 应用入口：建 DI 容器，装配服务，显示主窗口。
/// </summary>
public partial class App : Application
{
    private ServiceProvider? _provider;

    public App()
    {
        // 必须最早执行：Velopack 在安装/更新/卸载时会带特殊参数拉起本进程，
        // 处理完立即退出，不能先建窗口、写日志或占单实例锁。
        // 非安装态（直接跑 publish 目录）调用是空操作。
        VelopackApp.Build()
            // 卸载时清干净：开机自启那行注册表 + 安装版放在 Roaming 的配置与数据 + 自己建的桌面快捷方式
            .OnBeforeUninstallFastCallback(_ =>
            {
                RemoveAutoStartEntry();
                RemoveUserData();
                RemoveDesktopShortcut();
            })
            .Run();
    }

    /// <summary>
    /// 卸载钩子：删掉安装向导按勾选建的桌面快捷方式。
    /// 开始菜单那个是 Velopack 自己建的，它会一并清理；桌面这个它不知道，得我们自己删。
    /// </summary>
    private static void RemoveDesktopShortcut()
    {
        try
        {
            var lnk = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "EntryLens.lnk");

            if (File.Exists(lnk))
                File.Delete(lnk);
        }
        catch
        {
            // 删不掉就留着，不阻塞卸载
        }
    }

    /// <summary>
    /// 卸载钩子：删掉 <c>%AppData%\EntryLens</c>（安装版的 config.json 与 data\）。
    /// 这里不能依赖 AppPaths / 日志（可能还没初始化）。
    /// </summary>
    private static void RemoveUserData()
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "EntryLens");

            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // 数据被占用（比如还有实例在跑）就留着，不阻塞卸载
        }
    }

    /// <summary>卸载钩子：清理 HKCU Run 项。这里不能依赖 AppPaths / 日志（可能还没初始化）。</summary>
    private static void RemoveAutoStartEntry()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            key?.DeleteValue("EntryLens", throwOnMissingValue: false);
        }
        catch
        {
            // 卸载流程里失败也不该阻塞，最坏是留一行死链
        }
    }

    /// <summary>单实例互斥体：防止双开导致两套托盘/热键/钩子。</summary>
    private Mutex? _singleInstanceMutex;

    /// <summary>给已有实例发"显示窗口"消息（自定义窗口消息）。</summary>
    internal static readonly int WmShowMe = RegisterWindowMessage("EntryLens.ShowWindow");

    /// <summary>给已有实例发"退出"消息：装好新版后要把还挂在托盘里的旧版请走。</summary>
    internal static readonly int WmQuitMe = RegisterWindowMessage("EntryLens.Quit");

    /// <summary>全局服务定位（仅少量必要场景使用，业务代码一律走构造注入）。</summary>
    public static IServiceProvider Services =>
        ((App)Current)._provider ?? throw new InvalidOperationException("DI 容器尚未初始化。");

    /// <summary>本次是否由开机自启动拉起（决定要不要直接进托盘）。</summary>
    public static bool LaunchedByAutoStart { get; private set; }

    /// <summary>主窗口标题固定为 EntryLens，用它找到已有实例窗口并发送"显示"消息。</summary>
    private static void ActivateExistingInstance()
    {
        try
        {
            var hwnd = FindWindow(null, "EntryLens");
            if (hwnd != nint.Zero)
                PostMessage(hwnd, (uint)WmShowMe, nint.Zero, nint.Zero);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "唤醒已有实例失败");
        }
    }

    /// <summary>
    /// 请比本次更旧的实例退出。
    ///
    /// 装完安装版后，托盘里常常还挂着之前解压的绿色包（目录不同、版本更旧）。
    /// 单实例锁会把刚装好的程序顶回去，用户看到的还是旧窗口——所以先请它们走。
    /// 只动「版本严格更低 + 不是同一个 exe」的进程；同版本或更新的照旧唤醒。
    /// </summary>
    private static void RetireOlderInstances()
    {
        try
        {
            var ours = Environment.ProcessPath;
            if (ours is null)
                return;

            if (!Version.TryParse(
                    System.Diagnostics.FileVersionInfo.GetVersionInfo(ours).FileVersion, out var myVersion))
                return;

            var targets = new List<System.Diagnostics.Process>();

            foreach (var p in System.Diagnostics.Process.GetProcessesByName("EntryLens"))
            {
                if (p.Id == Environment.ProcessId)
                    continue;

                string? path = null;
                try
                {
                    path = p.MainModule?.FileName;
                }
                catch
                {
                    // 别的用户的进程读不到路径，跳过
                }

                if (path is null || string.Equals(path, ours, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!Version.TryParse(
                        System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileVersion, out var v)
                    || v >= myVersion)
                    continue;

                targets.Add(p);
            }

            if (targets.Count == 0)
                return;

            var ids = targets.Select(p => (uint)p.Id).ToHashSet();
            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out var pid);
                if (ids.Contains(pid))
                    PostMessage(hwnd, (uint)WmQuitMe, nint.Zero, nint.Zero);
                return true;
            }, nint.Zero);

            var versions = string.Join("、",
                targets.Select(p =>
                {
                    try { return p.MainModule?.FileName ?? "?"; }
                    catch { return "?"; }
                }));

            foreach (var p in targets)
            {
                if (!p.WaitForExit(3000))
                    Log.Warning("旧实例 {Pid} 没在 3 秒内退出，仍按单实例处理", p.Id);
                p.Dispose();
            }

            Log.Information("已请 {Count} 个更旧的实例退出：{Paths}", targets.Count, versions);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "清理旧实例失败，按单实例逻辑继续");
        }
    }

    /// <summary>是否另有 EntryLens 进程活着（不含自己）。</summary>
    private static bool HasLiveInstance()
    {
        try
        {
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("EntryLens"))
            {
                if (p.Id == Environment.ProcessId)
                {
                    p.Dispose();
                    continue;
                }

                if (!p.HasExited)
                {
                    p.Dispose();
                    return true;
                }

                p.Dispose();
            }
        }
        catch
        {
            // 枚举失败按「有实例」保守处理，避免真双开
            return true;
        }

        return false;
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegisterWindowMessage(string lpString);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string? lpClassName, string lpWindowName);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 数据目录必须在最早的时机定下来：解析便携/用户目录，并把旧版散在
        // %LocalAppData%\EntryLens 的历史、词库、日志搬进来（搬完删空旧目录）
        AppPaths.Ensure();

        // 日志必须最先初始化，后面所有环节才有记录可查
        LogService.Initialize();

        foreach (var note in AppPaths.Notes)
            Log.Information("数据目录：{Note}", note);
        Log.Information("数据根目录：{Root}（便携={Portable}，安装版={Installed}）",
            AppPaths.Root, AppPaths.IsPortable, AppPaths.IsInstalled);

        // 更新链路自测：只在开发时用，跑完直接退出，不建窗口、不占单实例锁
        if (e.Args.Any(a => a.Equals("--updatetest", StringComparison.OrdinalIgnoreCase)))
        {
            Task.Run(RunUpdateTestAsync).GetAwaiter().GetResult();
            Shutdown();
            return;
        }

        LaunchedByAutoStart = e.Args.Any(a =>
            a.Equals("--autostart", StringComparison.OrdinalIgnoreCase));

        Log.Information("参数：{Args}", e.Args.Length == 0 ? "(无)" : string.Join(' ', e.Args));

        // 单实例：普通启动时若已有实例在跑，唤醒它然后退出；
        // 自检/UI 自检允许并存，方便开发时调试。
        var isDiagnosticRun = e.Args.Any(a =>
            a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--uitest", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--dictstat", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("--perftest", StringComparison.OrdinalIgnoreCase));

        if (!isDiagnosticRun)
        {
            RetireOlderInstances();

            _singleInstanceMutex = new Mutex(true, @"Local\EntryLens.SingleInstance", out var createdNew);
            if (!createdNew)
            {
                // 互斥体还在、进程却没了：上次被强杀、或者句柄被别的进程挂住。
                // 这种时候照旧「唤醒并退出」会让程序再也打不开，所以先确认真有实例活着。
                // 确认没有时就不持有这把锁直接启动——之后再有启动，会被「有活实例」这一条拦下，
                // 单实例效果一样，但不会把用户挡在门外。
                if (!HasLiveInstance())
                {
                    Log.Warning("单实例互斥体被占但没有实例在跑，按残留处理，继续启动");
                    _singleInstanceMutex.Dispose();
                    _singleInstanceMutex = null;
                }
                else
                {
                    Log.Information("已有实例在运行，唤醒它并退出");
                    ActivateExistingInstance();
                    _singleInstanceMutex.Dispose();
                    _singleInstanceMutex = null;
                    Shutdown();
                    return;
                }
            }
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        var services = new ServiceCollection();
        ConfigureServices(services);
        _provider = services.BuildServiceProvider();

        // 自检模式：只验证「截图窗口可见性 + 截图 + OCR」链路，跑完退出，不弹主窗口。
        // 用法：EntryLens.exe --selftest   然后看日志
        if (e.Args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            RunSelfTest();
            return;
        }

        // UI 自检：把结果弹窗渲染成 PNG（验证圆角/顶栏/Markdown/缩放把手），写完退出。
        // 用法：EntryLens.exe --uitest     图输出到 %LocalAppData%\EntryLens\uitest-*.png
        if (e.Args.Any(a => a.Equals("--uitest", StringComparison.OrdinalIgnoreCase)))
        {
            RunUiTest();
            return;
        }

        // 性能自检：模拟流式回答，量重排与 UI 线程停顿（定位「按快捷键后卡顿」）。
        // 用法：EntryLens.exe --perftest      一段样例回答（约 730 字）
        //       EntryLens.exe --perftest=3    样例重复 3 倍（约 2200 字，模拟长回答）
        if (e.Args.FirstOrDefault(a => a.StartsWith("--perftest", StringComparison.OrdinalIgnoreCase)) is { } perfArg)
        {
            var mult = 1;
            var eq = perfArg.IndexOf('=');
            if (eq > 0 && int.TryParse(perfArg[(eq + 1)..], out var parsed) && parsed is > 0 and <= 20)
                mult = parsed;

            RunPerfTest(mult);
            return;
        }

        // 词典统计：拿历史里真实问过的文本跑一遍本地词库，算候选率与命中率。
        // 用法：EntryLens.exe --dictstat   报告写到数据目录的 dictstat.txt，同时进日志
        if (e.Args.Any(a => a.Equals("--dictstat", StringComparison.OrdinalIgnoreCase)))
        {
            RunDictionaryStats();
            return;
        }

        // 让注册表里的自启动状态与配置保持一致（比如用户手动删过注册表）
        try
        {
            _provider.GetRequiredService<AutoStartService>()
                .Apply(_provider.GetRequiredService<AppSettings>().AutoStart);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "同步开机自启动状态失败");
        }

        var window = _provider.GetRequiredService<MainWindow>();
        MainWindow = window;

        // 开机自启动拉起时直接进托盘，不弹窗打扰。
        // 静默更新重启过来的也一样：用户刚才根本没在看界面，别突然给他弹一个窗口。
        var startMinimized = (LaunchedByAutoStart &&
                              _provider.GetRequiredService<AppSettings>().StartMinimized)
                             || e.Args.Any(a => a.Equals(
                                 AppSettings.SilentRestartArg, StringComparison.OrdinalIgnoreCase));
        if (startMinimized)
        {
            // 隐藏启动也必须先把窗口句柄建出来：热键、鼠标钩子、单实例唤回都挂在
            // MainWindow 的 SourceInitialized 上，那个事件只在 HWND 创建时触发一次。
            // 不调 Show() 就没有句柄 → 托盘有图标、按快捷键却毫无反应，
            // 直到用户点一次图标把主窗口显示出来。EnsureHandle 只建句柄、不显示窗口。
            try
            {
                _ = new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
                Log.Debug("隐藏启动：已提前创建主窗口句柄（热键/钩子可在后台注册）");
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "隐藏启动时提前创建窗口句柄失败，热键要等主窗口显示后才生效");
            }
        }
        else
        {
            window.Show();

            // 没有 Key 就停在「模型」页：否则新用户按了快捷键只会看到一条
            // 「还没有填写 API Key」的报错，不知道下一步该做什么。
            if (string.IsNullOrWhiteSpace(_provider.GetRequiredService<AppSettings>().EffectiveApiKey))
                window.ShowPage("model");
        }

        // 启动时把关键环境状态一次性写进日志，出问题时对照最快
        LogStartupDiagnostics();

        Log.Information("主窗口{State}", startMinimized ? "隐藏到托盘启动" : "已显示");

        // 更新：启动时后台查一次。开关开着就静默下好、空闲时装；关着就等主窗口显示时弹窗问。
        // 检查本身永远发生，开关关掉的是「静默安装」，不是「检查」。
        var updates = _provider.GetRequiredService<UpdateCoordinator>();
        updates.PromptRequested += info => ShowUpdatePrompt(window, info);
        _ = updates.StartAsync();

        // 预建连：后台先把到 API 的 TCP/TLS 握好，用户第一次划词少等一截
        _ = _provider.GetRequiredService<ChatQueryService>().WarmUpAsync();

        // UI 停顿监测：卡顿是可查的证据，不靠感觉。日志里出现「界面线程停顿 XXXms（阶段：…）」就能定位
        UiLagMonitor.Start(Dispatcher);

        // 弹窗预热：第一次弹窗要付 XAML 解析 + 分层窗口创建 + MdXaml 首次排版（实测约 570ms，
        // 全在 UI 线程上），放到启动后的空闲时段离屏做掉，免得用户第一次按快捷键时卡一下。
        Dispatcher.BeginInvoke(new Action(PrewarmPopup), DispatcherPriority.ApplicationIdle);
    }

    /// <summary>启动空闲时预热一次结果弹窗，并把它交给弹窗栈留用（不销毁）。</summary>
    private void PrewarmPopup()
    {
        try
        {
            var popup = _provider!.GetRequiredService<ResultPopupWindow>();
            popup.Prewarm();

            // 预热窗口不关，直接当第一个弹窗：第一次按快捷键也不必再建分层窗口
            _provider!.GetRequiredService<ResultPopupStack>().OfferSpare(popup);
            Log.Debug("弹窗预热完成（已留作备用实例）");
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "弹窗预热失败（不影响使用）");
        }
    }

    /// <summary>启动诊断：OCR 引擎、模型、识别方式、Key 是否就绪，全写进日志。</summary>
    private void LogStartupDiagnostics()
    {
        try
        {
            if (_provider is not { } provider)
                return;

            var settings = provider.GetRequiredService<AppSettings>();
            var ocr = provider.GetRequiredService<OcrEngineRegistry>();

            Log.Information("配置：端点={Endpoint} 文本模型={Text} 回答语言={Lang} 自定义提示词={HasPrompt}",
                settings.ApiEndpoint, settings.TextModel, settings.AnswerLanguage,
                !string.IsNullOrWhiteSpace(settings.CustomPrompt));
            Log.Information("图片识别方式：{Mode}", settings.ImageRecognition);
            foreach (var status in ocr.All.Select(e => e.StatusText))
                Log.Information("{OcrStatus}", status);
            // 试用通道本来就没有 Key，写「查询会失败」会把人往错误方向带。
            Log.Information("API Key：{KeyState}",
                !string.IsNullOrWhiteSpace(settings.EffectiveApiKey) ? "已配置"
                : settings.ProviderId == "trial" ? "无（走试用通道）"
                : "未配置（查询会失败）");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "启动诊断失败");
        }
    }

    /// <summary>
    /// 自检：验证「截图框选窗口能否正常显示」+「截图 + 识别」链路。
    /// 只写日志，不依赖人工操作，用于排查"按了快捷键没反应"这类问题。
    /// </summary>
    private async void RunSelfTest()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        try
        {
            LogStartupDiagnostics();

            // ① 截图窗口可见性（之前 WindowState=Maximized 会让窗口整窗不可见）
            var win = new ScreenCaptureWindow();
            win.Show();
            await Task.Delay(900);

            Log.Information(
                "自检·截图窗口：IsVisible={Visible} ActualSize={W}x{H} 位置=({L},{T}) 虚拟屏幕={VW}x{VH}",
                win.IsVisible, win.ActualWidth, win.ActualHeight, win.Left, win.Top,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);

            win.Close();
            await Task.Delay(250);

            // ② 截一张固定区域并识别，验证截图与 OCR 本身可用
            var region = new ScreenRegion(0, 0, 1000, 500);
            var outcome = await _provider!.GetRequiredService<ImageTextService>()
                .RecognizeAsync(region);

            Log.Information(
                "自检·识别：Success={Ok} Reason={Reason} 文本长度={Len} 文本预览={Preview}",
                outcome.Success, outcome.Reason, outcome.Text?.Length ?? 0,
                outcome.Text is null
                    ? "(null)"
                    : (outcome.Text.Length <= 60 ? outcome.Text : outcome.Text[..60] + "…"));

            if (!outcome.Success)
                Log.Warning("自检·提示：{Hint}", outcome.Hint);

            // ③ 主窗口各页面能否正常创建（验证 XAML 资源键、控件加载）
            var mainWindow = _provider!.GetRequiredService<MainWindow>();
            mainWindow.Show();
            await Task.Delay(600);

            foreach (var key in new[] { "general", "popup", "model", "dict", "hotkey", "history", "help" })
            {
                mainWindow.ShowPage(key);
                await Task.Delay(200);
            }

            Log.Information("自检·主窗口与七个页面：IsVisible={Visible}", mainWindow.IsVisible);
            mainWindow.Close();
            await Task.Delay(200);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "自检过程异常");
        }
        finally
        {
            Log.Information("========== 自检结束 ==========");
            LogService.Shutdown();
            Shutdown();
        }
    }

    /// <summary>
    /// UI 自检：把结果弹窗（含 Markdown 内容 / 失败提示两种形态）渲染成 PNG，
    /// 用于在没有人工看屏的情况下检查圆角、顶栏、按钮布局、Markdown 排版。
    /// 用法：EntryLens.exe --uitest   输出到 %LocalAppData%\EntryLens\uitest-*.png
    /// </summary>
    private async void RunUiTest()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        try
        {
            LogStartupDiagnostics();

            // ① 全透明截图框选窗：确认「窗口可见 + 能命中鼠标」——全透明窗口如果 HitTest 为空，
            //    说明鼠标穿透了，框选会完全没反应，这是最需要自动化验证的一点。
            var capture = new ScreenCaptureWindow();
            capture.Show();
            await Task.Delay(500);

            // 顶部提示条：0.9.3 恢复的可视提示，确认它真的可见、位置在光标所在屏顶部
            Log.Information("UI 自检·截图提示条：可见={Visible} 位置=({L:F0},{T:F0}) 主文案={Main} 副文案={Sub}",
                capture.HintBar.Visibility, capture.HintBar.Margin.Left, capture.HintBar.Margin.Top,
                capture.HintMainText.Text, capture.HintSubText.Text);
            RenderWindowToPng(capture, "uitest-capture-hint.png");

            var center = new Point(capture.ActualWidth / 2, capture.ActualHeight / 2);
            var hit = System.Windows.Media.VisualTreeHelper.HitTest(capture, center);

            // WPF 命中是进程内测试，穿透是 Windows 分层窗口按像素 alpha 判定的，
            // 所以还要用 WindowFromPoint 做一次 OS 级验证（alpha=0 时这里会返回下层窗口）。
            var screenPoint = capture.PointToScreen(center);
            var osHit = WindowFromPoint(new POINT { X = (int)screenPoint.X, Y = (int)screenPoint.Y });
            var osRoot = GetAncestor(osHit, GA_ROOT);
            var self = new System.Windows.Interop.WindowInteropHelper(capture).Handle;

            Log.Information(
                "UI 自检·截图窗口：IsVisible={Visible} 背景={Bg} 光标={Cursor} WPF命中={Hit} " +
                "OS命中HWND=0x{Os:X} 本窗HWND=0x{Self:X} 可点击={Clickable}",
                capture.IsVisible, capture.Background, capture.Cursor,
                hit?.VisualHit?.GetType().Name ?? "null",
                osRoot, self, osRoot == self);

            // OS 命中只能证明"消息会进来"，再往窗口里 Post 一组按下/移动/抬起消息，
            // 验证整条「按下 → 拖动 → 抬手出选区」链路真的能跑（不移动真实鼠标）。
            var captured = new TaskCompletionSource<ScreenRegion?>();
            capture.Captured += region => captured.TrySetResult(region);
            capture.Closed += (_, _) => captured.TrySetResult(null);

            PostMessage(self, WM_LBUTTONDOWN, 1, MakeLParam(300, 300));
            await Task.Delay(80);
            PostMessage(self, WM_MOUSEMOVE, 1, MakeLParam(800, 600));
            await Task.Delay(80);
            PostMessage(self, WM_LBUTTONUP, 0, MakeLParam(800, 600));

            var done = await Task.WhenAny(captured.Task, Task.Delay(3000));
            var region = done == captured.Task ? captured.Task.Result : null;
            Log.Information("UI 自检·模拟框选：捕获={Ok} 区域={Region}",
                region is not null,
                region is null ? "null（消息链路没走通）" : $"({region.Left},{region.Top})-({region.Right},{region.Bottom})");

            // 正常路径下窗口已自行关闭；兜底关一次（已关闭时 Close 是空操作）
            try
            {
                if (capture.IsVisible)
                    capture.Close();
            }
            catch
            {
                // 忽略
            }
            await Task.Delay(200);

            var popup = _provider!.GetRequiredService<ResultPopupWindow>();

            // ② 弹窗定位：先取系统真实工作区（验证 GetMonitorInfo 真的成功，而不是全 0），
            //    再验证四个边缘场景下整窗都在工作区内（尤其上边缘不能把顶栏顶出屏幕）
            var (waLeft, waTop, waRight, waBottom, waScale, waSource) =
                ResultPopupWindow.GetWorkAreaAndScale(10, 10);

            Log.Information(
                "UI 自检·真实工作区：({L},{T})-({R},{B}) scale={S:F2} 来源={Src}",
                waLeft, waTop, waRight, waBottom, waScale, waSource);

            var popupW = popup.Width;
            var popupH = popup.Height;
            var cases = new (string Name, int X, int Y)[]
            {
                ("左上角", waLeft + 10, waTop + 10),
                ("上边缘中间", (waLeft + waRight) / 2, waTop + 2),
                ("右上角", waRight - 10, waTop + 10),
                ("左下角", waLeft + 10, waBottom - 10),
                ("下边缘中间", (waLeft + waRight) / 2, waBottom - 2),
                ("右下角", waRight - 10, waBottom - 10),
            };

            var allInside = true;
            foreach (var c in cases)
            {
                var (l, t) = ResultPopupWindow.ComputePlacement(
                    c.X, c.Y, waLeft, waTop, waRight, waBottom, waScale, popupW, popupH);
                var inside = l * waScale >= waLeft && t * waScale >= waTop
                             && (l + popupW) * waScale <= waRight
                             && (t + popupH) * waScale <= waBottom;
                allInside &= inside;
                Log.Information("UI 自检·定位[{Name}] 光标=({X},{Y}) → 弹窗=({L:F0},{T:F0}) 在屏内={Inside}",
                    c.Name, c.X, c.Y, l, t, inside);
            }
            Log.Information("UI 自检·定位总判定：{Ok}", allInside);
            RenderPlacementDiagram(waLeft, waTop, waRight, waBottom, waScale, popupW, popupH);

            // 放大一点，一屏能看完示例内容
            popup.Width = 520;
            popup.Height = 520;

            popup.ClearAnswer();
            popup.SetSource("TCP 三次握手是什么？");
            popup.ShowAtCursor();
            await Task.Delay(500);

            const string sample =
                "# TCP 三次握手\n\n" +
                "**TCP**（Transmission Control Protocol，传输控制协议）是**面向连接**的可靠传输协议。\n\n" +
                "## 关键点\n\n" +
                "- **面向连接**：通信前先建立连接\n" +
                "- **可靠传输**：序号 + 确认 + 重传\n" +
                "- **流量控制**：滑动窗口\n\n" +
                "| 阶段 | 方向 | 说明 |\n" +
                "|---|---|---|\n" +
                "| 1 | SYN → | 客户端请求建立连接 |\n" +
                "| 2 | ← SYN + ACK | 服务端同意并回自己的序号 |\n" +
                "| 3 | ACK → | 客户端确认，连接建立 |\n\n" +
                "```csharp\n" +
                "using var client = new TcpClient();\n" +
                "await client.ConnectAsync(\"example.com\", 443);\n" +
                "```\n\n" +
                "> 提示：SYN 洪泛攻击就是利用第一次握手不完成来耗尽服务端半连接队列。\n";

            // 模拟流式逐段到达
            foreach (var chunk in SplitChunks(sample, 10))
            {
                popup.AppendAnswer(chunk);
                await Task.Delay(25);
            }

            await Task.Delay(900);   // 等去抖渲染跑完
            RenderWindowToPng(popup, "uitest-popup-markdown.png");

            // ②b 不自动跟随：答案超出窗口时，滚动条应停在开头（否则从头看不了）
            var (offset, scrollable) = popup.AnswerScrollState();
            Log.Information("UI 自检·不自动跟随：可滚动高度={Height:F0} 当前位置={Offset:F0}（期望高度>0 且位置=0）",
                scrollable, offset);

            // ③ 编辑入口：点原文框直接进入编辑（旧「编辑」按钮已移除）
            try
            {
                popup.EnterEditMode();
                await Task.Delay(200);
                Log.Information("UI 自检·点原文编辑：编辑框={Editor} 文本={Text}",
                    popup.SourceEditor.Visibility, popup.SourceEditor.Text);
                popup.ExitEditMode();
                await Task.Delay(200);
                Log.Information("UI 自检·退出编辑：编辑框={Editor} 原文={Source}",
                    popup.SourceEditor.Visibility, popup.SourceText.Visibility);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "UI 自检·编辑入口检查失败");
            }

            // ④ 复制链路：点一下「复制」按钮，再从剪贴板读回验证（后台写剪贴板 + 重试逻辑）
            try
            {
                popup.CopyBtn.RaiseEvent(
                    new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                await Task.Delay(900);

                var copied = System.Windows.Clipboard.GetText();
                var preview = copied is { Length: > 40 } ? copied[..40] + "…" : copied;
                Log.Information("UI 自检·复制：剪贴板读回 {Len} 字 预览={Preview}",
                    copied?.Length ?? 0, preview);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "UI 自检·复制：从剪贴板读回失败");
            }

            // ④ ShowAt 实测：给一个远离光标的锚点，确认真正走 GetMonitorInfo + 夹取逻辑
            popup.ShowAt(400, 250);
            await Task.Delay(300);
            Log.Information("UI 自检·ShowAt(400,250) → 窗口 Left={L:F0} Top={T:F0}（期望约 418,268）",
                popup.Left, popup.Top);

            // ④ 诊断日志导出（脱敏配置 + 日志打包）
            try
            {
                var diagnostics = _provider!.GetRequiredService<DiagnosticsService>();
                var zip = diagnostics.Export();
                int count;
                string names;
                long sizeKb;
                using (var archive = System.IO.Compression.ZipFile.OpenRead(zip))
                {
                    count = archive.Entries.Count;
                    names = string.Join(", ", archive.Entries.Select(e => e.FullName));
                }
                sizeKb = new System.IO.FileInfo(zip).Length / 1024;
                Log.Information("UI 自检·诊断导出：{Zip}（{Size}KB，{Count} 项：{Names}）",
                    System.IO.Path.GetFileName(zip), sizeKb, count, names);
                System.IO.File.Delete(zip);   // 测试产物不留在桌面
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "UI 自检·诊断日志导出失败");
            }

            // ⑤ 首次运行：没有 Key 时主界面应直接停在「模型」页
            try
            {
                var main = _provider!.GetRequiredService<MainWindow>();
                Log.Information("UI 自检·主窗口：Title={Title} 默认页={Page}",
                    main.Title, main.CurrentPageKey);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "UI 自检·主窗口检查失败");
            }

            // ⑥ 弹窗嵌套栈：3 层叠加 → 选区读取 → 点外部逐层关闭
            try
            {
                var stack = _provider!.GetRequiredService<ResultPopupStack>();
                var anchorX = 500;
                var anchorY = 380;

                var p1 = stack.Create("第一层");
                p1.AppendAnswer("第一层回答");
                stack.Show(p1, anchorX, anchorY);
                await Task.Delay(250);

                var p2 = stack.Create("第二层");
                p2.AppendAnswer("第二层回答");
                stack.Show(p2, anchorX, anchorY);
                await Task.Delay(250);

                var p3 = stack.Create("第三层");
                p3.AppendAnswer("第三层回答");
                stack.Show(p3, anchorX, anchorY);
                await Task.Delay(350);

                Log.Information("UI 自检·弹窗栈：层数={Count} 位置=({L1:F0},{T1:F0}) ({L2:F0},{T2:F0}) ({L3:F0},{T3:F0})",
                    stack.Windows.Count,
                    p1.Left, p1.Top, p2.Left, p2.Top, p3.Left, p3.Top);

                // 在最上层全部选中，验证"弹窗选区作为下一次查询词"
                if (p3.AnswerViewer.Document is { } doc)
                    p3.AnswerViewer.Selection.Select(doc.ContentStart, doc.ContentEnd);
                await Task.Delay(150);
                Log.Information("UI 自检·弹窗栈选区：{Text}", stack.TryGetSelectedText() ?? "(空)");

                // 弹窗默认不再「点外部关闭」，只能显式关：自检也必须主动关，
                // 否则留下的层会一直压在最前面，挡住后面主窗口的截图
                stack.CloseWindow(p3);
                await Task.Delay(250);
                Log.Information("UI 自检·关闭一层后剩余={Count}", stack.Windows.Count);

                if (stack.Top is { } top2)
                {
                    stack.CloseWindow(top2);
                    await Task.Delay(250);
                }
                Log.Information("UI 自检·关闭两层后剩余={Count}", stack.Windows.Count);

                if (stack.Top is { } top1)
                {
                    stack.CloseWindow(top1);
                    await Task.Delay(250);
                }
                Log.Information("UI 自检·关闭三层后剩余={Count}", stack.Windows.Count);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "UI 自检·弹窗栈失败");
            }

            // 默认尺寸（用户日常看到的 460×330）再渲一张，确认顶栏按钮不挤、圆角不破
            popup.Width = 460;
            popup.Height = 330;
            await Task.Delay(350);
            RenderWindowToPng(popup, "uitest-popup-default.png");

            // 词典命中形态：顶栏出现「本地词典」标签，第一个按钮变成「问问 AI」
            try
            {
                popup.ClearAnswer();
                popup.SetSource("putaway");
                popup.SetAnswerSource(AnswerSource.Dictionary);
                popup.AppendAnswer("**putaway**  /ˈpʊtəweɪ/\n\nn. 上架（把收货的商品放到储位）\n");
                popup.FinishAnswer();
                await Task.Delay(300);
                RenderWindowToPng(popup, "uitest-popup-dictionary.png");
                Log.Information("UI 自检·词典来源形态已渲染：uitest-popup-dictionary.png");

                // 展开说明：问号点开是「当前为词典搜索结果」，感叹号点开是免责声明。
                // 这两句是免责声明的落点，必须亲眼看过排版有没有挤到正文。
                popup.ToggleSourceNoteForTest();
                await Task.Delay(260);
                RenderWindowToPng(popup, "uitest-popup-note-dictionary.png");
                popup.ToggleSourceNoteForTest();
                Log.Information("UI 自检·词典说明面板已渲染：uitest-popup-note-dictionary.png");
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "UI 自检·词典来源形态渲染失败");
            }

            // 同窗追问形态：追问接在原回答后面 + 输入框展开
            try
            {
                popup.ClearAnswer();
                popup.SetSource("backpressure");
                popup.SetAnswerSource(AnswerSource.Ai);

                // AI 形态的说明面板（免责声明）：和词典那条不是同一句话，得单独看一张
                popup.ToggleSourceNoteForTest();
                await Task.Delay(200);
                RenderWindowToPng(popup, "uitest-popup-note-ai.png");
                popup.ToggleSourceNoteForTest();

                popup.AppendAnswer("**背压**：下游处理不过来时，向上游传递压力，让它放慢生产速度。\n");
                popup.FinishAnswer();
                await Task.Delay(220);

                popup.BeginFollowUp("它和限流有什么区别？");
                popup.AppendAnswer("限流是主动拒绝请求，背压是通知上游减速——前者丢请求，后者不丢。\n");
                popup.FinishAnswer();
                await Task.Delay(220);

                popup.EnterFollowUpMode();
                await Task.Delay(350);
                RenderWindowToPng(popup, "uitest-popup-followup.png");
                popup.ExitFollowUpMode();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "UI 自检·追问形态渲染失败");
            }

            // 失败提示形态
            popup.ClearAnswer();
            popup.ShowNotice("截图文字识别 · 失败",
                "没有识别到文字。\n\n" +
                "可能是区域里没有文字、文字太模糊或字号太小。请放大画面后重新框选。");
            await Task.Delay(400);
            RenderWindowToPng(popup, "uitest-popup-notice.png");

            popup.Close();

            // ⑦ 点击弹窗外部：默认不再自动关闭，这里验证「没被关掉」，然后主动收拾
            try
            {
                var awayStack = _provider!.GetRequiredService<ResultPopupStack>();
                var away = awayStack.Create("点击外部关闭检查");
                away.SetSource("默认点外部不关闭");
                awayStack.Show(away, 640, 420);
                await Task.Delay(400);

                // 点屏幕左上角的空白桌面（远离弹窗与主窗口）
                SendMouseMove(12, 12);
                await Task.Delay(90);
                SendMouseButton(down: true);
                await Task.Delay(60);
                SendMouseButton(down: false);
                await Task.Delay(450);

                Log.Information("UI 自检·点击外部关闭（默认关）：{Result}（期望未被关闭）",
                    away.IsClosed ? "被关闭" : "未生效");

                // 它不会自己走，必须显式关，否则后面截主页时一直挡在最前面
                awayStack.CloseWindow(away);
                await Task.Delay(250);
                Log.Information("UI 自检·主动关闭后剩余={Count}", awayStack.Windows.Count);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "UI 自检·点击外部关闭检查失败");
            }

            // ⑦ Alt 组合键注册回归检查（0.9.3 修复"快捷键无法识别 Alt"）
            try
            {
                var hotKey = _provider!.GetRequiredService<HotKeyService>();
                var altOk = hotKey.TryRegister(1u | 2u, 0x51, out var altErr);   // Ctrl+Alt+Q
                Log.Information("UI 自检·Alt 组合键注册：{Ok} 描述={Desc} 错误={Err}",
                    altOk, HotKeyService.Describe(1u | 2u, 0x51), altErr ?? "(无)");
                hotKey.Unregister();

                // WPF 在 Alt 按下时给出 Key.System + SystemKey，直接调用捕获逻辑验证换算结果
                var altCapture = HotKeyCaptureLogic.TryCapture(
                    System.Windows.Input.Key.System, System.Windows.Input.Key.Q,
                    System.Windows.Input.ModifierKeys.None, out var altMods, out var altVk);
                var combo = HotKeyCaptureLogic.TryCapture(
                    System.Windows.Input.Key.F8, System.Windows.Input.Key.None,
                    System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift,
                    out var comboMods, out var comboVk);
                var modifierOnly = HotKeyCaptureLogic.TryCapture(
                    System.Windows.Input.Key.System, System.Windows.Input.Key.LeftAlt,
                    System.Windows.Input.ModifierKeys.Alt, out _, out _);

                Log.Information(
                    "UI 自检·快捷键捕获：Alt+Q={A} → mods={AM} vk=0x{AV:X2}（{ADesc}）；" +
                    "Ctrl+Shift+F8={C} → mods={CM} vk=0x{CV:X2}（{CDesc}）；纯 Alt 拒绝={M}",
                    altCapture, altMods, altVk,
                    DescribeCapture(altCapture, altMods, altVk),
                    combo, comboMods, comboVk,
                    DescribeCapture(combo, comboMods, comboVk),
                    !modifierOnly);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "UI 自检·Alt 组合键注册检查失败");
            }

            // ⑧ 主窗口外观：一体化导航界面的六个页面各渲染一张
            try
            {
                var main = _provider!.GetRequiredService<MainWindow>();
                main.Show();
                await Task.Delay(700);

                // Mica 是系统合成器画的，RenderTargetBitmap 拍不到，会渲染成纯黑；
                // 截图验证排版时临时换成不透明底色，拍完还原。
                main.WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.None;
                main.Background = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0xF3, 0xF3, 0xF3));
                await Task.Delay(300);

                Log.Information("UI 自检·主窗口：Title={Title} 图标={Icon} 尺寸={W}x{H}",
                    main.Title, main.Icon, main.ActualWidth, main.ActualHeight);

                // 分割条命中探测：确认 7px 拖拽热区有没有被别的元素盖住
                foreach (var probeX in new[] { 228.0, 232.0, 235.0, 238.0 })
                {
                    var probeHit = main.InputHitTest(new System.Windows.Point(probeX, 300));
                    var chain = new List<string>();
                    var cur = probeHit as System.Windows.DependencyObject;
                    while (cur is not null && chain.Count < 6)
                    {
                        chain.Add(cur is System.Windows.FrameworkElement fe && !string.IsNullOrEmpty(fe.Name)
                            ? $"{cur.GetType().Name}#{fe.Name}"
                            : cur.GetType().Name);
                        cur = System.Windows.Media.VisualTreeHelper.GetParent(cur);
                    }
                    Log.Information("UI 自检·命中 X={X} → {Chain}", probeX, string.Join(" < ", chain));
                }

                // 分割线要贴在两侧底色的交界处（左栏宽度），偏右就会看出「线在缝右边」
                if (main.NavDivider.TransformToAncestor(main) is { } dividerTransform)
                {
                    var dividerX = dividerTransform
                        .Transform(new System.Windows.Point(0, 0)).X;
                    Log.Information("UI 自检·分割线 X={X:F1}，标签栏宽度={W:F1}（应相等）",
                        dividerX, main.NavColumn.ActualWidth);
                }

                // 真实拖动分割条：模拟鼠标按下→移动→松开，确认宽度真的变了且写进配置
                await CheckSplitterDragAsync(main);

                // 更新提示弹窗只在自动更新关掉时出现，平时看不到，浅色深色各留一张回归图
                try
                {
                    // 说明取自 dist\RELEASE-<当前版本>.md —— 与真实发版同一份。
                    // 在自检里另抄一遍，抄的那份迟早和真文案错开，而这张图正是用来回归真实排版的。
                    var ver = typeof(App).Assembly.GetName().Version ?? new Version(1, 0, 0);
                    var newVer = $"{ver.Major}.{ver.Minor}.{ver.Build}";
                    var oldVer = $"{ver.Major}.{ver.Minor}.{Math.Max(ver.Build - 1, 0)}";
                    var notesPath = Path.GetFullPath(Path.Combine(
                        AppContext.BaseDirectory, "..", "dist", $"RELEASE-{newVer}.md"));

                    string notes;
                    if (File.Exists(notesPath))
                    {
                        notes = File.ReadAllText(notesPath);
                    }
                    else
                    {
                        Log.Warning("UI 自检·未找到 {Path}，更新弹窗改用占位文本", notesPath);
                        notes = $"## {newVer}\n\n### 调整\n\n- 未找到 {notesPath}。";
                    }

                    await ShotUpdateDialogAsync(oldVer, newVer, notes, 0xF3F3F3, "uitest-update-dialog.png");

                    // 深色单拍一张：说明区曾出现黑字压黑底，靠这张图回归
                    var previous = Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme();
                    Wpf.Ui.Appearance.ApplicationThemeManager.Apply(
                        Wpf.Ui.Appearance.ApplicationTheme.Dark);
                    await ShotUpdateDialogAsync(oldVer, newVer, notes, 0x202020, "uitest-update-dialog-dark.png");
                    Wpf.Ui.Appearance.ApplicationThemeManager.Apply(previous);

                    Log.Information("UI 自检·更新提示弹窗已渲染：浅色 + 深色");
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "UI 自检·更新提示弹窗渲染失败");
                }

                var pages = new (string Key, string File)[]
                {
                    ("general", "uitest-page-general.png"),
                    ("popup",   "uitest-page-popup.png"),
                    ("model",   "uitest-page-model.png"),
                    ("dict",    "uitest-page-dict.png"),
                    ("hotkey",  "uitest-page-hotkey.png"),
                    ("history", "uitest-page-history.png"),
                    ("help",    "uitest-page-help.png"),
                };

                // 造一条带特殊标记的临时历史，好验证详情区排版；渲染完立刻删掉
                var history = _provider!.GetRequiredService<HistoryService>();
                // 再来一条长查询（多行报错）：历史页的「一行省略 / 展开可滚」要有数据才拍得出来
                history.Add(
                    "__uitest_demo__ System.NullReferenceException: Object reference not set to an instance of an object.\n" +
                    "   at EntryLens.CaptureCoordinator.CaptureAsync() in Services\\CaptureCoordinator.cs:line 142\n" +
                    "   at EntryLens.MainWindow.OnHotKeyPressed(Object sender, HotKeyEventArgs e)",
                    "**空引用**：某个对象还没初始化就被解引用了。",
                    "Uia",
                    "devenv");
                history.Add(
                    "__uitest_demo__ serendipity",
                    "**serendipity**\n\n" +
                    "意外发现美好事物的能力；机缘巧合。\n\n" +
                    "- 词源：18 世纪由 Horace Walpole 造词\n" +
                    "- 例句：Finding this cafe was pure serendipity.\n\n" +
                    "| 词性 | 含义 |\n| --- | --- |\n| 名词 | 意外的幸运 |",
                    "Uia",
                    "chrome");

                var demoEntry = history.Search("__uitest_demo__").FirstOrDefault();

                foreach (var (key, file) in pages)
                {
                    main.ShowPage(key);
                    await Task.Delay(350);

                    // debug 版没有 Update.exe，更新组默认整块藏起来；
                    // 这里摆成安装版的样子，否则回归图永远看不到这一块
                    if (key == "general" && main.PageHost.Content is Views.GeneralPage generalPage)
                    {
                        // 先留一张绿色包的真身：更新组不能整块消失，得能看到「装安装版后可用」
                        RenderWindowToPng(main, file.Replace(".png", "-portable.png"));

                        generalPage.ShowUpdateSectionForTest();

                        // 刚从 Collapsed 变可见，开关的视觉状态要等一轮布局才跟得上
                        await Task.Delay(150);
                    }

                    // 历史页选中第一条再拍：选中态要被看见（早先踩过「选中色比悬停还淡」）
                    if (key == "history" && main.PageHost.Content is Views.HistoryPage historyPage)
                    {
                        historyPage.SelectFirstForTest();
                        await Task.Delay(200);
                    }

                    // 历史页里若有长查询词（多行报错那种），再拍两张：默认省略态与展开态，
                    // 验证「一行省略」和「展开后限高可滚、答案区还有地方」这两件事
                    if (key == "history" && main.PageHost.Content is Views.HistoryPage longQueryPage &&
                        longQueryPage.SelectLongQueryForTest(expand: false))
                    {
                        await Task.Delay(250);
                        RenderWindowToPng(main, file.Replace(".png", "-long.png"));

                        longQueryPage.SelectLongQueryForTest(expand: true);
                        await Task.Delay(250);
                        RenderWindowToPng(main, file.Replace(".png", "-expanded.png"));
                        Log.Information("UI 自检·长查询两种形态已渲染：{File}", file);

                        longQueryPage.SelectFirstForTest();
                        await Task.Delay(150);
                    }

                    RenderWindowToPng(main, file);
                    Log.Information("UI 自检·页面已渲染：{Key} → {File}", key, file);

                    // 常规/模型/帮助页比一屏高：再拍一张滚到底的，省得每次改底部都要手点着看
                    if (key is "general" or "model" or "help" && ScrollPageToEnd(main.PageHost.Content as DependencyObject))
                    {
                        await Task.Delay(250);
                        RenderWindowToPng(main, file.Replace(".png", "-bottom.png"));
                        Log.Information("UI 自检·页面底部已渲染：{Key} → {File}", key, file);
                    }

                    // 模型页比窗口高，末尾的「截图识别」单独拍一张，别让回归图漏掉它
                    if (key == "model" && FindScrollViewer(main.PageHost.Content as System.Windows.DependencyObject) is { } pageScroll)
                    {
                        pageScroll.ScrollToEnd();
                        await Task.Delay(300);
                        RenderWindowToPng(main, "uitest-page-model-bottom.png");
                        pageScroll.ScrollToTop();
                        await Task.Delay(200);
                    }

                    // 「接口地址」展开态单独拍一张：这个面板平时是收起的，回归图里容易漏
                    if (key == "model" && main.PageHost.Content is Views.ModelPage modelPage &&
                        modelPage.FindName("AdvancedBtn") is System.Windows.Controls.Button advancedBtn)
                    {
                        advancedBtn.RaiseEvent(new RoutedEventArgs(
                            System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        await Task.Delay(250);
                        RenderWindowToPng(main, "uitest-page-model-advanced.png");
                        Log.Information("UI 自检·接口地址面板：{State}",
                            (modelPage.FindName("AdvancedPanel") as FrameworkElement)?.Visibility.ToString());

                        advancedBtn.RaiseEvent(new RoutedEventArgs(
                            System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        await Task.Delay(150);
                    }

                    // 服务商切换：地址、模型、Key 三者要一起动，切回来 Key 不能丢
                    if (key == "model")
                    {
                        await CheckProviderSwitchAsync(main);
                        await Task.Delay(200);
                        await CheckFreeTierUiAsync(main);
                    }
                }

                // 宽窗口自适应：拉宽后设置卡片要跟着贴到右边界，不能留一片死白
                try
                {
                    var oldWidth = main.Width;
                    main.Width = 1180;
                    main.ShowPage("general");
                    await Task.Delay(500);
                    RenderWindowToPng(main, "uitest-page-general-wide.png");
                    main.Width = oldWidth;
                    await Task.Delay(200);
                    Log.Information("UI 自检·宽窗口已渲染：uitest-page-general-wide.png");
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "UI 自检·宽窗口渲染失败");
                }

                // Markdown 主题预览：展开「查询页」的预览面板再拍一张，
                // 用来确认 css 解析结果真的落到样式上（颜色/字体/代码块/表格都要看得到差别）
                try
                {
                    main.ShowPage("popup");
                    await Task.Delay(300);

                    if (main.PageHost.Content is Views.PopupPage popupPage)
                    {
                        popupPage.TogglePreviewForTest();
                        await Task.Delay(600);
                        main.PageHost.UpdateLayout();
                        await Task.Delay(200);
                        RenderWindowToPng(main, "uitest-page-popup-preview.png");
                        Log.Information("UI 自检·主题预览已渲染：uitest-page-popup-preview.png");
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "UI 自检·主题预览渲染失败");
                }

                // 还原真实 Mica 底色，按屏幕像素实拍一张 —— RenderTargetBitmap 拍不到
                // 系统合成器绘制的 Mica，必须实拍才能确认标题在真实背景上看得清。
                main.ShowPage("general");
                main.WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica;
                main.Background = System.Windows.Media.Brushes.Transparent;
                main.Activate();
                await Task.Delay(800);

                try
                {
                    var tl = main.PointToScreen(new System.Windows.Point(0, 0));
                    var br = main.PointToScreen(new System.Windows.Point(
                        main.ActualWidth, main.ActualHeight));

                    var shot = ScreenCapture.CaptureRegion(new ScreenRegion(
                        (int)tl.X, (int)tl.Y, (int)br.X, (int)br.Y));

                    var shotDir = AppPaths.TestOutput;
                    System.IO.Directory.CreateDirectory(shotDir);
                    var shotPath = System.IO.Path.Combine(shotDir, "uitest-real-window.png");

                    System.IO.File.WriteAllBytes(shotPath,
                        EntryLens.Services.Ocr.OcrImageUtil.ToPngBytes(shot));
                    Log.Information("UI 自检·真实窗口实拍（Mica）：{Path}", shotPath);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "UI 自检·实拍窗口失败");
                }

                // 深色主题：逐页拍一遍，确认没有「浅色主题的灰字埋进深色背景」
                try
                {
                    main.WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.None;
                    main.Background = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(0x20, 0x20, 0x20));
                    Wpf.Ui.Appearance.ApplicationThemeManager.Apply(
                        Wpf.Ui.Appearance.ApplicationTheme.Dark);
                    await Task.Delay(500);

                    foreach (var (key, _) in pages)
                    {
                        main.ShowPage(key);
                        await Task.Delay(300);

                        if (key == "history" && main.PageHost.Content is Views.HistoryPage darkHistory)
                        {
                            darkHistory.SelectFirstForTest();
                            await Task.Delay(200);
                        }

                        if (key == "model" && FindScrollViewer(main.PageHost.Content as System.Windows.DependencyObject) is { } darkScroll)
                        {
                            darkScroll.ScrollToEnd();
                            await Task.Delay(300);
                            RenderWindowToPng(main, "uitest-page-model-bottom-dark.png");
                            darkScroll.ScrollToTop();
                            await Task.Delay(200);
                        }

                        RenderWindowToPng(main, $"uitest-page-{key}-dark.png");
                        Log.Information("UI 自检·深色页面已渲染：{Key}", key);
                    }

                    Wpf.Ui.Appearance.ApplicationThemeManager.Apply(
                        Wpf.Ui.Appearance.ApplicationTheme.Light);
                    main.WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica;
                    main.Background = System.Windows.Media.Brushes.Transparent;
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "UI 自检·深色主题渲染失败");
                }

                // 深色那轮要拍到真实答案，临时记录得留着；到这里才能清。
                // 长查询那条也是同一标记插的，只删第一条会留在用户的列表里。
                foreach (var demo in history.Search("__uitest_demo__"))
                    history.Delete(demo.Id);

                main.ShowPage("general");
                main.Hide();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "UI 自检·主窗口页面渲染失败");
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "UI 自检过程异常");
        }
        finally
        {
            Log.Information("========== UI 自检结束 ==========");
            LogService.Shutdown();
            Shutdown();
        }
    }

    /// <summary>
    /// 性能自检：模拟一次流式回答，量「弹窗创建 / 显示 / 每次重排 / UI 线程停顿」。
    /// 用来定位「按快捷键后短时间卡顿」，不依赖人工看屏。
    /// 用法：EntryLens.exe --perftest
    /// </summary>
    private async void RunPerfTest(int sampleMultiplier = 1)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        try
        {
            LogStartupDiagnostics();

            var stack = _provider!.GetRequiredService<ResultPopupStack>();
            var sample = string.Concat(Enumerable.Repeat(PerfSampleAnswer(), sampleMultiplier));
            var chunks = PerfSplitChunks(sample, 18).ToList();

            // 先跑一次预热，模拟"启动后空闲时已经热过"的真实状态
            _provider!.GetRequiredService<ResultPopupWindow>().Prewarm();
            Log.Information("性能自检·预热完成");

            for (var round = 1; round <= 3; round++)
            {
                ResultPopupWindow.ResetPerfCounters();
                var stall = new UiStallMonitor(Dispatcher);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var cpuBefore = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;

                var popup = stack.Create("perftest");
                var createMs = clock.Elapsed.TotalMilliseconds;

                stack.Show(popup, 500, 400);
                var showMs = clock.Elapsed.TotalMilliseconds - createMs;

                // 假装 SSE 每 25ms 推一块（比真实网络更快，压力更大一点）
                foreach (var chunk in chunks)
                {
                    popup.AppendAnswer(chunk);
                    await Task.Delay(25);
                }

                var cpuDuringStream = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime - cpuBefore;
                var streamWall = clock.Elapsed.TotalMilliseconds - showMs - createMs;

                await Task.Delay(600);
                popup.FinishAnswer();
                stall.Stop();

                var totalMs = clock.Elapsed.TotalMilliseconds;
                Log.Information(
                    "性能自检·第 {Round} 轮：创建={Create:F0}ms 显示={Show:F0}ms 块={Chunks} 字符={Len} " +
                    "重排{Renders}次 合计={RenderTotal:F0}ms 单次最大={RenderMax:F0}ms " +
                    "UI停顿最大={Stall:F0}ms 超120ms={Stalls}次 全程={Total:F0}ms",
                    round, createMs, showMs, chunks.Count, sample.Length,
                    ResultPopupWindow.PerfRenderCount, ResultPopupWindow.PerfRenderMsTotal,
                    ResultPopupWindow.PerfRenderMsMax, stall.MaxLateness, stall.StallCount, totalMs);

                Log.Information("性能自检·第 {Round} 轮·每次重排耗时(ms)：{Series}",
                    round, string.Join(", ", ResultPopupWindow.PerfRenderMs.Select(v => v.ToString("F0"))));

                Log.Information("性能自检·第 {Round} 轮·流式期间 CPU={Cpu:F0}ms / 墙钟={Wall:F0}ms（CPU 占比 {Ratio:P0}）",
                    round, cpuDuringStream.TotalMilliseconds, streamWall,
                    streamWall > 0 ? cpuDuringStream.TotalMilliseconds / streamWall : 0);

                popup.Close();
                await Task.Delay(400);
            }

            stack.CloseAll();
            Log.Information("========== 性能自检结束 ==========");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "性能自检失败");
        }

        LogService.Shutdown();
        Shutdown();
    }

    /// <summary>
    /// 词典统计：历史里的真实查询 → 候选判定 → 词库命中，给出命中率与漏词清单。
    /// 不联网、不弹窗，跑完就退。
    /// </summary>
    private void RunDictionaryStats()
    {
        try
        {
            var dictionary = _provider!.GetRequiredService<LocalDictionaryService>();
            var settings = _provider!.GetRequiredService<AppSettings>();

            if (!dictionary.IsAvailable)
            {
                Log.Warning("词典统计：还没选词库文件（设置 → 词典），无从统计");
                LogService.Shutdown();
                Shutdown();
                return;
            }

            var report = DictionaryStats.Collect(dictionary, settings.UseLocalDictionary);
            var path = DictionaryStats.Write(report, out var text);

            Log.Information("========== 词典统计 ==========\n{Report}", text);

            if (path is not null)
                Log.Information("词典统计已写入：{Path}", path);
            else
                Log.Warning("词典统计文件写入失败（目录不可写？）");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "词典统计失败");
        }

        LogService.Shutdown();
        Shutdown();
    }

    /// <summary>模拟一段真实长度的回答（标题/列表/表格/代码都有，重排最费）</summary>
    private static string PerfSampleAnswer() =>
        "### serendipity\n\n" +
        "**音标** /ˌserənˈdɪpəti/ ｜ **词性** n. ｜ **常用度** 中频\n\n" +
        "意外发现美好事物的能力；机缘巧合。常用来形容「本来没在找，却意外碰上好东西」。\n\n" +
        "**词源**\n\n" +
        "1754 年由英国作家 Horace Walpole 在书信里造出，源自波斯童话《The Three Princes of Serendip》" +
        "（Serendip 是斯里兰卡的古称），书里三位王子总在旅途中意外发现宝物。\n\n" +
        "**常见搭配**\n\n" +
        "- `pure serendipity` 纯粹的巧合\n" +
        "- `a moment of serendipity` 机缘一刻\n" +
        "- `serendipity of discovery` 发现中的偶然性\n\n" +
        "**例句**\n\n" +
        "> Finding this little cafe on the way home was pure serendipity.\n" +
        "> 回家路上撞见这家小咖啡馆，纯属机缘巧合。\n\n" +
        "**近义词对比**\n\n" +
        "| 词 | 含义 | 语感 |\n| --- | --- | --- |\n" +
        "| serendipity | 意外的好运 | 偏褒义、书面 |\n| coincidence | 巧合 | 中性、可好可坏 |\n" +
        "| luck | 运气 | 最口语 |\n\n" +
        "**代码里的同名用法**\n\n" +
        "```csharp\n// 有些库把这名字用在「顺着数据意外找到线索」的 API 上\nvar hits = Search(query).Where(IsUnexpected);\n```\n\n" +
        "**记忆提示**：Serendip 是古斯里兰卡的名字，三位王子一路捡宝，于是「意外捡到好东西」就叫 serendipity。";

    /// <summary>把文本切成近似 SSE 的碎片（按字符切，不破坏 Markdown 语义也没关系，正好压测畸形输入）</summary>
    private static IEnumerable<string> PerfSplitChunks(string text, int size)
    {
        for (var i = 0; i < text.Length; i += size)
            yield return text.Substring(i, Math.Min(size, text.Length - i));
    }

    /// <summary>UI 线程停顿探测：每 50ms 一次心跳，实际迟到超过 120ms 就记一笔。</summary>
    private sealed class UiStallMonitor
    {
        private const int IntervalMs = 50;
        private const double ThresholdMs = 120;

        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private readonly DispatcherTimer _timer;
        private long _lastTick;

        public double MaxLateness { get; private set; }
        public int StallCount { get; private set; }

        public UiStallMonitor(System.Windows.Threading.Dispatcher dispatcher)
        {
            _timer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(IntervalMs),
                DispatcherPriority.Normal,
                (_, _) => Tick(),
                dispatcher);
            _timer.Start();
        }

        private void Tick()
        {
            var now = _clock.ElapsedMilliseconds;
            if (_lastTick > 0)
            {
                var late = now - _lastTick - IntervalMs;
                if (late > ThresholdMs)
                {
                    StallCount++;
                    MaxLateness = Math.Max(MaxLateness, late);
                }
            }
            _lastTick = now;
        }

        public void Stop() => _timer.Stop();
    }

    /// <summary>
    /// 生成"弹窗展开方向"示意图：把四个角上的光标位置和弹窗矩形画在同一张图上，
    /// 方便直观确认左上→右下、右上→左下、左下→右上、右下→左上的效果。
    /// </summary>
    private static void RenderPlacementDiagram(
        int workLeft, int workTop, int workRight, int workBottom,
        double dpiScale, double popupW, double popupH)
    {
        var workW = workRight - workLeft;
        var workH = workBottom - workTop;

        const double scale = 0.25;
        const double pad = 36;
        var width = (int)(workW * scale + pad * 2);
        var height = (int)(workH * scale + pad * 2);

        var cases = new (string Name, int X, int Y)[]
        {
            ("左上：弹窗在右下", workLeft + 10, workTop + 10),
            ("右上：弹窗在左下", workRight - 10, workTop + 10),
            ("左下：弹窗在右上", workLeft + 10, workBottom - 10),
            ("右下：弹窗在左上", workRight - 10, workBottom - 10),
        };

        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(
                new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0x1E, 0x1E, 0x1E)),
                null, new Rect(0, 0, width, height));

            dc.DrawRectangle(null,
                new System.Windows.Media.Pen(System.Windows.Media.Brushes.Gray, 1),
                new Rect(pad, pad, workW * scale, workH * scale));

            var popupFill = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromArgb(0x66, 0x3B, 0x82, 0xF6));
            var popupPen = new System.Windows.Media.Pen(
                System.Windows.Media.Brushes.DodgerBlue, 1);
            var labelTypeface = new System.Windows.Media.Typeface("Microsoft YaHei UI");

            foreach (var c in cases)
            {
                var (l, t) = ResultPopupWindow.ComputePlacement(
                    c.X, c.Y, workLeft, workTop, workRight, workBottom,
                    dpiScale, popupW, popupH);

                var px = pad + (l * dpiScale - workLeft) * scale;
                var py = pad + (t * dpiScale - workTop) * scale;
                var pw = popupW * dpiScale * scale;
                var ph = popupH * dpiScale * scale;

                dc.DrawRectangle(popupFill, popupPen, new Rect(px, py, pw, ph));

                dc.DrawEllipse(System.Windows.Media.Brushes.OrangeRed, null,
                    new Point(pad + (c.X - workLeft) * scale, pad + (c.Y - workTop) * scale),
                    4, 4);

                var label = new System.Windows.Media.FormattedText(
                    c.Name,
                    System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight,
                    labelTypeface, 12,
                    System.Windows.Media.Brushes.White,
                    96);

                var labelX = Math.Min(pad + (c.X - workLeft) * scale + 10, width - label.Width - 8);
                var labelY = c.Y < (workTop + workBottom) / 2
                    ? pad + (c.Y - workTop) * scale + 8
                    : pad + (c.Y - workTop) * scale - label.Height - 8;
                dc.DrawText(label, new Point(labelX, labelY));
            }
        }

        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var dir = AppPaths.TestOutput;
        System.IO.Directory.CreateDirectory(dir);

        var path = System.IO.Path.Combine(dir, "uitest-placement.png");
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = System.IO.File.Create(path);
        encoder.Save(stream);

        Log.Information("UI 自检·定位示意图：{Path}", path);
    }

    /// <summary>
    /// 端到端验证标签栏分割条：模拟「按下 → 拖动 → 松开」，比较拖动前后宽度。
    /// 只做命中测试看不出「点得中但拖不动」这类问题（鼠标事件被别处截走时就是这样）。
    /// </summary>
    private async Task CheckSplitterDragAsync(MainWindow main)
    {
        var settings = _provider!.GetRequiredService<AppSettings>();
        var before = main.NavColumn.ActualWidth;

        // 模拟输入在窗口刚显示时偶发丢事件（13:47 那次就白报了一次「拖不动」），
        // 失败时重试一次再下结论，避免自检自己误导自己。
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            if (await TrySplitterDragAsync(main, before, attempt))
            {
                // 复原，避免自检污染用户配置
                main.NavColumn.Width = new GridLength(before);
                settings.NavWidth = before;
                settings.Save();
                return;
            }
        }

        Log.Information("UI 自检·分割条拖动：{Before:F0} → 拖不动（重试后仍不动）", before);
    }

    /// <summary>试一次模拟拖动，返回宽度是否真的变了。</summary>
    private async Task<bool> TrySplitterDragAsync(MainWindow main, double before, int attempt)
    {
        var settings = _provider!.GetRequiredService<AppSettings>();
        var start = main.PointToScreen(new System.Windows.Point(before + 3, 320));

        try
        {
            main.Activate();
            await Task.Delay(300);
            Log.Information("UI 自检·拖动检查起点：IsActive={Active} 目标={X:F0},{Y:F0}",
                main.IsActive, start.X, start.Y);

            SendMouseMove(start.X, start.Y);
            await Task.Delay(150);
            PInvoke.GetCursorPos(out var cursor);
            Log.Information("UI 自检·光标实际位置={X},{Y} 分割条 IsMouseOver={Over}",
                cursor.X, cursor.Y, main.NavSplitter.IsMouseOver);

            SendMouseButton(down: true);
            await Task.Delay(80);
            Log.Information("UI 自检·按下后 IsMouseCaptured={Cap} 窗口位置={L},{T}",
                main.NavSplitter.IsMouseCaptured, main.Left, main.Top);

            for (var step = 1; step <= 6; step++)
            {
                await Task.Delay(60);
                SendMouseMove(start.X + step * 12, start.Y);
            }

            await Task.Delay(150);
            SendMouseButton(down: false);
            await Task.Delay(500);

            var after = main.NavColumn.ActualWidth;
            var moved = Math.Abs(after - before) > 8;

            Log.Information(
                "UI 自检·分割条拖动（第 {Attempt} 次）：{Before:F0} → {After:F0}，配置 NavWidth={Saved:F0} → {Result}",
                attempt, before, after, settings.NavWidth, moved ? "可拖动" : "拖不动");
            return moved;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "UI 自检·分割条拖动检查失败");
        }

        return false;
    }

    /// <summary>绝对坐标移动鼠标（0~65535 归一化）。</summary>
    private static void SendMouseMove(double x, double y)
    {
        var screenW = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN);
        var screenH = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSCREEN);

        var input = new INPUT { type = INPUT_TYPE.INPUT_MOUSE };
        input.Anonymous.mi.dx = (int)Math.Round(x * 65535.0 / Math.Max(1, screenW - 1));
        input.Anonymous.mi.dy = (int)Math.Round(y * 65535.0 / Math.Max(1, screenH - 1));
        input.Anonymous.mi.dwFlags =
            MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_ABSOLUTE;
        PInvoke.SendInput([input], Marshal.SizeOf<INPUT>());
    }

    private static void SendMouseButton(bool down)
    {
        var input = new INPUT { type = INPUT_TYPE.INPUT_MOUSE };
        input.Anonymous.mi.dwFlags = down
            ? MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTDOWN
            : MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTUP;
        PInvoke.SendInput([input], Marshal.SizeOf<INPUT>());
    }

    /// <summary>
    /// 切换一次服务商再切回来，验证「地址/模型跟着换、Key 各存各的」。
    /// 这三件事任何一件没联动，用户就会遇到「选了 Kimi 却打到 DeepSeek」这种怪事。
    /// </summary>
    /// <summary>
    /// 自检：切到有免费档的服务商拍「免费」标，再强制摆出没 Key 的引导卡拍免费额度链接行。
    /// 平时引导卡只在真的没 Key 时出现，不拍一张就等于这段排版没有回归图。
    /// </summary>
    private async Task CheckFreeTierUiAsync(MainWindow main)
    {
        try
        {
            var settings = _provider!.GetRequiredService<AppSettings>();
            var page = main.PageHost.Content as Views.ModelPage
                       ?? _provider.GetRequiredService<Views.ModelPage>();

            if (page.FindName("ProviderBox") is not System.Windows.Controls.ComboBox box ||
                page.FindName("FreeTierPanel") is not System.Windows.Controls.WrapPanel freePanel)
            {
                Log.Warning("UI 自检·免费额度：没找到服务商下拉或链接面板");
                return;
            }

            var beforeProvider = settings.ProviderId;
            var beforeEndpoint = settings.ApiEndpoint;
            var beforeModel = settings.TextModel;

            var zhipu = box.Items.Cast<ProviderPreset>().FirstOrDefault(p => p.Id == "zhipu");
            if (zhipu is not null)
            {
                box.SelectedItem = zhipu;
                await Task.Delay(250);
                Log.Information("UI 自检·免费档：切到 {Name}，引导卡链接 {Count} 个",
                    zhipu.Name, freePanel.Children.Count);
            }

            page.ToggleWelcomePreviewForTest(true);
            await Task.Delay(300);
            RenderWindowToPng(main, "uitest-page-model-welcome.png");
            Log.Information("UI 自检·没 Key 的引导卡已渲染：uitest-page-model-welcome.png");
            page.ToggleWelcomePreviewForTest(false);
            await Task.Delay(150);

            var back = box.Items.Cast<ProviderPreset>().FirstOrDefault(p => p.Id == beforeProvider);
            if (back is not null)
                box.SelectedItem = back;
            await Task.Delay(150);

            settings.ApiEndpoint = beforeEndpoint;
            settings.TextModel = beforeModel;
            settings.Save();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "UI 自检·免费额度引导渲染失败");
        }
    }

    private async Task CheckProviderSwitchAsync(MainWindow main)
    {
        try
        {
            var settings = _provider!.GetRequiredService<AppSettings>();
            // 页面是 Transient，从容器再取一个拿到的是没上屏的新实例，
            // 对它的下拉动手什么也验证不到 —— 必须用窗口里正在显示的那一个。
            var page = main.PageHost.Content as Views.ModelPage
                       ?? _provider.GetRequiredService<Views.ModelPage>();

            if (page.FindName("ProviderBox") is not System.Windows.Controls.ComboBox box)
            {
                Log.Warning("UI 自检·切换服务商：没找到服务商下拉");
                return;
            }

            var items = box.Items.Cast<ProviderPreset>().ToList();
            Log.Information("UI 自检·服务商数量：{Count}", items.Count);

            var beforeProvider = settings.ProviderId;
            var beforeEndpoint = settings.ApiEndpoint;
            var beforeModel = settings.TextModel;
            var beforeKey = settings.KeyFor(beforeProvider);

            var target = items.FirstOrDefault(p => p.Id == "moonshot");
            if (target is null)
            {
                Log.Warning("UI 自检·切换服务商：列表里没有 Kimi");
                return;
            }

            box.SelectedItem = target;
            await Task.Delay(150);

            var switched = settings.ProviderId == "moonshot"
                && settings.ApiEndpoint.Contains("moonshot.cn", StringComparison.OrdinalIgnoreCase)
                && settings.TextModel.StartsWith("kimi-", StringComparison.OrdinalIgnoreCase);

            Log.Information("UI 自检·切到 {To}：端点={Endpoint} 模型={Model} 联动正确={Ok}",
                target.Name, settings.ApiEndpoint, settings.TextModel, switched);

            // 下拉选中即存：选中项不能等到失焦才写盘
            if (page.FindName("ModelBox") is System.Windows.Controls.ComboBox modelBox &&
                modelBox.Items.Count > 1 &&
                modelBox.Items[1] is ModelPreset second)
            {
                modelBox.SelectedItem = second;
                await Task.Delay(200);

                Log.Information("UI 自检·下拉选模型：期望={Expected} 实际={Actual} 一致={Ok}",
                    second.Id, settings.TextModel, settings.TextModel == second.Id);
            }

            var back = items.FirstOrDefault(p => p.Id == beforeProvider);
            if (back is not null)
            {
                box.SelectedItem = back;
                await Task.Delay(150);
            }

            var restored = settings.ProviderId == beforeProvider
                && settings.KeyFor(beforeProvider) == beforeKey;

            Log.Information("UI 自检·切回 {Provider}：Key 保留={Ok} 端点={Endpoint}",
                beforeProvider, restored, settings.ApiEndpoint);

            // 测试走完把原来的端点与模型还回去，别让自检改掉开发机的配置
            settings.ApiEndpoint = beforeEndpoint;
            settings.TextModel = beforeModel;
            settings.Save();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "UI 自检·切换服务商失败");
        }
    }

    /// <summary>页面里有 ScrollViewer 就滚到底（验证长页面底部用），返回是否找到。</summary>
    private static bool ScrollPageToEnd(DependencyObject? root)
    {
        var viewer = FindDescendant<System.Windows.Controls.ScrollViewer>(root);
        if (viewer is null)
            return false;

        viewer.ScrollToEnd();
        return true;
    }

    private static T? FindDescendant<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root is null)
            return null;

        if (root is T hit)
            return hit;

        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindDescendant<T>(System.Windows.Media.VisualTreeHelper.GetChild(root, i));
            if (found is not null)
                return found;
        }

        return null;
    }

    /// <summary>
    /// 更新链路自测（<c>--updatetest</c>）：查一次、有就下载，只写日志不重启。
    /// 用 <c>ENTRYLENS_UPDATE_SOURCE</c> 指向本地 HTTP 源，免得为了验证去发一个真 Release。
    /// </summary>
    private static async Task RunUpdateTestAsync()
    {
        var service = new Services.UpdateService();
        Log.Information("更新自测：安装态={Installed} 当前版本={Version} 源={Source}",
            AppPaths.IsInstalled,
            service.CurrentVersion,
            service.SourceDescription);

        if (!service.CanUpdate)
        {
            Log.Warning("更新自测：不是安装版，没有 Update.exe，跳过");
            return;
        }

        var info = await service.CheckAsync();
        if (info is null)
        {
            Log.Information("更新自测：已是最新，无可用更新");
            return;
        }

        Log.Information("更新自测：发现新版本 {Version}，更新说明 {Length} 字",
            info.TargetFullRelease.Version, service.PendingNotes.Length);

        if (!string.IsNullOrWhiteSpace(service.PendingNotes))
            Log.Information("更新自测：更新内容\n{Notes}", service.PendingNotes);

        await service.DownloadAsync(info, p => Log.Information("更新自测：下载 {Percent}%", p));
        Log.Information("更新自测：下载完成，包已就绪（未重启）");

        if (Environment.GetEnvironmentVariable("ENTRYLENS_UPDATE_APPLY") == "1")
        {
            Log.Information("更新自测：换上新版本并重启");
            service.ApplyAndRestart(silent: false);
        }
    }

    /// <summary>渲染一张更新提示弹窗。底色用不透明色，因为 Mica 拍不进 RenderTargetBitmap。</summary>
    private static async Task ShotUpdateDialogAsync(
        string currentVersion, string newVersion, string notes, int backgroundRgb, string fileName)
    {
        var dialog = new Views.UpdateDialog(currentVersion, newVersion, notes)
        {
            Background = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(
                    (byte)(backgroundRgb >> 16), (byte)(backgroundRgb >> 8), (byte)backgroundRgb)),
        };

        dialog.Show();
        await Task.Delay(400);
        RenderWindowToPng(dialog, fileName);
        dialog.Close();
    }

    /// <summary>把窗口视觉树渲染成 PNG（验证布局用，不依赖屏幕截图）。</summary>
    private static void RenderWindowToPng(Window window, string fileName)
    {
        // 先让 WPF 把挂起的布局/渲染跑完，否则 RenderTargetBitmap 可能渲染出空白图
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

        var width = (int)Math.Ceiling(window.ActualWidth);
        var height = (int)Math.Ceiling(window.ActualHeight);
        if (width <= 0 || height <= 0)
        {
            Log.Warning("UI 自检：窗口尺寸为 0，跳过 {File}", fileName);
            return;
        }

        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(window);

        // 兜底：个别时候直接渲染 Window 会得到全透明图，改渲染窗口内容元素再试一次
        if (IsBlank(bitmap) && window.Content is FrameworkElement content)
        {
            var cw = (int)Math.Ceiling(content.ActualWidth);
            var ch = (int)Math.Ceiling(content.ActualHeight);
            if (cw > 0 && ch > 0)
            {
                var contentBitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    cw, ch, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                contentBitmap.Render(content);
                bitmap = contentBitmap;
            }
        }

        var dir = AppPaths.TestOutput;
        System.IO.Directory.CreateDirectory(dir);

        var path = System.IO.Path.Combine(dir, fileName);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = System.IO.File.Create(path);
        encoder.Save(stream);

        Log.Information("UI 自检截图：{Path}（{W}x{H}）", path, width, height);
    }

    /// <summary>快捷键捕获结果的可读描述（未捕获时给个占位，避免把 0 当成真实按键）。</summary>
    private static string DescribeCapture(bool ok, uint modifiers, uint vk)
        => ok ? HotKeyService.Describe(modifiers, (int)vk) : "(未捕获)";

    /// <summary>视觉树里找第一个 ScrollViewer（UI 自检滚动到页面底部用）。</summary>
    private static System.Windows.Controls.ScrollViewer? FindScrollViewer(DependencyObject? root)
    {
        if (root is null)
            return null;

        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is System.Windows.Controls.ScrollViewer viewer)
                return viewer;

            if (FindScrollViewer(child) is { } nested)
                return nested;
        }
        return null;
    }

    /// <summary>判断渲染结果是不是全透明（空白图）。</summary>
    private static bool IsBlank(System.Windows.Media.Imaging.RenderTargetBitmap bitmap)
    {
        try
        {
            var stride = bitmap.PixelWidth * 4;
            var pixels = new byte[stride * bitmap.PixelHeight];
            bitmap.CopyPixels(pixels, stride, 0);

            for (var i = 3; i < pixels.Length; i += 4 * 97)   // 稀疏采样 alpha
            {
                if (pixels[i] != 0)
                    return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static IEnumerable<string> SplitChunks(string text, int size)
    {
        for (var i = 0; i < text.Length; i += size)
            yield return text.Substring(i, Math.Min(size, text.Length - i));
    }

    #region UI 自检用的 Win32 命中测试

    private const uint GA_ROOT = 2;

    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint hwnd, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(nint hWnd, uint msg, nint wParam, nint lParam);

    private static nint MakeLParam(int x, int y) => (nint)((y << 16) | (x & 0xFFFF));

    #endregion

    private static void ConfigureServices(IServiceCollection services)
    {
        // 配置（首次加载即固定，运行期改动直接写回文件）
        services.AddSingleton(AppSettings.Load());

        // 取词与识别
        services.AddSingleton<TextCapturePipeline>();
        services.AddSingleton<WeChatOcrRecognizer>();
        services.AddSingleton<RapidOcrRecognizer>();
        services.AddSingleton<OcrEngineRegistry>();
        services.AddSingleton<ImageTextService>();
        services.AddSingleton<CaptureStatsService>();
        services.AddSingleton<ResultPopupStack>();
        services.AddSingleton<DiagnosticsService>();
        services.AddSingleton<Services.UpdateCoordinator>();
        services.AddSingleton<HistoryService>();
        services.AddSingleton<Services.Markdown.MarkdownThemeCatalog>();
        services.AddSingleton<Services.Markdown.MarkdownThemeApplier>();
        services.AddSingleton<CaptureCoordinator>();

        // 大模型查询：真实实现 → 缓存 → 本地词典优先（链式装饰，调用方只认 IQueryService）
        services.AddSingleton<ChatQueryService>();
        services.AddSingleton<LocalDictionaryService>();
        services.AddSingleton<IMemoryCache>(_ => new MemoryCache(new MemoryCacheOptions { SizeLimit = 500 }));
        services.AddSingleton<IQueryService>(sp =>
        {
            var chat = sp.GetRequiredService<ChatQueryService>();

            IQueryService chain = new CachedQueryService(
                chat,
                sp.GetRequiredService<IMemoryCache>(),
                // 换厂商/模型/语言/提示词后自动切到新的缓存空间
                () => chat.CacheNamespace);

            chain = new DictionaryQueryService(
                sp.GetRequiredService<LocalDictionaryService>(),
                sp.GetRequiredService<AppSettings>(),
                chain);

            return chain;
        });

        // 界面
        services.AddTransient<ResultPopupWindow>();
        services.AddSingleton<MainWindow>();

        // 一体化界面的六个页面（Transient，由 MainWindow 缓存复用）
        services.AddTransient<Views.GeneralPage>();
        services.AddTransient<Views.PopupPage>();
        services.AddTransient<Views.ModelPage>();
        services.AddTransient<Views.DictionaryPage>();
        services.AddTransient<Views.HotkeyPage>();
        services.AddTransient<Views.HistoryPage>();
        services.AddTransient<Views.HelpPage>();

        // 触发与常驻
        services.AddSingleton<HotKeyService>();
        // 全局鼠标钩子：独立线程，供「鼠标触发」与「点击外部关闭」共用
        services.AddSingleton<GlobalMouseHookService>();
        services.AddSingleton<FullScreenGuard>();
        services.AddSingleton<MouseTriggerService>();
        services.AddSingleton<TrayService>();
        services.AddSingleton<AutoStartService>();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "界面线程未捕获异常");

        // 兜底：不让单个异常把程序带走，同时给出一条「出问题了该怎么办」的路。
        // 只弹一个日志路径等于没给路——用户不会去 %AppData% 里翻文件。
        var wantsReport = MessageBox.Show(
            $"程序出错了：\n{e.Exception.Message}\n\n" +
            "要不要顺手导出一份诊断包？里面只有日志和脱敏后的配置，不含查询内容，也不含 Key。",
            "EntryLens",
            MessageBoxButton.YesNo,
            MessageBoxImage.Error);

        if (wantsReport == MessageBoxResult.Yes)
            ExportDiagnosticsForReport();

        e.Handled = true;
    }

    /// <summary>崩溃时的一键反馈：导出诊断包到桌面，并告诉用户发到哪、怎么发。</summary>
    private void ExportDiagnosticsForReport()
    {
        try
        {
            var path = _provider?.GetService<DiagnosticsService>()?.Export();
            if (string.IsNullOrEmpty(path))
                return;

            // 顺手把文件名复制走：比让用户自己去桌面找要省事
            ClipboardWriter.TrySetText(path);

            MessageBox.Show(
                $"诊断包已导出到桌面：\n{Path.GetFileName(path)}\n\n" +
                "发到 xzephyr@foxmail.com 就行（文件名已经复制到剪贴板）。",
                "EntryLens",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "崩溃时导出诊断包失败");
            MessageBox.Show(
                $"导出诊断包失败：{ex.Message}\n\n详细日志：{LogService.CurrentFile}",
                "EntryLens",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        Log.Fatal(e.ExceptionObject as Exception, "后台线程未捕获异常");
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Log.Error(e.Exception, "未观察的任务异常");
        e.SetObserved();
    }

    /// <summary>
    /// 弹「发现新版本」。只在自动更新关掉时由 <see cref="UpdateCoordinator"/> 触发。
    /// </summary>
    private void ShowUpdatePrompt(MainWindow owner, Velopack.UpdateInfo info)
    {
        if (!owner.IsVisible)
        {
            // 主窗口收在托盘里，这会儿弹出来没人看得见。等用户真正打开再说：
            // RestoreFromTray 会再调一次 OnMainWindowShown。
            return;
        }

        if (!owner.Dispatcher.CheckAccess())
        {
            owner.Dispatcher.BeginInvoke(new Action(() => ShowUpdatePrompt(owner, info)));
            return;
        }

        try
        {
            var updates = _provider!.GetRequiredService<UpdateCoordinator>();
            var dialog = new Views.UpdateDialog(updates.Update, info) { Owner = owner };

            var goAhead = dialog.ShowDialog() == true;

            if (goAhead)
                return;   // 弹窗里已经走完下载与重启

            if (dialog.Ignored)
                updates.IgnoreCurrent();
            else
                updates.Defer();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "更新提示弹窗打开失败");
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            // 已经下好但没装的版本，趁退出装上。没有待装版本时它是空操作。
            _provider?.GetService<UpdateCoordinator>()?.ApplyOnExit();
        }
        catch
        {
            // 忽略
        }

        try
        {
            _provider?.GetService<CaptureCoordinator>()?.Cancel();

            // 鼠标钩子跑在独立线程上，必须显式停：否则线程里的消息循环会让进程退不干净
            _provider?.GetService<GlobalMouseHookService>()?.Stop();
            _provider?.GetService<FullScreenGuard>()?.Stop();
        }
        catch
        {
            // 忽略
        }

        _provider?.Dispose();
        LogService.Shutdown();

        try
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        catch
        {
            // 不是持有者时忽略
        }
        finally
        {
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
        }

        base.OnExit(e);
    }
}


