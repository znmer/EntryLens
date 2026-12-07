namespace EntryLens.Services;

/// <summary>
/// 一条对话消息。追问要带上上文的问答，所以查询服务不能再只接受"一段文本"。
/// </summary>
/// <param name="Role">system / user / assistant。</param>
/// <param name="Content">消息正文。</param>
public sealed record ChatTurn(string Role, string Content)
{
    public static ChatTurn User(string text) => new("user", text);
    public static ChatTurn Assistant(string text) => new("assistant", text);
    public static ChatTurn System(string text) => new("system", text);
}
