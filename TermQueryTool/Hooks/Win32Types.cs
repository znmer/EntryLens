using System.Runtime.InteropServices;

namespace TermQueryTool.Hooks;

/// <summary>
/// 手写的 Win32 常量与结构体。CsWin32 不生成消息常量/部分结构体，这里补齐。
/// </summary>
internal static class Win32
{
    // 窗口消息
    public const uint WM_QUIT = 0x0012;
    public const uint WM_HOTKEY = 0x0312;
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;
    public const uint WM_MOUSEMOVE = 0x0200;

    // 鼠标钩子
    public const int WH_MOUSE_LL = 14;

    // 光标
    public const int IDC_IBEAM = 32513;

    // 热键修饰键
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;
}

/// <summary>
/// 低级鼠标钩子回调数据结构。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MSLLHOOKSTRUCT
{
    public POINT pt;
    public uint mouseData;
    public uint flags;
    public uint time;
    public nuint dwExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
internal struct POINT
{
    public int X;
    public int Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CURSORINFO
{
    public uint cbSize;
    public uint flags;
    public nint hCursor;
    public POINT ptScreenPos;
}

/// <summary>
/// Windows 消息结构（GetMessage/PeekMessage 用）。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MSG
{
    public nint hwnd;
    public uint message;
    public nint wParam;
    public nint lParam;
    public uint time;
    public POINT pt;
}
