using System.IO;
using Serilog;
using Serilog.Events;

namespace TermQueryTool.Services;

/// <summary>
/// 日志初始化：写文件到 %LocalAppData%\TermQueryTool\logs\，按天滚动、保留 7 天。
/// 启动时第一件事就调 <see cref="Initialize"/>，之后全工程用 <c>Log.Information(...)</c> 打点。
/// </summary>
public static class LogService
{
    /// <summary>日志目录（界面「打开日志」按钮用）。</summary>
    public static string Directory { get; } =
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TermQueryTool",
            "logs");

    /// <summary>当前日志文件路径（按天滚动，取当天的）。</summary>
    public static string CurrentFile =>
        Path.Combine(Directory, $"app-{DateTime.Now:yyyyMMdd}.log");

    /// <summary>
    /// 初始化全局日志。重复调用安全（Serilog 会替换 sink）。
    /// </summary>
    public static void Initialize()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);

            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Debug()
                .WriteTo.File(
                    Path.Combine(Directory, "app-.log"),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 7,
                    // 单文件上限 8MB，避免异常刷屏吃满磁盘
                    fileSizeLimitBytes: 8 * 1024 * 1024,
                    rollOnFileSizeLimit: true,
                    shared: true,
                    outputTemplate:
                        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
                .CreateLogger();

            Log.Information("========== 应用启动 v{Version} ==========",
                typeof(LogService).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
            Log.Information("日志目录：{Dir}", Directory);
        }
        catch
        {
            // 日志初始化失败不能挡住程序启动，退化为无日志
        }
    }

    /// <summary>关闭日志（退出时调用，把缓冲区刷盘）。</summary>
    public static void Shutdown()
    {
        try
        {
            Log.Information("========== 应用退出 ==========");
            Log.CloseAndFlush();
        }
        catch
        {
            // 忽略
        }
    }
}
