using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Serilog;

namespace TermQueryTool.Helpers;

/// <summary>
/// 剪贴板写入（纯 Win32，不走 OLE）。
///
/// 为什么不用 WPF 的 <see cref="System.Windows.Clipboard.SetText(string)"/>：
/// - 它内部走 <c>OleSetClipboard + OleFlushClipboard</c>，Flush 会再打开一次剪贴板；
/// - 剪贴板被输入法 / 剪贴板历史 / 微信等占用时抛 CLIPBRD_E_CANT_OPEN；
/// - 重试发生在调用线程（UI 线程）上，最长卡 ~1 秒。
///
/// 这个实现改成：后台线程 + 最多 6 次重试（每次 120ms），失败时把占用者进程名带出来写日志。
/// </summary>
internal static class ClipboardWriter
{
    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE = 0x0002;

    /// <summary>
    /// 把文本写入剪贴板（覆盖原有内容）。永远不抛异常，返回是否成功与可读错误。
    /// </summary>
    public static (bool Ok, string Error) TrySetText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return (false, "内容为空");

        var bytes = Encoding.Unicode.GetBytes(text + '\0');

        for (var attempt = 1; attempt <= 6; attempt++)
        {
            if (!OpenClipboard(nint.Zero))
            {
                Thread.Sleep(120);
                continue;
            }

            try
            {
                if (!EmptyClipboard())
                    return (false, $"EmptyClipboard 失败（{Marshal.GetLastWin32Error()}）");

                var hGlobal = GlobalAlloc(GMEM_MOVEABLE, (nuint)bytes.Length);
                if (hGlobal == nint.Zero)
                    return (false, $"GlobalAlloc 失败（{Marshal.GetLastWin32Error()}）");

                var target = GlobalLock(hGlobal);
                if (target == nint.Zero)
                {
                    GlobalFree(hGlobal);
                    return (false, $"GlobalLock 失败（{Marshal.GetLastWin32Error()}）");
                }

                try
                {
                    Marshal.Copy(bytes, 0, target, bytes.Length);
                }
                finally
                {
                    GlobalUnlock(hGlobal);
                }

                // 成功后所有权归系统，不能再 GlobalFree
                if (SetClipboardData(CF_UNICODETEXT, hGlobal) == nint.Zero)
                {
                    GlobalFree(hGlobal);
                    return (false, $"SetClipboardData 失败（{Marshal.GetLastWin32Error()}）");
                }

                Log.Debug("剪贴板写入成功：{Len} 字（第 {Attempt} 次尝试）", text.Length, attempt);
                return (true, "");
            }
            finally
            {
                CloseClipboard();
            }
        }

        var owner = DescribeOwner();
        Log.Warning("剪贴板被占用，6 次重试仍失败；占用者：{Owner}", owner);
        return (false, $"剪贴板被其他程序占用（{owner}），请稍后再试");
    }

    /// <summary>找出当前占用剪贴板的进程，写日志/提示用。</summary>
    private static string DescribeOwner()
    {
        try
        {
            var hwnd = GetOpenClipboardWindow();
            if (hwnd == nint.Zero)
                return "未知";

            GetWindowThreadProcessId(hwnd, out var pid);
            try
            {
                var processName = Process.GetProcessById((int)pid).ProcessName;
                return $"{processName}（PID {pid}）";
            }
            catch
            {
                return $"PID {pid}";
            }
        }
        catch
        {
            return "未知";
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(nint hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetClipboardData(uint uFormat, nint hMem);

    [DllImport("user32.dll")]
    private static extern nint GetOpenClipboardWindow();

    [DllImport("kernel32.dll")]
    private static extern nint GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll")]
    private static extern nint GlobalLock(nint hMem);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(nint hMem);

    [DllImport("kernel32.dll")]
    private static extern nint GlobalFree(nint hMem);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
}
