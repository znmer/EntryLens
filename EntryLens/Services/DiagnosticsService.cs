using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Windows;
using Serilog;

namespace EntryLens.Services;

/// <summary>
/// 诊断日志导出：把最近的日志、系统信息、脱敏后的配置打成一个 zip，
/// 方便内测用户一鍵反馈（不用教他们去数据目录里找文件）。
/// </summary>
public sealed class DiagnosticsService
{
    private readonly AppSettings _settings;

    public DiagnosticsService(AppSettings settings)
    {
        _settings = settings;
    }

    /// <summary>导出 zip 到桌面，返回 zip 路径。失败抛异常由调用方提示。</summary>
    public string Export()
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var work = Path.Combine(Path.GetTempPath(), $"EntryLens-diag-{stamp}");

        Directory.CreateDirectory(work);
        try
        {
            // 1) 日志（保留全部按天文件）
            var logDir = Path.Combine(work, "logs");
            Directory.CreateDirectory(logDir);
            if (Directory.Exists(LogService.Directory))
            {
                foreach (var file in Directory.GetFiles(LogService.Directory, "*.log"))
                    File.Copy(file, Path.Combine(logDir, Path.GetFileName(file)), overwrite: true);
            }

            // 2) 系统/程序信息
            var info = new StringBuilder();
            info.AppendLine($"EntryLens {typeof(DiagnosticsService).Assembly.GetName().Version}");
            info.AppendLine($"OS: {Environment.OSVersion}  64bit={Environment.Is64BitOperatingSystem}");
            info.AppendLine($"Runtime: {Environment.Version}");
            info.AppendLine($"Process: {Environment.ProcessPath}");
            info.AppendLine($"BaseDir: {AppContext.BaseDirectory}");
            info.AppendLine($"DataDir: {AppPaths.Root}（便携={AppPaths.IsPortable}）");
            info.AppendLine($"LegacyDataDir: {AppPaths.LegacyRoot}（存在={Directory.Exists(AppPaths.LegacyRoot)}）");
            info.AppendLine($"PrimaryScreen: {SystemParameters.PrimaryScreenWidth}x{SystemParameters.PrimaryScreenHeight}");
            info.AppendLine($"ExportedAt: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            File.WriteAllText(Path.Combine(work, "system-info.txt"), info.ToString(), Encoding.UTF8);

            // 3) 脱敏配置（API Key 用 *** 代替）
            var redacted = new
            {
                _settings.ConfigVersion,
                _settings.ProviderId,
                _settings.ApiEndpoint,
                ApiKey = string.IsNullOrWhiteSpace(_settings.EffectiveApiKey) ? "" : "***",
                _settings.TextModel,
                _settings.ImageRecognition,
                _settings.MaxTokens,
                _settings.AnswerLanguage,
                CustomPrompt = string.IsNullOrWhiteSpace(_settings.CustomPrompt) ? "" : "***",
                _settings.PopupZoom,
                _settings.HotKeyModifiers,
                _settings.HotKeyVk,
                _settings.MouseTriggerEnabled,
                _settings.MouseTriggerButtons,
                _settings.PopupWidth,
                _settings.PopupHeight,
                _settings.AutoStart,
                _settings.StartMinimized,
            };
            File.WriteAllText(
                Path.Combine(work, "config.redacted.json"),
                JsonSerializer.Serialize(redacted, new JsonSerializerOptions { WriteIndented = true }),
                Encoding.UTF8);

            // 4) 打包到桌面
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var zipPath = Path.Combine(desktop, $"EntryLens-diag-{stamp}.zip");
            if (File.Exists(zipPath))
                File.Delete(zipPath);

            ZipFile.CreateFromDirectory(work, zipPath);
            Log.Information("诊断日志已导出：{Zip}", zipPath);
            return zipPath;
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch
            {
                // 清理失败忽略
            }
        }
    }
}
