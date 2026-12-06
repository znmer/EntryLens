using System.IO;
using Microsoft.Win32;
using Serilog;

namespace EntryLens.Services;

/// <summary>
/// 开机自启动：写 HKCU\Software\Microsoft\Windows\CurrentVersion\Run。
/// 用当前用户级注册表，不需要管理员权限；卸载/关闭时删掉该项即可。
/// </summary>
public sealed class AutoStartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "EntryLens";

    /// <summary>旧版本（改名前的 TermQueryTool）用的注册表值名，升级时清理掉，避免指向已删除的旧 exe。</summary>
    /// <remarks>
    /// 坑：这里必须写旧名 `TermQueryTool`。0.9.1 改名时曾把它误写成 `EntryLens`（与 ValueName 相同），
    /// 结果 Apply(true) 先写入、再被"清理旧值"删掉，开机自启永远不生效。
    /// </remarks>
    private const string LegacyValueName = "TermQueryTool";

    /// <summary>
    /// 开机自启要启动的路径。安装版必须指向安装根目录的垫片（stub）——
    /// current\ 里的 exe 每次更新都会换路径，注册表会变成死链。
    /// </summary>
    private static string ExecutablePath =>
        AppPaths.LauncherExe is { } launcher && File.Exists(launcher)
            ? launcher
            : Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "EntryLens.exe");

    /// <summary>注册表里是否已启用。</summary>
    public bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var value = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "读取开机自启动状态失败");
            return false;
        }
    }

    /// <summary>
    /// 按设置同步注册表。启动时调一次，设置页改动后也调。
    /// </summary>
    public void Apply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);

            if (key is null)
            {
                Log.Warning("无法打开注册表 Run 项，开机自启动未生效");
                return;
            }

            if (enabled)
            {
                var command = $"\"{ExecutablePath}\" --autostart";
                key.SetValue(ValueName, command, RegistryValueKind.String);

                // 清理旧版本遗留的自启动项（它指向 EntryLens.exe，改名后会变成死链）
                if (key.GetValue(LegacyValueName) is not null)
                {
                    key.DeleteValue(LegacyValueName, throwOnMissingValue: false);
                    Log.Information("已清理旧版开机自启动项：{Legacy}", LegacyValueName);
                }

                Log.Information("已开启开机自启动：{Command}", command);
            }
            else
            {
                if (key.GetValue(ValueName) is not null)
                    key.DeleteValue(ValueName, throwOnMissingValue: false);

                if (key.GetValue(LegacyValueName) is not null)
                    key.DeleteValue(LegacyValueName, throwOnMissingValue: false);

                Log.Information("已关闭开机自启动");
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "写入开机自启动失败");
        }
    }
}

