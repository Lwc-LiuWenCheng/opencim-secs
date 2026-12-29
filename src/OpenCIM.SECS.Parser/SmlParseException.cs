namespace OpenCim.Secs.Parser;

/// <summary>
/// SML 语法/语义错误（README §8）：必须能定位到行、列与字符偏移。
/// </summary>
public sealed class SmlParseException : FormatException
{
    /// <summary>创建异常。</summary>
    public SmlParseException()
    {
    }

    /// <summary>创建带消息的异常。</summary>
    public SmlParseException(string message)
        : base(message)
    {
    }

    /// <summary>创建带消息与内部异常的异常。</summary>
    public SmlParseException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>创建带位置信息的异常。</summary>
    public SmlParseException(string message, int line, int column, int offset)
        : base($"{message}（第 {line} 行第 {column} 列，字符偏移 {offset}）")
    {
        Line = line;
        Column = column;
        Offset = offset;
    }

    /// <summary>行号（1 起）。</summary>
    public int Line { get; }

    /// <summary>列号（1 起）。</summary>
    public int Column { get; }

    /// <summary>字符偏移（0 起）。</summary>
    public int Offset { get; }
}
