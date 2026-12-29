namespace OpenCim.Secs.Parser;

/// <summary>SML 输出形式（sml-syntax-reference §9）。</summary>
public enum SmlForm
{
    /// <summary>规范多行形式：文档、工单、测试用例、人工核对。</summary>
    Canonical = 0,

    /// <summary>紧凑单行形式：日志、时间线、看板。</summary>
    Compact = 1,

    /// <summary>十六进制形式：字节级排错。</summary>
    Hex = 2,
}
