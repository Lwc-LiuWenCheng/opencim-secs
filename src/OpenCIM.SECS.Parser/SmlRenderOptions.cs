namespace OpenCim.Secs.Parser;

/// <summary>SML 渲染选项（README §9）：缩进、日志截断与十六进制转储上限。</summary>
public sealed class SmlRenderOptions
{
    /// <summary>默认选项。</summary>
    public static SmlRenderOptions Default { get; } = new();

    /// <summary>规范形式每级缩进宽度（默认 2 空格）。</summary>
    public int IndentWidth { get; init; } = 2;

    /// <summary>紧凑形式的最大字符数；0 表示不截断（默认 512）。</summary>
    public int MaxCompactLength { get; init; } = 512;

    /// <summary>十六进制转储的最大字节数；0 表示不截断（默认 256）。</summary>
    public int MaxHexBytes { get; init; } = 256;

    /// <summary>十六进制转储每行字节数（默认 16）。</summary>
    public int HexBytesPerLine { get; init; } = 16;

    /// <summary>规范形式是否输出头属性（sid/sysb/ptype/stype；默认 false）。</summary>
    public bool IncludeHeaderAttributes { get; init; }
}
