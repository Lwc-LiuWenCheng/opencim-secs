namespace OpenCim.Secs.Contracts;

/// <summary>
/// SECS-II item（sml-class-model §3）：单类 + <see cref="SecsItemFormat"/> 判别。
/// </summary>
/// <remarks>
/// 模型允许修改（改值、加/删子项），但赋值即校验（D-1）：
/// 标量值必须与 <see cref="Format"/> 的 CLR 类型一致，列表只能通过 <see cref="Children"/> 修改。
/// 多值必须用强类型数组（V-1），单值不得用长度为 1 的数组代替（V-2）。
/// </remarks>
public sealed class SecsItem
{
    private readonly List<SecsItem>? _children;
    private object? _value;
    private ushort? _encodingCode;
    private int _byteLength;

    /// <summary>
    /// 构造标量 item。
    /// </summary>
    /// <param name="format">标量格式；不能是 <see cref="SecsItemFormat.L"/> 或 <see cref="SecsItemFormat.Unknown"/>。</param>
    /// <param name="value">按 §4.1 的 CLR 类型表给出的值；多值用强类型数组。</param>
    /// <exception cref="SecsValidationException">格式不允许标量、值类型不符或值非法。</exception>
    public SecsItem(SecsItemFormat format, object value)
    {
        if (format == SecsItemFormat.L)
        {
            throw new SecsValidationException("L 是列表，不能直接赋标量值；请使用 SecsItem.List(...)。");
        }

        if (format == SecsItemFormat.Unknown)
        {
            throw new SecsValidationException("未识别格式码必须用 SecsItem.Unknown(formatOctal, bytes) 构造。");
        }

        ValidateValue(format, value);
        Format = format;
        FormatOctal = SecsItemFormatInfo.GetOctal(format);
        _value = value;
    }

    private SecsItem(SecsItemFormat format, ushort formatOctal, object? value, List<SecsItem>? children)
    {
        Format = format;
        FormatOctal = formatOctal;
        _value = value;
        _children = children;
    }

    /// <summary>格式码；构造后只读。</summary>
    public SecsItemFormat Format { get; }

    /// <summary>
    /// 格式码的八进制显示值（如 <c>U4 → 54</c>；未识别格式为 E5 原始八进制码，如 <c>12</c>）。
    /// </summary>
    public ushort FormatOctal { get; }

    /// <summary>标量值；列表恒为 <see langword="null"/>。</summary>
    /// <exception cref="SecsValidationException">对列表赋值，或值类型/范围与 <see cref="Format"/> 不符。</exception>
    public object? Value
    {
        get => _value;
        set
        {
            if (Format == SecsItemFormat.L)
            {
                throw new SecsValidationException("L 是列表，不能赋标量值。");
            }

            if (Format == SecsItemFormat.Unknown)
            {
                RequireType<byte[]>(Format, value);
            }
            else
            {
                ValidateValue(Format, value);
            }

            _value = value;
        }
    }

    /// <summary>列表子项；仅 <see cref="SecsItemFormat.L"/> 可用，且始终非 null（空列表为空集合）。</summary>
    /// <exception cref="SecsValidationException">对标量访问子项。</exception>
    public List<SecsItem> Children =>
        _children ?? throw new SecsValidationException($"格式 {SecsItemFormatInfo.ToJsonName(Format)} 是标量，没有子项。");

    /// <summary>body 字节数：解码时记录，编码时重算；不作为编码输入（§4.3）。</summary>
    public int ByteLength
    {
        get => _byteLength;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _byteLength = value;
        }
    }

    /// <summary>CH2 的 LSH 编码值；仅 <see cref="SecsItemFormat.Ch2"/> 可用。</summary>
    /// <exception cref="SecsValidationException">对非 CH2 设置编码值。</exception>
    public ushort? EncodingCode
    {
        get => _encodingCode;
        set
        {
            if (value.HasValue && Format != SecsItemFormat.Ch2)
            {
                throw new SecsValidationException($"格式 {SecsItemFormatInfo.ToJsonName(Format)} 不支持 EncodingCode；只有 CH2 有 LSH 编码。");
            }

            _encodingCode = value;
        }
    }

    /// <summary>是否为列表。</summary>
    public bool IsList => Format == SecsItemFormat.L;

    /// <summary>是否为标量。</summary>
    public bool IsScalar => !IsList;

    /// <summary>值宽度（字节）；列表与未识别格式为 <see langword="null"/>。宽度由格式派生，不存储（§6.4）。</summary>
    public int? ValueWidth => SecsItemFormatInfo.GetValueWidth(Format);

    /// <summary>构造列表 item；子项可为空（空列表）。</summary>
    public static SecsItem List(params SecsItem[] children)
    {
        ArgumentNullException.ThrowIfNull(children);
        foreach (var child in children)
        {
            ArgumentNullException.ThrowIfNull(child);
        }

        return new SecsItem(
            SecsItemFormat.L,
            SecsItemFormatInfo.GetOctal(SecsItemFormat.L),
            value: null,
            new List<SecsItem>(children));
    }

    /// <summary>构造 E5 未识别格式的 item；原始字节按 <c>hex</c> 表达（§6.4）。</summary>
    /// <param name="formatOctal">原始格式码的八进制显示值（如 <c>12</c>）。</param>
    /// <param name="bytes">该 item 的原始 body 字节。</param>
    /// <exception cref="ArgumentNullException"><paramref name="bytes"/> 为 null。</exception>
    /// <exception cref="ArgumentOutOfRangeException">八进制值非法或对应已知格式。</exception>
    public static SecsItem Unknown(ushort formatOctal, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var rawFormatCode = SecsItemFormatInfo.FromOctalValue(formatOctal);
        if (rawFormatCode <= 0x3F && SecsItemFormatInfo.IsKnown((SecsItemFormat)rawFormatCode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(formatOctal),
                formatOctal,
                $"格式码 {formatOctal} 对应已知格式，请使用 SecsItem(SecsItemFormat, object) 构造。");
        }

        return new SecsItem(SecsItemFormat.Unknown, formatOctal, bytes, children: null);
    }

    private static void ValidateValue(SecsItemFormat format, object? value)
    {
        if (value is null)
        {
            throw new SecsValidationException(
                $"格式 {SecsItemFormatInfo.ToJsonName(format)} 的值不能为 null；多值空集请使用长度 0 的强类型数组（§12-9）。");
        }

        switch (format)
        {
            case SecsItemFormat.B:
                RequireType<byte[]>(format, value);
                return;
            case SecsItemFormat.Boolean:
                RequireScalarOrArray<bool>(format, value);
                return;
            case SecsItemFormat.A:
            case SecsItemFormat.J:
            case SecsItemFormat.Ch2:
                if (value is string or byte[])
                {
                    return;
                }

                throw TypeError(format, value);
            case SecsItemFormat.I1:
                RequireScalarOrArray<sbyte>(format, value);
                return;
            case SecsItemFormat.I2:
                RequireScalarOrArray<short>(format, value);
                return;
            case SecsItemFormat.I4:
                RequireScalarOrArray<int>(format, value);
                return;
            case SecsItemFormat.I8:
                RequireScalarOrArray<long>(format, value);
                return;
            case SecsItemFormat.U1:
                RequireScalarOrArray<byte>(format, value);
                return;
            case SecsItemFormat.U2:
                RequireScalarOrArray<ushort>(format, value);
                return;
            case SecsItemFormat.U4:
                RequireScalarOrArray<uint>(format, value);
                return;
            case SecsItemFormat.U8:
                RequireScalarOrArray<ulong>(format, value);
                return;
            case SecsItemFormat.F4:
                RequireScalarOrArray<float>(format, value);
                return;
            case SecsItemFormat.F8:
                RequireScalarOrArray<double>(format, value);
                return;
            default:
                throw new SecsValidationException($"格式 {format} 不是标量格式，不能赋值。");
        }
    }

    private static void RequireType<T>(SecsItemFormat format, object? value)
    {
        if (value is not T)
        {
            throw TypeError(format, value);
        }
    }

    private static void RequireScalarOrArray<T>(SecsItemFormat format, object value)
    {
        if (value is T)
        {
            return;
        }

        if (value is T[] array)
        {
            if (array.Length == 1)
            {
                throw new SecsValidationException(
                    $"格式 {SecsItemFormatInfo.ToJsonName(format)} 的单值不得用长度为 1 的数组表示（V-2）；"
                    + "请直接给标量，或给长度 0 / 大于 1 的强类型数组。");
            }

            return;
        }

        throw TypeError(format, value);
    }

    private static SecsValidationException TypeError(SecsItemFormat format, object? value)
    {
        var actual = value is null ? "null" : value.GetType().Name;
        return new SecsValidationException(
            $"格式 {SecsItemFormatInfo.ToJsonName(format)} 期望 {ExpectedClrType(format)}，实际 {actual}。");
    }

    private static string ExpectedClrType(SecsItemFormat format) => format switch
    {
        SecsItemFormat.B or SecsItemFormat.Unknown => "byte[]",
        SecsItemFormat.Boolean => "bool 或 bool[]",
        SecsItemFormat.A or SecsItemFormat.J or SecsItemFormat.Ch2 => "string 或 byte[]",
        SecsItemFormat.I1 => "sbyte 或 sbyte[]",
        SecsItemFormat.I2 => "short 或 short[]",
        SecsItemFormat.I4 => "int 或 int[]",
        SecsItemFormat.I8 => "long 或 long[]",
        SecsItemFormat.U1 => "byte 或 byte[]",
        SecsItemFormat.U2 => "ushort 或 ushort[]",
        SecsItemFormat.U4 => "uint 或 uint[]",
        SecsItemFormat.U8 => "ulong 或 ulong[]",
        SecsItemFormat.F4 => "float 或 float[]",
        SecsItemFormat.F8 => "double 或 double[]",
        _ => "标量值",
    };
}
