using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Memory;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace EntryLens.Helpers;

/// <summary>
/// 剪贴板取词：模拟 Ctrl+C → 轮询序列号 → 读文本 → 追加忽略标记防污染。
/// 移用自 STranslate（MIT），仅改命名空间。
/// </summary>
public class ClipboardHelper
{
    // 用未分配的虚拟键抑制 Alt/Win 菜单，避免在 Alt 仍按下时触发 Ctrl+Alt 快捷键。
    private const VIRTUAL_KEY MenuMaskKey = (VIRTUAL_KEY)0xE8;

    private static readonly UiaTextReader _uiaTextReader = new();

    /// <summary>
    /// 使用 SendInput API 模拟 Ctrl+C 或 Ctrl+V 键盘输入。
    /// </summary>
    public static void SendCtrlCV(bool isCopy = true) => SendCtrlCV(isCopy, SendKeyboardInputs);

    internal static void SendCtrlCV(bool isCopy, Func<INPUT[], uint> sendInput)
    {
        var key = isCopy ? VIRTUAL_KEY.VK_C : VIRTUAL_KEY.VK_V;

        // 清理修饰键、抑制 Alt/Win 菜单和复制/粘贴必须在同一批次中发送，
        // 避免用户松开 Ctrl 或其他模拟输入插入组合键中间。
        INPUT[] inputs =
        [
            CreateKeyboardInput(VIRTUAL_KEY.VK_CONTROL, keyUp: true),
            CreateKeyboardInput(VIRTUAL_KEY.VK_LCONTROL, keyUp: true),
            CreateKeyboardInput(VIRTUAL_KEY.VK_RCONTROL, keyUp: true),
            CreateKeyboardInput(VIRTUAL_KEY.VK_SHIFT, keyUp: true),
            CreateKeyboardInput(VIRTUAL_KEY.VK_LSHIFT, keyUp: true),
            CreateKeyboardInput(VIRTUAL_KEY.VK_RSHIFT, keyUp: true),
            CreateKeyboardInput(MenuMaskKey),
            CreateKeyboardInput(MenuMaskKey, keyUp: true),
            CreateKeyboardInput(VIRTUAL_KEY.VK_MENU, keyUp: true),
            CreateKeyboardInput(VIRTUAL_KEY.VK_LMENU, keyUp: true),
            CreateKeyboardInput(VIRTUAL_KEY.VK_RMENU, keyUp: true),
            CreateKeyboardInput(VIRTUAL_KEY.VK_LWIN, keyUp: true),
            CreateKeyboardInput(VIRTUAL_KEY.VK_RWIN, keyUp: true),
            CreateKeyboardInput(VIRTUAL_KEY.VK_CONTROL),
            CreateKeyboardInput(key),
            CreateKeyboardInput(key, keyUp: true),
            CreateKeyboardInput(VIRTUAL_KEY.VK_CONTROL, keyUp: true)
        ];

        try
        {
            if (sendInput(inputs) != inputs.Length)
                throw new InvalidOperationException("模拟复制或粘贴的按键未能全部发送，请检查目标程序的权限级别。");
        }
        catch
        {
            // 部分发送可能留下按住的屏蔽键、C/V 或 Ctrl，尽力释放并保留原始异常。
            try
            {
                sendInput(
                [
                    CreateKeyboardInput(MenuMaskKey, keyUp: true),
                    CreateKeyboardInput(key, keyUp: true),
                    CreateKeyboardInput(VIRTUAL_KEY.VK_CONTROL, keyUp: true)
                ]);
            }
            catch
            {
                // 目标权限等原因也可能阻止清理输入。
            }
            throw;
        }
    }

    private static INPUT CreateKeyboardInput(VIRTUAL_KEY key, bool keyUp = false)
    {
        var flags = keyUp ? KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP : 0;
        if (key is VIRTUAL_KEY.VK_RCONTROL or VIRTUAL_KEY.VK_RMENU or VIRTUAL_KEY.VK_LWIN or VIRTUAL_KEY.VK_RWIN)
            flags |= KEYBD_EVENT_FLAGS.KEYEVENTF_EXTENDEDKEY;

        var input = new INPUT { type = INPUT_TYPE.INPUT_KEYBOARD };
        input.Anonymous.ki.wVk = key;
        input.Anonymous.ki.wScan = (ushort)(PInvoke.MapVirtualKey((uint)key, 0) & 0xFF);
        input.Anonymous.ki.dwFlags = flags;
        return input;
    }

    private static uint SendKeyboardInputs(INPUT[] inputs) => PInvoke.SendInput(inputs, Marshal.SizeOf<INPUT>());

    /// <summary>
    /// 优先通过 UI Automation 获取选中文本，失败时回退到模拟复制。
    /// </summary>
    /// <param name="timeout">剪贴板取词超时（毫秒），默认 500ms；UIA 额外最多等待 250ms 且不超过此值。</param>
    /// <returns>当前选中的文本；无选区时返回 null。</returns>
    public static Task<string?> GetSelectedTextAsync(int timeout = 500, CancellationToken cancellation = default)
        => GetSelectedTextAsync(timeout, preferUia: true, cancellation);

    internal static async Task<string?> GetSelectedTextAsync(
        int timeout, bool preferUia, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();

        var foregroundWindow = PInvoke.GetForegroundWindow();
        if (foregroundWindow == default)
            return null;

        var text = preferUia ? await _uiaTextReader.TryGetSelectedTextAsync(timeout, cancellation) : null;
        cancellation.ThrowIfCancellationRequested();

        // 等待 UIA 时用户可能切换窗口，不向新的前台窗口发送复制按键。
        if (PInvoke.GetForegroundWindow() != foregroundWindow)
            return null;

        if (!string.IsNullOrEmpty(text))
            return text;

        return await GetSelectedTextFromClipboardAsync(timeout, cancellation);
    }

    /// <summary>
    /// 模拟复制并读取选中文本。
    ///
    /// 0.9.4 起做了两处加固（"选了词却进了截图"问题）：
    /// 1) 等热键的 Ctrl/Alt/Shift/Win 物理松开再模拟 Ctrl+C——回调触发时修饰键往往还按着，
    ///    某些程序会把注入的 C 当成普通字符，剪贴板完全不变；
    /// 2) 第一次没取到就再试一次，并分别记录剪贴板序号，方便日志里定位是哪一步失败。
    /// </summary>
    private static async Task<string?> GetSelectedTextFromClipboardAsync(int timeout, CancellationToken cancellation)
    {
        const int attempts = 2;
        var perAttempt = Math.Max(180, timeout / attempts);

        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                var text = await CopySelectionOnceAsync(perAttempt, attempt, cancellation);
                if (!string.IsNullOrWhiteSpace(text))
                    return text.Trim();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 剪贴板被占用等瞬时问题：记日志后重试一次，不要直接放弃整次取词
                Serilog.Log.Warning(ex, "剪贴板取词第 {Attempt} 次失败", attempt);
            }

            if (attempt < attempts)
                await Task.Delay(100, cancellation);
        }

        return null;
    }

    /// <summary>单次「模拟复制 + 读取」。</summary>
    private static async Task<string?> CopySelectionOnceAsync(
        int timeout, int attempt, CancellationToken cancellation)
    {
        await WaitHotkeyModifiersReleasedAsync(cancellation);

        var originalText = GetText();
        uint originalSequence = PInvoke.GetClipboardSequenceNumber();
        Serilog.Log.Debug("剪贴板取词第 {Attempt} 次：原序号={Sequence} 原内容={Length} 字",
            attempt, originalSequence, originalText?.Length ?? 0);

        // 发送复制命令
        cancellation.ThrowIfCancellationRequested();
        SendCtrlCV();

        var startTime = Environment.TickCount64;
        var hasSequenceChanged = false;
        while (Environment.TickCount64 - startTime < timeout)
        {
            cancellation.ThrowIfCancellationRequested();
            uint currentSequence = PInvoke.GetClipboardSequenceNumber();

            // 检查序列号是否变化
            if (currentSequence != originalSequence)
            {
                hasSequenceChanged = true;
                // 序列号变化后，等待一段时间确保内容完全更新
                await Task.Delay(30, cancellation);
                break;
            }

            await Task.Delay(10, cancellation);
        }

        cancellation.ThrowIfCancellationRequested();

        var currentText = GetText(out var textSequence);

        // 模拟复制写入的内容会被 Ditto 等剪贴板历史工具记录，在这次复制的内容上追加忽略标记。
        if (hasSequenceChanged && !string.IsNullOrEmpty(currentText))
            TryAddIgnoreFormats(textSequence);

        Serilog.Log.Debug(
            "剪贴板取词第 {Attempt} 次结束：序号变化={Changed} 新序号={Sequence} 新内容={Length} 字",
            attempt, hasSequenceChanged, textSequence, currentText?.Length ?? 0);

        // 如果序列号变化了，或者内容发生了变化，或者原本就没有内容
        if (hasSequenceChanged || currentText != originalText || string.IsNullOrEmpty(originalText))
        {
            return currentText?.Trim();
        }

        return null; // 没有检测到变化
    }

    /// <summary>
    /// 等热键的修饰键物理松开（最多 150ms）。
    /// 热键回调在按键按下瞬间触发，此时用户可能还按着 Ctrl；带着修饰键注入 Ctrl+C 时，
    /// 部分程序会把注入的 C 当成普通按键（不复制），表现为"剪贴板没变化 → 进截图"。
    /// </summary>
    private static async Task WaitHotkeyModifiersReleasedAsync(CancellationToken cancellation)
    {
        var deadline = Environment.TickCount64 + 150;
        while (Environment.TickCount64 < deadline)
        {
            cancellation.ThrowIfCancellationRequested();

            var stillHeld = IsKeyDown(User32.VK_CONTROL)
                            || IsKeyDown(User32.VK_SHIFT)
                            || IsKeyDown(User32.VK_MENU)
                            || IsKeyDown(User32.VK_LWIN)
                            || IsKeyDown(User32.VK_RWIN);
            if (!stillHeld)
                return;

            await Task.Delay(10, cancellation);
        }
    }

    private static bool IsKeyDown(int virtualKey)
        => (User32.GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    private static class User32
    {
        public const int VK_SHIFT = 0x10;
        public const int VK_CONTROL = 0x11;
        public const int VK_MENU = 0x12;
        public const int VK_LWIN = 0x5B;
        public const int VK_RWIN = 0x5C;

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);
    }

    #region TextCopy

    private static readonly uint[] SupportedFormats =
    [
        CF_UNICODETEXT, CF_TEXT, CF_OEMTEXT,
        CustomFormat1, CustomFormat2, CustomFormat3, CustomFormat4, CustomFormat5,
    ];

    private const uint CF_TEXT = 1;            // ANSI 文本
    private const uint CF_UNICODETEXT = 13;    // Unicode 文本
    private const uint CF_OEMTEXT = 7;         // OEM 文本
    private const uint CF_DIB = 16;            // 位图（保留常量但不参与文本读取）
    private const uint CustomFormat1 = 49499;
    private const uint CustomFormat2 = 49290;
    private const uint CustomFormat3 = 49504;
    private const uint CustomFormat4 = 50103;
    private const uint CustomFormat5 = 50104;

    // 剪贴板监听和历史工具识别的忽略标记：Ditto 等第三方工具识别 Clipboard Viewer Ignore；
    // Windows 剪贴板历史与云剪贴板识别 ExcludeClipboardContentFromMonitorProcessing。
    private static readonly Lazy<uint[]> IgnoreFormats = new(() =>
    [
        PInvoke.RegisterClipboardFormat("Clipboard Viewer Ignore"),
        PInvoke.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing")
    ]);

    /// <summary>
    /// 当前剪贴板内容是否带有忽略标记。
    /// </summary>
    internal static bool HasIgnoreFormat() => IgnoreFormats.Value.Any(format => PInvoke.IsClipboardFormatAvailable(format));

    /// <summary>
    /// 在序列号为 <paramref name="sequence"/> 的剪贴板内容上追加忽略标记，保留原有格式。
    /// </summary>
    private static unsafe void TryAddIgnoreFormats(uint sequence)
    {
        // 剪贴板被占用时跳过，不重试；取词结果不受影响。
        if (!PInvoke.OpenClipboard(default))
            return;

        try
        {
            // 读取之后已有新的复制时跳过，避免把标记加到用户新复制的内容上。
            if (PInvoke.GetClipboardSequenceNumber() != sequence)
                return;

            // 不调用 EmptyClipboard，直接追加格式；标记只需存在，内容不会被读取。
            foreach (var format in IgnoreFormats.Value)
            {
                var hGlobal = PInvoke.GlobalAlloc(GLOBAL_ALLOC_FLAGS.GHND, 1);
                if (hGlobal.IsNull)
                    return;

                if (PInvoke.SetClipboardData(format, new HANDLE(hGlobal.Value)).IsNull)
                {
                    PInvoke.GlobalFree(hGlobal);
                    return;
                }
            }
        }
        finally
        {
            PInvoke.CloseClipboard();
        }
    }

    public static void SetText(string text)
    {
        TryOpenClipboard();
        InnerSet(text);
    }

    private static unsafe void InnerSet(string text)
    {
        PInvoke.EmptyClipboard();
        HGLOBAL hGlobal = default;
        try
        {
            var bytes = (text.Length + 1) * 2;
            hGlobal = PInvoke.GlobalAlloc(GLOBAL_ALLOC_FLAGS.GMEM_MOVEABLE, (nuint)bytes);
            if (hGlobal.IsNull)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var target = PInvoke.GlobalLock(hGlobal);
            if (target == null)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            try
            {
                var textBytes = Encoding.Unicode.GetBytes(text + '\0');
                Marshal.Copy(textBytes, 0, (IntPtr)target, textBytes.Length);
            }
            finally
            {
                PInvoke.GlobalUnlock(hGlobal);
            }

            if (PInvoke.SetClipboardData(CF_UNICODETEXT, new HANDLE(hGlobal.Value)).IsNull)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            hGlobal = default;
        }
        finally
        {
            if (!hGlobal.IsNull)
                PInvoke.GlobalFree(hGlobal);
            PInvoke.CloseClipboard();
        }
    }

    private static void TryOpenClipboard()
    {
        var num = 10;
        while (true)
        {
            if (PInvoke.OpenClipboard(default))
                break;
            if (--num == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            Thread.Sleep(100);
        }
    }

    public static string? GetText() => GetText(out _);

    /// <summary>
    /// 读取剪贴板文本。
    /// </summary>
    /// <param name="sequence">读取时的剪贴板序列号，用于之后确认剪贴板没有再被改写。</param>
    private static string? GetText(out uint sequence)
    {
        // 先占有剪贴板，再检查可用格式，减少 TOCTTOU 竞态
        TryOpenClipboard();
        sequence = PInvoke.GetClipboardSequenceNumber();

        var support = SupportedFormats.Any(format => PInvoke.IsClipboardFormatAvailable(format));
        if (!support)
        {
            PInvoke.CloseClipboard();
            return null;
        }

        return InnerGet();
    }

    private static Encoding GetOemEncoding()
    {
        try
        {
            // 使用真实 OEM 代码页；不可用时回退到系统默认编码
            var cp = (int)PInvoke.GetOEMCP();
            return Encoding.GetEncoding(cp);
        }
        catch
        {
            return Encoding.Default;
        }
    }

    private static unsafe string? InnerGet()
    {
        HANDLE handle = default;
        void* pointer = null;
        try
        {
            foreach (var format in SupportedFormats)
            {
                handle = PInvoke.GetClipboardData(format);
                if (handle.IsNull)
                    continue;

                pointer = PInvoke.GlobalLock(new HGLOBAL(handle.Value));
                if (pointer == null)
                    continue;

                var size = PInvoke.GlobalSize(new HGLOBAL(handle.Value));
                if (size <= 0)
                {
                    // 避免锁泄漏
                    PInvoke.GlobalUnlock(new HGLOBAL(handle.Value));
                    pointer = null;
                    continue;
                }

                var buffer = new byte[size];
                Marshal.Copy((IntPtr)pointer, buffer, 0, (int)size);

                // 仅对文本/自定义文本格式做解码
                var encoding = format switch
                {
                    CF_UNICODETEXT => Encoding.Unicode,   // UTF-16LE
                    CF_TEXT => Encoding.Default,          // ANSI（系统 ACP）
                    CF_OEMTEXT => GetOemEncoding(),       // OEM
                    _ => Encoding.UTF8                    // 自定义格式按 UTF-8 尝试
                };

                var result = encoding.GetString(buffer);
                var nullCharIndex = result.IndexOf('\0');
                return nullCharIndex == -1 ? result : result[..nullCharIndex];
            }
        }
        finally
        {
            if (pointer != null)
                PInvoke.GlobalUnlock(new HGLOBAL(handle.Value));
            PInvoke.CloseClipboard();
        }

        return null;
    }

    #endregion
}

