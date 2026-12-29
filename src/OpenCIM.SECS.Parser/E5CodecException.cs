namespace OpenCim.Secs.Parser;

/// <summary>
/// E5 body 编解码失败时抛出的异常，携带字节偏移（README §8：错误必须可定位到具体字节偏移）。
/// </summary>
public sealed class E5CodecException : FormatException
{
    /// <summary>创建异常。</summary>
    public E5CodecException()
    {
    }

    /// <summary>创建带消息的异常。</summary>
    public E5CodecException(string message)
        : base(message)
    {
    }

    /// <summary>创建带消息与内部异常的异常。</summary>
    public E5CodecException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>创建带字节偏移的异常。</summary>
    public E5CodecException(string message, int offset)
        : base($"{message}（字节偏移 {offset}）")
    {
        Offset = offset;
    }

    /// <summary>创建带字节偏移与内部异常的异常。</summary>
    public E5CodecException(string message, int offset, Exception innerException)
        : base($"{message}（字节偏移 {offset}）", innerException)
    {
        Offset = offset;
    }

    /// <summary>出错的字节偏移；编码阶段无法定位时为 0。</summary>
    public int Offset { get; }
}
