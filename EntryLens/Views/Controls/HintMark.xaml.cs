using System;
using System.Windows;
using System.Windows.Controls;

namespace EntryLens.Views.Controls;

/// <summary>
/// 设置项旁边的「?」：点一下在下方弹出说明，点别处自动收起。
///
/// 为什么不是把灰字一直摆在那里：说明只在少数情况下有用（会失效什么、有什么前提），
/// 常年显示就把「标题 + 控件」的节奏打散了。默认收起、按需展开，两边都不吃亏。
/// </summary>
public partial class HintMark : UserControl
{
    public static readonly DependencyProperty HintProperty = DependencyProperty.Register(
        nameof(Hint),
        typeof(string),
        typeof(HintMark),
        new PropertyMetadata("", OnHintChanged));

    /// <summary>展开后显示的说明文字。</summary>
    public string Hint
    {
        get => (string)GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }

    // Popup 刚被「点外面」关掉的时间。同一次点击的 MouseUp 紧跟着到，用它判掉重复打开。
    private DateTime _closedAt = DateTime.MinValue;

    public HintMark()
    {
        InitializeComponent();
        TipText.Text = Hint;
    }

    private static void OnHintChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HintMark mark)
            mark.TipText.Text = e.NewValue as string ?? "";
    }

    private void Mark_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // 必须挂 MouseUp。StaysOpen=false 的 Popup 在「按键松开」时就关闭，
        // 若在 MouseDown 打开，松手那一下正好把它关掉——表现出来就是「按住才显示」。
        // 但 MouseUp 又会遇到另一半问题：Popup 开着时点问号，它会先被判定为点外面而关掉，
        // 紧接着这个 MouseUp 又把它打开，于是看起来「关不上」。用关闭时间戳区分这两种情况。
        e.Handled = true;

        if ((DateTime.UtcNow - _closedAt).TotalMilliseconds < 250)
            return; // 这次点击属于「刚被自己关掉」，不再重开

        Tip.IsOpen = true;
    }

    private void Tip_Closed(object sender, EventArgs e) => _closedAt = DateTime.UtcNow;
}
