namespace OpenCim.Secs.Parser;

/// <summary>SML 解析选项（README §7.6 / §9）。</summary>
public sealed class SmlParserOptions
{
    /// <summary>默认选项。</summary>
    public static SmlParserOptions Default { get; } = new();

    /// <summary>最大嵌套深度（默认 32）。</summary>
    public int MaxDepth { get; init; } = 32;

    /// <summary>单个 LIST 的最大元素个数（默认 10000）。</summary>
    public int MaxElements { get; init; } = 10_000;

    /// <summary>单个字符串值的最大字节数（默认 4 MB）。</summary>
    public int MaxStringBytes { get; init; } = 4 * 1024 * 1024;
}
