namespace EntryLens.Services;

/// <summary>
/// 对外的固定地址。集中一处，免得同一个链接散在几个 View 里各写一份。
///
/// 客户端内<b>不</b>给已装用户摆全量包下载入口：重复点是纯白刷流量，
/// 更新失败一律只留「重试」，走增量包。这里的地址留给官网和手动分发的场合。
/// </summary>
public static class AppLinks
{
    /// <summary>完整安装包（带选目录向导的那个）。每次发版覆盖同名文件。</summary>
    public const string Download =
        "https://entrylens-1553053251.cos.ap-guangzhou.myqcloud.com/dl/EntryLens-Setup.exe";
}
