namespace OpenCim.Secs.Parser;

/// <summary>EmbeddedParserCodec 的失败分类（session-routing §13.2：解析失败必须可分类）。</summary>
public enum SecsCodecErrorKind
{
    /// <summary>帧短于 4 字节长度前缀 + 10 字节头。</summary>
    FrameTooShort,

    /// <summary>长度前缀与实际帧长不符，或小于 10。</summary>
    LengthMismatch,

    /// <summary>PType 不是 0（SECS-II）。</summary>
    UnsupportedPType,

    /// <summary>SType 未定义，或 SecsMessage 路径不能承载控制消息。</summary>
    UnsupportedSType,

    /// <summary>控制消息只能由 ISecsCodec.DecodeControl 处理，数据路径拒绝。</summary>
    ControlMessage,

    /// <summary>E5 body 解析/编码失败。</summary>
    ParseError,
}

/// <summary>
/// <see cref="EmbeddedParserCodec"/> 的失败异常：带分类与字节偏移。
/// </summary>
public sealed class SecsCodecException : FormatException
{
    /// <summary>创建异常。</summary>
    public SecsCodecException()
    {
    }

    /// <summary>创建带消息的异常。</summary>
    public SecsCodecException(string message)
        : base(message)
    {
    }

    /// <summary>创建带消息与内部异常的异常。</summary>
    public SecsCodecException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>创建带分类与字节偏移的异常。</summary>
    public SecsCodecException(SecsCodecErrorKind kind, string message, int offset = 0)
        : base($"{kind}: {message}（字节偏移 {offset}）")
    {
        Kind = kind;
        Offset = offset;
    }

    /// <summary>创建带分类、字节偏移与内部异常的异常。</summary>
    public SecsCodecException(SecsCodecErrorKind kind, string message, int offset, Exception innerException)
        : base($"{kind}: {message}（字节偏移 {offset}）", innerException)
    {
        Kind = kind;
        Offset = offset;
    }

    /// <summary>失败分类。</summary>
    public SecsCodecErrorKind Kind { get; }

    /// <summary>出错的帧字节偏移；无法定位时为 0。</summary>
    public int Offset { get; }
}
