using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace EntryLens.Services;

/// <summary>
/// 结果弹窗栈：支持"查询结果里再选词继续查"的嵌套下钻。
///
/// 规则：
/// - 每次新查询创建一个新弹窗叠加在最上层，旧弹窗保留（级联偏移一点，避免完全遮挡）；
/// - 只有最上层弹窗安装"点外部关闭"钩子；
/// - 点弹窗外 → 只关闭最晚打开的那个；再点 → 关闭次新的，直到全部关闭；
/// - 最上层弹窗里的选中文本可以被下一次快捷键查询直接使用（嵌套取词）。
/// </summary>
public sealed class ResultPopupStack
{
    /// <summary>级联偏移（DIP）：新弹窗相对上一层往右下错开，露上一层的标题栏。</summary>
    private const double CascadeOffsetX = 28;
    private const double CascadeOffsetY = 30;

    private readonly IServiceProvider _services;
    private readonly List<ResultPopupWindow> _windows = new();

    public ResultPopupStack(IServiceProvider services)
    {
        _services = services;
    }

    public IReadOnlyList<ResultPopupWindow> Windows => _windows;

    public ResultPopupWindow? Top => _windows.Count > 0 ? _windows[^1] : null;

    /// <summary>创建一个弹窗并入栈（尚未显示，由 <see cref="Show"/> 负责定位显示）。</summary>
    public ResultPopupWindow Create(string sourceText)
    {
        var window = _services.GetRequiredService<ResultPopupWindow>();
        window.Manager = this;
        window.SetSource(sourceText);
        window.ClearAnswer();
        window.Closed += OnWindowClosed;
        _windows.Add(window);
        return window;
    }

    /// <summary>显示新弹窗：按锚点定位；若已有弹窗，则相对上一层级联偏移。</summary>
    public void Show(ResultPopupWindow window, int anchorX, int anchorY)
    {
        var previous = _windows.Count >= 2 ? _windows[^2] : null;

        // 旧的最上层让出"点外部关闭"钩子，避免一次点击把两层都关掉
        previous?.EnsureClickAwayHook(false);

        window.ShowAt(anchorX, anchorY);

        if (previous is { IsVisible: true })
            PositionCascade(window, previous, anchorX, anchorY);
    }

    /// <summary>点弹窗外：只关闭最上层。</summary>
    public void HandleOutsideClick(ResultPopupWindow window)
    {
        if (window != Top || window.IsClosed)
            return;

        Log.Debug("点击弹窗外部，关闭最上层弹窗");
        window.Close();
    }

    /// <summary>关闭指定弹窗（标题栏关闭按钮用；可能是非最上层）。</summary>
    public void CloseWindow(ResultPopupWindow window)
    {
        if (!window.IsClosed)
            window.Close();
    }

    /// <summary>关闭全部弹窗（程序退出等）。</summary>
    public void CloseAll()
    {
        foreach (var window in _windows.ToList())
        {
            try
            {
                if (!window.IsClosed)
                    window.Close();
            }
            catch
            {
                // 忽略
            }
        }
        _windows.Clear();
    }

    /// <summary>最上层弹窗里选中的文本（嵌套查询用）；没有选中返回 null。</summary>
    public string? TryGetSelectedText()
    {
        var selected = Top?.GetSelectedText();
        return string.IsNullOrWhiteSpace(selected) ? null : selected.Trim();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (sender is not ResultPopupWindow window)
            return;

        window.Closed -= OnWindowClosed;
        _windows.Remove(window);

        // 关闭的如果是原最上层，让新的最上层重新接管"点外部关闭"
        Top?.EnsureClickAwayHook(true);
    }

    private static void PositionCascade(
        ResultPopupWindow window, ResultPopupWindow previous, int anchorX, int anchorY)
    {
        try
        {
            var (workLeft, workTop, workRight, workBottom, scale, _) =
                ResultPopupWindow.GetWorkAreaAndScale(anchorX, anchorY);

            var left = previous.Left + CascadeOffsetX;
            var top = previous.Top + CascadeOffsetY;

            var minLeft = workLeft / scale;
            var minTop = workTop / scale;
            var maxLeft = workRight / scale - window.Width;
            var maxTop = workBottom / scale - window.Height;

            window.Left = maxLeft < minLeft ? minLeft : Math.Min(left, maxLeft);
            window.Top = maxTop < minTop ? minTop : Math.Min(top, maxTop);

            Log.Debug("弹窗级联定位：{Left:F0},{Top:F0}", window.Left, window.Top);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "弹窗级联定位失败，保持锚点位置");
        }
    }
}
