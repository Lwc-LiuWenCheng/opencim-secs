namespace OpenCim.Secs.Contracts;

/// <summary>
/// CF 内唯一的稳定解析边界（session-routing-design §13.2）：设备原始帧 ↔ SML 类模型。
/// </summary>
/// <remarks>
/// CF 只引用本契约程序集，不引用实现；换实现只改 DI 注册。
/// 当前实现为 <c>EmbeddedParserCodec</c>（OpenCim.Secs.Parser），解析失败由 CF 转原始帧兜底。
/// </remarks>
public interface ISecsCodec
{
    /// <summary>设备 → 内部：原始帧 → 类模型。</summary>
    /// <param name="frame">HSMS 原始帧（4 字节长度前缀 + 10 字节头 + body）。</param>
    /// <param name="ctx">会话上下文。</param>
    SecsMessage Decode(ReadOnlySpan<byte> frame, in SessionContext ctx);

    /// <summary>内部 → 设备：类模型 → 原始帧。</summary>
    /// <param name="message">SML 类模型。</param>
    /// <param name="ctx">会话上下文。</param>
    byte[] Encode(SecsMessage message, in SessionContext ctx);
}
