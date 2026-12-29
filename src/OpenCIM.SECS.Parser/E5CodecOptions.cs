namespace OpenCim.Secs.Parser;

/// <summary>
/// E5 item 编解码选项（README §7.6 / SML 语法 §4.3）：深度、元素数与单 item 字节数上限。
/// </summary>
public sealed class E5CodecOptions
{
    /// <summary>默认选项。</summary>
    public static E5CodecOptions Default { get; } = new();

    /// <summary>最大嵌套深度（默认 32）。</summary>
    public int MaxDepth { get; init; } = 32;

    /// <summary>单个 LIST 的最大元素个数（默认 10000）。</summary>
    public int MaxElements { get; init; } = 10_000;

    /// <summary>单个 item 的最大 body 字节数（默认 4 MB，E5 硬上限为 16 MB）。</summary>
    public int MaxItemBytes { get; init; } = 4 * 1024 * 1024;

    /// <summary>CH2 未指定 LSH 时使用的默认编码码（默认 2 = UTF-8）。</summary>
    public ushort DefaultCh2EncodingCode { get; init; } = 2;
}
