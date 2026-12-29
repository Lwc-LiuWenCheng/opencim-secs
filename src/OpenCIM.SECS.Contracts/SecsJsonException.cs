namespace OpenCim.Secs.Contracts;

/// <summary>
/// SML 类模型 JSON 契约（sml-class-model §6）解析或校验失败时抛出的异常。
/// </summary>
public sealed class SecsJsonException : FormatException
{
    /// <summary>创建异常。</summary>
    public SecsJsonException()
    {
    }

    /// <summary>创建带消息的异常。</summary>
    public SecsJsonException(string message)
        : base(message)
    {
    }

    /// <summary>创建带消息与内部异常的异常。</summary>
    public SecsJsonException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
