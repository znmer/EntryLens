namespace EntryLens.Services;

/// <summary>
/// 对外的固定地址。集中一处，免得同一个链接散在几个 View 里各写一份。
///
/// 下载页指向自建对象存储而不是 GitHub Release：国内打开
/// <c>github.com/.../releases/latest</c> 经常超时，而这个按钮只在「更新失败」时才出现，
/// 点开却打不开就等于没有退路。
/// </summary>
public static class AppLinks
{
    /// <summary>完整安装包（带选目录向导的那个）。每次发版覆盖同名文件。</summary>
    public const string Download =
        "https://entrylens-1553053251.cos.ap-guangzhou.myqcloud.com/dl/EntryLens-Setup.exe";
}
