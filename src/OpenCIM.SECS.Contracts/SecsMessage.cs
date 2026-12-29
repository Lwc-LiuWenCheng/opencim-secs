namespace OpenCim.Secs.Contracts;

/// <summary>
/// SECS 数据消息（sml-class-model §2）：头 + 可选 body。
/// </summary>
/// <remarks>
/// 仅头消息（S1F1、S6F0 等）的 <see cref="Body"/> 为 <see langword="null"/>。
/// HSMS 控制消息使用独立的 <see cref="HsmsControlMessage"/>，不套用本类型。
/// </remarks>
public sealed class SecsMessage
{
    /// <summary>创建消息。</summary>
    /// <exception cref="ArgumentNullException"><paramref name="header"/> 为 null。</exception>
    public SecsMessage(SecsHeader header, SecsItem? body = null)
    {
        ArgumentNullException.ThrowIfNull(header);
        Header = header;
        Body = body;
    }

    /// <summary>消息头。</summary>
    public SecsHeader Header { get; set; }

    /// <summary>消息体；无正文时为 <see langword="null"/>。</summary>
    public SecsItem? Body { get; set; }

    /// <summary>是否为仅头消息（Body == null）。</summary>
    public bool IsHeaderOnly => Body is null;
}
