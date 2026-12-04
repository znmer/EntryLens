using System.Windows.Media.Imaging;

namespace TermQueryTool.Services.Ocr;

/// <summary>
/// 本地文字识别引擎的统一抽象。
/// 加一个新引擎只需实现本接口并在 <see cref="OcrEngineRegistry"/> 里登记，
/// 截图分流逻辑（ImageTextService）和设置页都不用改。
/// </summary>
public interface ITextRecognizer
{
    /// <summary>稳定标识，存进配置用（"system" / "wechat" / "rapid"）。</summary>
    string Id { get; }

    /// <summary>界面上显示的名字。</summary>
    string DisplayName { get; }

    /// <summary>运行时是否具备条件（模型/依赖是否就位）。每次调用都会重新判断。</summary>
    bool IsAvailable { get; }

    /// <summary>给设置页展示的一句话状态，含不可用原因。</summary>
    string StatusText { get; }

    /// <summary>
    /// 识别一张已经截好的位图。
    /// 实现方不得抛异常给调用方——失败一律包成带原因的 <see cref="OcrOutcome"/>。
    /// </summary>
    Task<OcrOutcome> RecognizeAsync(BitmapSource bitmap, CancellationToken ct = default);
}
