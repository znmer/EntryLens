using System.Diagnostics;
using System.Windows.Automation;
using Serilog;

namespace EntryLens.Helpers;

/// <summary>
/// 在后台读取焦点元素或其所在文档的文字选区，不操作剪贴板。
/// 移用自 STranslate（MIT），仅改命名空间。
/// </summary>
internal sealed class UiaTextReader(Func<string?>? readSelection = null)
{
    private const int MaxWaitMs = 250;

    /// <summary>窗口扫描的节点上限（每次 UIA 跨进程调用都要几毫秒，扫全树会把 250ms 预算吃光）。</summary>
    private const int SearchNodeBudget = 60;

    /// <summary>窗口扫描的时间上限：宁可放弃兜底去走剪贴板，也不要卡住取词。</summary>
    private const int SearchTimeBudgetMs = 120;

    private const int SearchMaxDepth = 8;

    private readonly SemaphoreSlim _readLock = new(1, 1);

    public async Task<string?> TryGetSelectedTextAsync(
        int timeout, CancellationToken cancellation = default, bool scanWindowOnMiss = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeout);
        // 超时不能中断 UIA 跨进程调用；上次读取未结束时跳过，避免堆积后台任务。
        if (!_readLock.Wait(0, cancellation))
            return null;

        var readTask = Task.Run(() => ReadOnWorker(cancellation, scanWindowOnMiss));
        try
        {
            return await readTask
                .WaitAsync(TimeSpan.FromMilliseconds(Math.Min(timeout, MaxWaitMs)), cancellation)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    private string? ReadOnWorker(CancellationToken cancellation, bool scanWindow)
    {
        try
        {
            if (cancellation.IsCancellationRequested)
                return null;

            // 线程池使用 MTA，UIA 对象只在该线程内创建和访问。
            var reader = readSelection
                         ?? (scanWindow ? ReadFocusedSelectionWithWindowScan : ReadFocusedSelection);

            var text = reader()?.Trim();
            return string.IsNullOrEmpty(text) ? null : text;
        }
        catch (Exception)
        {
            // 不支持 TextPattern、元素失效或目标程序拒绝访问时由调用方回退。
            return null;
        }
        finally
        {
            _readLock.Release();
        }
    }

    /// <summary>
    /// 只从焦点元素往上找。最快，命中率覆盖「焦点在正文里」的绝大多数情况。
    /// </summary>
    private static string? ReadFocusedSelection() => ReadFromFocus();

    /// <summary>
    /// 焦点链断掉后再补一次整窗扫描。放在第二次尝试才做：
    /// 那时懒加载的 UIA 提供器已就绪，而且「确实没有选区」的场景每次取词只多付一次扫描。
    /// </summary>
    private static string? ReadFocusedSelectionWithWindowScan()
        => ReadFromFocus() ?? ReadFromForegroundWindow();

    private static string? ReadFromFocus()
    {
        try
        {
            var element = AutomationElement.FocusedElement;
            if (element == null || element.Current.IsPassword)
                return null;

            return ReadSelection(element);
        }
        catch (Exception)
        {
            // 焦点元素失效（程序刚切走、控件被销毁）时交给整窗扫描
            return null;
        }
    }

    /// <summary>
    /// 兜底：从前台窗口根节点往下扫「有非空选区的 TextPattern 元素」。
    /// 广度优先 + 节点/时间双重预算，命中即返回，扫不到就交给剪贴板那一级。
    /// </summary>
    private static string? ReadFromForegroundWindow()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == 0)
                return null;

            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == Environment.ProcessId)
                return null; // 自己的弹窗 / 截图框选窗不算

            var root = AutomationElement.FromHandle(hwnd);
            if (root is null)
                return null;

            var text = SearchSelection(root);
            if (text is not null)
                Log.Debug("L1 UIA 整窗扫描命中 {Len} 字", text.Length);

            return text;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "L1 UIA 整窗扫描失败（已忽略）");
            return null;
        }
    }

    private static string? SearchSelection(AutomationElement root)
    {
        var clock = Stopwatch.StartNew();
        var visited = 0;
        var queue = new Queue<(AutomationElement Element, int Depth)>();
        queue.Enqueue((root, 0));

        var walker = TreeWalker.ControlViewWalker;

        while (queue.Count > 0)
        {
            if (++visited > SearchNodeBudget || clock.ElapsedMilliseconds > SearchTimeBudgetMs)
            {
                Log.Debug("L1 UIA 整窗扫描超预算：{Visited} 节点 / {Ms}ms", visited, clock.ElapsedMilliseconds);
                return null;
            }

            var (element, depth) = queue.Dequeue();

            if (TryReadNonEmptySelection(element) is { } own)
                return own;

            if (depth >= SearchMaxDepth)
                continue;

            AutomationElement? child;
            try
            {
                child = walker.GetFirstChild(element);
            }
            catch (Exception)
            {
                continue;
            }

            while (child is not null)
            {
                if (ShouldVisit(child))
                    queue.Enqueue((child, depth + 1));

                AutomationElement? next;
                try
                {
                    next = walker.GetNextSibling(child);
                }
                catch (Exception)
                {
                    next = null;
                }

                child = next;
            }
        }

        return null;
    }

    /// <summary>滚动条、菜单、工具栏这类分支不含用户选中的正文，跳过能省掉大半扫描成本。</summary>
    private static bool ShouldVisit(AutomationElement element)
    {
        try
        {
            if (element.Current.IsOffscreen)
                return false;

            var type = element.Current.ControlType;

            return type != ControlType.ScrollBar
                   && type != ControlType.MenuBar
                   && type != ControlType.Menu
                   && type != ControlType.MenuItem
                   && type != ControlType.ToolBar
                   && type != ControlType.StatusBar
                   && type != ControlType.TitleBar
                   && type != ControlType.Thumb
                   && type != ControlType.ToolTip;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string? TryReadNonEmptySelection(AutomationElement element)
    {
        try
        {
            if (element.Current.IsPassword)
                return null;

            if (!(bool)element.GetCurrentPropertyValue(AutomationElement.IsTextPatternAvailableProperty))
                return null;

            if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var patternObject)
                || patternObject is not TextPattern pattern)
            {
                return null;
            }

            var text = string.Concat(pattern.GetSelection().Select(range => range.GetText(-1))).Trim();
            return string.IsNullOrEmpty(text) ? null : text;
        }
        catch (Exception)
        {
            // 单个节点读失败（元素失效、提供器不支持）不影响继续扫
            return null;
        }
    }

    /// <summary>
    /// 从指定元素开始查找选区来源并读取选区；找不到时返回 null，由调用方回退到模拟复制。
    /// </summary>
    internal static string? ReadSelection(AutomationElement element)
    {
        var source = FindSelectionSource(
            element,
            TreeWalker.ControlViewWalker.GetParent,
            current => (bool)current.GetCurrentPropertyValue(AutomationElement.IsTextPatternAvailableProperty),
            current => (bool)current.GetCurrentPropertyValue(AutomationElement.IsSelectionPatternAvailableProperty)
                       || (bool)current.GetCurrentPropertyValue(AutomationElement.IsGridPatternAvailableProperty));

        if (source == null)
            return null;

        // 未选择文字时 GetSelection 返回空范围，GetText 返回空字符串。
        var pattern = (TextPattern)source.GetCurrentPattern(TextPattern.Pattern);
        return string.Concat(pattern.GetSelection().Select(range => range.GetText(-1)));
    }

    /// <summary>
    /// 网页中的焦点常落在包含文字的可聚焦容器或按钮上，这类元素不支持 TextPattern，
    /// 选区由所在文档提供，因此从焦点元素开始向上查找最近的支持 TextPattern 的元素。
    /// 表格、列表等控件有自己的选区，复制的是其中选中的项；查找到这类控件时停止，
    /// 避免读到外层文本控件中残留的选区。
    /// </summary>
    internal static T? FindSelectionSource<T>(
        T element,
        Func<T, T?> getParent,
        Func<T, bool> hasTextPattern,
        Func<T, bool> hasOwnSelection) where T : class
    {
        for (var current = element; current != null; current = getParent(current))
        {
            if (hasTextPattern(current))
                return current;
            if (hasOwnSelection(current))
                return null;
        }
        return null;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
}

