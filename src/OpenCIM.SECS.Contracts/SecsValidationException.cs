namespace OpenCim.Secs.Contracts;

/// <summary>
/// 类模型赋值/结构约束被违反时抛出的异常（如给列表赋标量值、值类型与格式不符）。
/// </summary>
public sealed class SecsValidationException : ArgumentException
{
    /// <summary>创建异常。</summary>
    public SecsValidationException()
    {
    }

    /// <summary>创建带消息的异常。</summary>
    public SecsValidationException(string message)
        : base(message)
    {
    }

    /// <summary>创建带消息与内部异常的异常。</summary>
    public SecsValidationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
