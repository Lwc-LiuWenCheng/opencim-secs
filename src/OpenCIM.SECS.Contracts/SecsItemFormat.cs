namespace OpenCim.Secs.Contracts;

/// <summary>
/// SECS-II item 格式码（E5 的 6 位格式码数值，不是八进制显示值）。
/// </summary>
/// <remarks>
/// 枚举值直接对应 E5 格式码的位模式，便于解析器从字节还原格式；
/// 八进制显示值（如 <c>U4 = 54</c>）由 <see cref="SecsItemFormatInfo.GetOctal"/> 派生。
/// </remarks>
public enum SecsItemFormat : ushort
{
    /// <summary>列表（octal 00）。</summary>
    L = 0x00,

    /// <summary>二进制（octal 10），值载体为 <see cref="byte"/>[]。</summary>
    B = 0x08,

    /// <summary>布尔（octal 11），值载体为 <see cref="bool"/> 或 <see cref="bool"/>[]。</summary>
    Boolean = 0x09,

    /// <summary>ASCII（octal 20），值载体为 <see cref="string"/> 或 <see cref="byte"/>[]。</summary>
    A = 0x10,

    /// <summary>JIS-8（octal 21），值载体为 <see cref="string"/> 或 <see cref="byte"/>[]。</summary>
    J = 0x11,

    /// <summary>双字节字符（octal 22），值载体为 <see cref="string"/> 或 <see cref="byte"/>[]。</summary>
    Ch2 = 0x12,

    /// <summary>8 字节有符号整数（octal 30）。</summary>
    I8 = 0x18,

    /// <summary>1 字节有符号整数（octal 31）。</summary>
    I1 = 0x19,

    /// <summary>2 字节有符号整数（octal 32）。</summary>
    I2 = 0x1A,

    /// <summary>4 字节有符号整数（octal 34）。</summary>
    I4 = 0x1C,

    /// <summary>8 字节浮点（octal 40）。</summary>
    F8 = 0x20,

    /// <summary>4 字节浮点（octal 44）。</summary>
    F4 = 0x24,

    /// <summary>8 字节无符号整数（octal 50）。</summary>
    U8 = 0x28,

    /// <summary>1 字节无符号整数（octal 51）。</summary>
    U1 = 0x29,

    /// <summary>2 字节无符号整数（octal 52）。</summary>
    U2 = 0x2A,

    /// <summary>4 字节无符号整数（octal 54）。</summary>
    U4 = 0x2C,

    /// <summary>E5 未定义的格式码；原始八进制码保存在 <see cref="SecsItem.FormatOctal"/>。</summary>
    Unknown = 0xFFFF,
}

/// <summary>
/// <see cref="SecsItemFormat"/> 的派生信息：JSON 名称、八进制显示值、值宽度。
/// </summary>
/// <remarks>
/// 宽度由格式码唯一决定，模型与 JSON 契约都不保存宽度字段（sml-class-model §6.4）。
/// </remarks>
public static class SecsItemFormatInfo
{
    /// <summary>格式码对应的值宽度（字节）；列表与未识别格式返回 <see langword="null"/>。</summary>
    public static int? GetValueWidth(SecsItemFormat format) => format switch
    {
        SecsItemFormat.B or SecsItemFormat.Boolean or
        SecsItemFormat.A or SecsItemFormat.J => 1,
        SecsItemFormat.Ch2 => 2,
        SecsItemFormat.I1 or SecsItemFormat.U1 => 1,
        SecsItemFormat.I2 or SecsItemFormat.U2 => 2,
        SecsItemFormat.I4 or SecsItemFormat.U4 or SecsItemFormat.F4 => 4,
        SecsItemFormat.I8 or SecsItemFormat.U8 or SecsItemFormat.F8 => 8,
        _ => null,
    };

    /// <summary>是否为本契约认识的 E5 格式码（<see cref="SecsItemFormat.Unknown"/> 返回 <see langword="false"/>）。</summary>
    public static bool IsKnown(SecsItemFormat format) => format is
        SecsItemFormat.L or SecsItemFormat.B or SecsItemFormat.Boolean or
        SecsItemFormat.A or SecsItemFormat.J or SecsItemFormat.Ch2 or
        SecsItemFormat.I1 or SecsItemFormat.I2 or SecsItemFormat.I4 or SecsItemFormat.I8 or
        SecsItemFormat.U1 or SecsItemFormat.U2 or SecsItemFormat.U4 or SecsItemFormat.U8 or
        SecsItemFormat.F4 or SecsItemFormat.F8;

    /// <summary>格式码的八进制显示值（如 <c>U4 → 54</c>）；未识别格式请直接使用 <see cref="SecsItem.FormatOctal"/>。</summary>
    /// <exception cref="ArgumentException">格式为 <see cref="SecsItemFormat.Unknown"/> 或未定义值。</exception>
    public static ushort GetOctal(SecsItemFormat format)
    {
        if (!IsKnown(format))
        {
            throw new ArgumentException($"格式 {format} 没有固定的八进制码；未识别格式请使用 SecsItem.FormatOctal。", nameof(format));
        }

        return ToOctalValue((ushort)format);
    }

    /// <summary>6 位格式码（0–63）→ 八进制显示值（如 <c>10 → 12</c>）。</summary>
    /// <exception cref="ArgumentOutOfRangeException">格式码超出 6 位。</exception>
    public static ushort ToOctalValue(ushort rawFormatCode)
    {
        if (rawFormatCode > 0x3F)
        {
            throw new ArgumentOutOfRangeException(nameof(rawFormatCode), rawFormatCode, "E5 格式码必须为 6 位（0–63）。");
        }

        ushort octal = 0;
        ushort scale = 1;
        var remaining = rawFormatCode;
        while (remaining != 0)
        {
            octal = (ushort)(octal + ((remaining & 0x7) * scale));
            remaining >>= 3;
            scale = (ushort)(scale * 10);
        }

        return octal;
    }

    /// <summary>八进制显示值（如 <c>12</c>）→ 6 位格式码（<c>10</c>）。</summary>
    /// <exception cref="ArgumentOutOfRangeException">显示值含非八进制数字或超出 6 位。</exception>
    public static ushort FromOctalValue(ushort formatOctal)
    {
        if (formatOctal > 77)
        {
            throw new ArgumentOutOfRangeException(nameof(formatOctal), formatOctal, "E5 格式码的八进制显示值最大为 77。");
        }

        ushort raw = 0;
        ushort scale = 1;
        var remaining = formatOctal;
        while (remaining != 0)
        {
            var digit = remaining % 10;
            if (digit > 7)
            {
                throw new ArgumentOutOfRangeException(nameof(formatOctal), formatOctal, "格式码不是合法的八进制显示值。");
            }

            raw = (ushort)(raw + (digit * scale));
            remaining /= 10;
            scale = (ushort)(scale * 8);
        }

        return raw;
    }

    /// <summary>格式的 JSON 名称；未识别格式为 <c>"?"</c>。</summary>
    public static string ToJsonName(SecsItemFormat format) => format switch
    {
        SecsItemFormat.L => "L",
        SecsItemFormat.B => "B",
        SecsItemFormat.Boolean => "BOOLEAN",
        SecsItemFormat.A => "A",
        SecsItemFormat.J => "J",
        SecsItemFormat.Ch2 => "CH2",
        SecsItemFormat.I1 => "I1",
        SecsItemFormat.I2 => "I2",
        SecsItemFormat.I4 => "I4",
        SecsItemFormat.I8 => "I8",
        SecsItemFormat.U1 => "U1",
        SecsItemFormat.U2 => "U2",
        SecsItemFormat.U4 => "U4",
        SecsItemFormat.U8 => "U8",
        SecsItemFormat.F4 => "F4",
        SecsItemFormat.F8 => "F8",
        SecsItemFormat.Unknown => "?",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "未定义的 SecsItemFormat 枚举值。"),
    };

    /// <summary>JSON 名称（不区分大小写）→ 格式枚举；<c>"?"</c> 不在此解析（需配合 <c>fmtOctal</c>）。</summary>
    public static bool TryParseJsonName(string name, out SecsItemFormat format)
    {
        ArgumentNullException.ThrowIfNull(name);
        switch (name.ToUpperInvariant())
        {
            case "L": format = SecsItemFormat.L; return true;
            case "B": format = SecsItemFormat.B; return true;
            case "BOOLEAN": format = SecsItemFormat.Boolean; return true;
            case "A": format = SecsItemFormat.A; return true;
            case "J": format = SecsItemFormat.J; return true;
            case "CH2": format = SecsItemFormat.Ch2; return true;
            case "I1": format = SecsItemFormat.I1; return true;
            case "I2": format = SecsItemFormat.I2; return true;
            case "I4": format = SecsItemFormat.I4; return true;
            case "I8": format = SecsItemFormat.I8; return true;
            case "U1": format = SecsItemFormat.U1; return true;
            case "U2": format = SecsItemFormat.U2; return true;
            case "U4": format = SecsItemFormat.U4; return true;
            case "U8": format = SecsItemFormat.U8; return true;
            case "F4": format = SecsItemFormat.F4; return true;
            case "F8": format = SecsItemFormat.F8; return true;
            default: format = default; return false;
        }
    }
}
