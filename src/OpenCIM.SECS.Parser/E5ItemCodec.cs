using System.Buffers.Binary;
using System.Text;
using OpenCim.Secs.Contracts;

namespace OpenCim.Secs.Parser;

/// <summary>
/// E5 item 编解码（SEMI E5 §9；README §7 / SML 语法 §10）：模型 ↔ body 字节。
/// </summary>
/// <remarks>
/// <para>item 布局：format byte（高 6 位格式码、低 2 位 length 字段字节数）+ length（1–3 字节，大端）+ body。</para>
/// <para>LIST 的 length 是元素个数，其余 item 的 length 是 body 字节数；CH2 的 body 以 2 字节 LSH 开头，
/// LSH 计入 length。</para>
/// <para>本类只处理单条消息的 body（根 item）；4 字节帧长度与 10 字节 HSMS 头由连接器/上层组装（README §3）。</para>
/// </remarks>
public static class E5ItemCodec
{
    private const int MaxFormatCode = 0x3F;
    private const int MaxLengthValue = 0xFF_FFFF;

    /// <summary>把模型根 item 编码为 body 字节。</summary>
    /// <exception cref="ArgumentNullException"><paramref name="item"/> 为 null。</exception>
    /// <exception cref="E5CodecException">深度 / 元素数 / 字节数超限，或值无法编码。</exception>
    public static byte[] Encode(SecsItem item, E5CodecOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        return EncodeItem(item, depth: 0, options ?? E5CodecOptions.Default);
    }

    /// <summary>把 body 字节解码为一个根 item；必须恰好消费完整个 body。</summary>
    /// <exception cref="E5CodecException">畸形格式、数据不足、多余数据或超限。</exception>
    public static SecsItem Decode(ReadOnlySpan<byte> body, E5CodecOptions? options = null)
    {
        var effective = options ?? E5CodecOptions.Default;
        var offset = 0;
        var item = DecodeItem(body, ref offset, depth: 0, effective);
        if (offset != body.Length)
        {
            throw new E5CodecException($"多余数据：解码消费 {offset} 字节，body 共 {body.Length} 字节。", offset);
        }

        return item;
    }

    private static byte[] EncodeItem(SecsItem item, int depth, E5CodecOptions options)
    {
        if (depth > options.MaxDepth)
        {
            throw new E5CodecException($"嵌套深度 {depth} 超过上限 {options.MaxDepth}。", 0);
        }

        var (formatCode, body) = EncodeContent(item, depth, options);
        if (body.Length > options.MaxItemBytes)
        {
            throw new E5CodecException(
                $"item body {body.Length} 字节超过上限 {options.MaxItemBytes} 字节。",
                0);
        }

        var lengthValue = item.IsList ? item.Children.Count : body.Length;
        var lengthWidth = GetLengthWidth(lengthValue);
        var result = new byte[1 + lengthWidth + body.Length];
        result[0] = (byte)((formatCode << 2) | lengthWidth);
        WriteLength(result.AsSpan(1, lengthWidth), lengthValue);
        body.CopyTo(result.AsSpan(1 + lengthWidth));
        return result;
    }

    private static (int FormatCode, byte[] Body) EncodeContent(SecsItem item, int depth, E5CodecOptions options)
    {
        if (item.Format == SecsItemFormat.L)
        {
            var children = item.Children;
            if (children.Count > options.MaxElements)
            {
                throw new E5CodecException(
                    $"LIST 元素数 {children.Count} 超过上限 {options.MaxElements}。",
                    0);
            }

            var parts = new byte[children.Count][];
            var total = 0;
            for (var i = 0; i < children.Count; i++)
            {
                parts[i] = EncodeItem(children[i], depth + 1, options);
                total += parts[i].Length;
                if (total > options.MaxItemBytes)
                {
                    throw new E5CodecException(
                        $"LIST body 超过上限 {options.MaxItemBytes} 字节。",
                        0);
                }
            }

            var body = new byte[total];
            var offset = 0;
            foreach (var part in parts)
            {
                part.CopyTo(body.AsSpan(offset));
                offset += part.Length;
            }

            return (0, body);
        }

        if (item.Format == SecsItemFormat.Unknown)
        {
            var raw = RequireBytes(item.Value);
            if (raw.Length > options.MaxItemBytes)
            {
                throw new E5CodecException($"未知格式 item body {raw.Length} 字节超过上限。", 0);
            }

            var code = SecsItemFormatInfo.FromOctalValue(item.FormatOctal);
            return (code, raw);
        }

        var scalarBody = EncodeScalarBody(item, options);
        return ((int)item.Format, scalarBody);
    }

    private static byte[] EncodeScalarBody(SecsItem item, E5CodecOptions options) => item.Format switch
    {
        SecsItemFormat.B => RequireBytes(item.Value),
        SecsItemFormat.Boolean => EncodeBooleans(item.Value),
        SecsItemFormat.A or SecsItemFormat.J => EncodeText(item.Value),
        SecsItemFormat.Ch2 => EncodeCh2(item, options),
        SecsItemFormat.I1 => EncodeSignedBytes(item.Value, width: 1),
        SecsItemFormat.I2 => EncodeSignedBytes(item.Value, width: 2),
        SecsItemFormat.I4 => EncodeSignedBytes(item.Value, width: 4),
        SecsItemFormat.I8 => EncodeSignedBytes(item.Value, width: 8),
        SecsItemFormat.U1 => EncodeUnsignedBytes(item.Value, width: 1),
        SecsItemFormat.U2 => EncodeUnsignedBytes(item.Value, width: 2),
        SecsItemFormat.U4 => EncodeUnsignedBytes(item.Value, width: 4),
        SecsItemFormat.U8 => EncodeUnsignedBytes(item.Value, width: 8),
        SecsItemFormat.F4 => EncodeFloats(item.Value, width: 4),
        SecsItemFormat.F8 => EncodeFloats(item.Value, width: 8),
        _ => throw new E5CodecException($"格式 {item.Format} 不支持编码。", 0),
    };

    private static byte[] EncodeBooleans(object? value)
    {
        if (value is bool flag)
        {
            return [flag ? (byte)1 : (byte)0];
        }

        if (value is bool[] flags)
        {
            var bytes = new byte[flags.Length];
            for (var i = 0; i < flags.Length; i++)
            {
                bytes[i] = flags[i] ? (byte)1 : (byte)0;
            }

            return bytes;
        }

        throw new E5CodecException("BOOLEAN 值必须是 bool 或 bool[]。", 0);
    }

    private static byte[] EncodeText(object? value) => value switch
    {
        string text => Encoding.UTF8.GetBytes(text),
        byte[] bytes => bytes,
        _ => throw new E5CodecException("A/J 值必须是 string 或 byte[]。", 0),
    };

    private static byte[] EncodeCh2(SecsItem item, E5CodecOptions options)
    {
        var encodingCode = item.EncodingCode ?? options.DefaultCh2EncodingCode;
        var textBytes = item.Value switch
        {
            string text => EncodeCh2Text(text, encodingCode),
            byte[] bytes => bytes,
            _ => throw new E5CodecException("CH2 值必须是 string 或 byte[]。", 0),
        };

        var body = new byte[2 + textBytes.Length];
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(0, 2), encodingCode);
        textBytes.CopyTo(body.AsSpan(2));
        return body;
    }

    private static byte[] EncodeCh2Text(string text, ushort encodingCode)
    {
        var encoding = encodingCode switch
        {
            1 => Encoding.BigEndianUnicode,
            2 => Encoding.UTF8,
            3 => Encoding.ASCII,
            _ => throw new E5CodecException(
                $"CH2 的 LSH={encodingCode} 不支持用 string 编码；请赋 byte[] 保留原始字节。",
                0),
        };
        return encoding.GetBytes(text);
    }

    private static byte[] EncodeSignedBytes(object? value, int width)
    {
        var buffer = new List<byte>();
        switch (value)
        {
            case sbyte v when width == 1:
                buffer.Add((byte)v);
                break;
            case short v when width == 2:
                AppendBigEndian(buffer, v, width);
                break;
            case int v when width == 4:
                AppendBigEndian(buffer, v, width);
                break;
            case long v when width == 8:
                AppendBigEndian(buffer, v, width);
                break;
            case sbyte[] values when width == 1:
                foreach (var v in values)
                {
                    buffer.Add((byte)v);
                }

                break;
            case short[] values when width == 2:
                foreach (var v in values)
                {
                    AppendBigEndian(buffer, v, width);
                }

                break;
            case int[] values when width == 4:
                foreach (var v in values)
                {
                    AppendBigEndian(buffer, v, width);
                }

                break;
            case long[] values when width == 8:
                foreach (var v in values)
                {
                    AppendBigEndian(buffer, v, width);
                }

                break;
            default:
                throw new E5CodecException($"有符号整数格式宽度 {width} 的值类型不匹配。", 0);
        }

        return buffer.ToArray();
    }

    private static byte[] EncodeUnsignedBytes(object? value, int width)
    {
        var buffer = new List<byte>();
        switch (value)
        {
            case byte v when width == 1:
                buffer.Add(v);
                break;
            case ushort v when width == 2:
                AppendBigEndian(buffer, (ulong)v, width);
                break;
            case uint v when width == 4:
                AppendBigEndian(buffer, (ulong)v, width);
                break;
            case ulong v when width == 8:
                AppendBigEndian(buffer, v, width);
                break;
            case byte[] values when width == 1:
                buffer.AddRange(values);
                break;
            case ushort[] values when width == 2:
                foreach (var v in values)
                {
                    AppendBigEndian(buffer, v, width);
                }

                break;
            case uint[] values when width == 4:
                foreach (var v in values)
                {
                    AppendBigEndian(buffer, v, width);
                }

                break;
            case ulong[] values when width == 8:
                foreach (var v in values)
                {
                    AppendBigEndian(buffer, v, width);
                }

                break;
            default:
                throw new E5CodecException($"无符号整数格式宽度 {width} 的值类型不匹配。", 0);
        }

        return buffer.ToArray();
    }

    private static byte[] EncodeFloats(object? value, int width)
    {
        var buffer = new List<byte>();
        switch (value)
        {
            case float v when width == 4:
                AppendBigEndian(buffer, v);
                break;
            case double v when width == 8:
                AppendBigEndian(buffer, v);
                break;
            case float[] values when width == 4:
                foreach (var v in values)
                {
                    AppendBigEndian(buffer, v);
                }

                break;
            case double[] values when width == 8:
                foreach (var v in values)
                {
                    AppendBigEndian(buffer, v);
                }

                break;
            default:
                throw new E5CodecException($"浮点格式宽度 {width} 的值类型不匹配。", 0);
        }

        return buffer.ToArray();
    }

    private static void AppendBigEndian(List<byte> buffer, long value, int width)
    {
        for (var shift = (width - 1) * 8; shift >= 0; shift -= 8)
        {
            buffer.Add((byte)(value >> shift));
        }
    }

    private static void AppendBigEndian(List<byte> buffer, ulong value, int width)
    {
        for (var shift = (width - 1) * 8; shift >= 0; shift -= 8)
        {
            buffer.Add((byte)(value >> shift));
        }
    }

    private static void AppendBigEndian(List<byte> buffer, float value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteSingleBigEndian(bytes, value);
        foreach (var b in bytes)
        {
            buffer.Add(b);
        }
    }

    private static void AppendBigEndian(List<byte> buffer, double value)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(bytes, value);
        foreach (var b in bytes)
        {
            buffer.Add(b);
        }
    }

    private static SecsItem DecodeItem(ReadOnlySpan<byte> data, ref int offset, int depth, E5CodecOptions options)
    {
        if (depth > options.MaxDepth)
        {
            throw new E5CodecException($"嵌套深度 {depth} 超过上限 {options.MaxDepth}。", offset);
        }

        var start = offset;
        if (offset >= data.Length)
        {
            throw new E5CodecException("数据不足：缺少 format byte。", offset);
        }

        var formatByte = data[offset++];
        var formatCode = formatByte >> 2;
        var lengthWidth = formatByte & 0x03;
        if (lengthWidth == 0)
        {
            throw new E5CodecException("length 字段宽度位为 00（E5 §9.2.1 非法）。", start);
        }

        if (offset + lengthWidth > data.Length)
        {
            throw new E5CodecException("数据不足：length 字段不完整。", offset);
        }

        var length = ReadLength(data.Slice(offset, lengthWidth));
        offset += lengthWidth;
        var bodyStart = offset;

        if (formatCode == 0)
        {
            if (length > options.MaxElements)
            {
                throw new E5CodecException(
                    $"LIST 元素数 {length} 超过上限 {options.MaxElements}。",
                    start);
            }

            var children = new List<SecsItem>(length);
            for (var i = 0; i < length; i++)
            {
                children.Add(DecodeItem(data, ref offset, depth + 1, options));
            }

            var list = SecsItem.List(children.ToArray());
            list.ByteLength = offset - bodyStart;
            return list;
        }

        if (length > options.MaxItemBytes)
        {
            throw new E5CodecException(
                $"item body {length} 字节超过上限 {options.MaxItemBytes} 字节。",
                start);
        }

        if (offset + length > data.Length)
        {
            throw new E5CodecException(
                $"数据不足：声明 {length} 字节，实际剩余 {data.Length - offset} 字节。",
                offset);
        }

        var body = data.Slice(offset, length);
        offset += length;
        var item = DecodeScalar(formatCode, body, options, start);
        item.ByteLength = offset - bodyStart;
        return item;
    }

    private static SecsItem DecodeScalar(int formatCode, ReadOnlySpan<byte> body, E5CodecOptions options, int start)
    {
        if (!SecsItemFormatInfo.IsKnown((SecsItemFormat)formatCode))
        {
            var octal = SecsItemFormatInfo.ToOctalValue((ushort)formatCode);
            return SecsItem.Unknown(octal, body.ToArray());
        }

        var format = (SecsItemFormat)formatCode;
        return format switch
        {
            SecsItemFormat.B => new SecsItem(format, body.ToArray()),
            SecsItemFormat.A or SecsItemFormat.J => new SecsItem(format, body.ToArray()),
            SecsItemFormat.Ch2 => DecodeCh2(body, start),
            SecsItemFormat.Boolean => DecodeBooleans(body),
            SecsItemFormat.I1 => DecodeSigned(body, format, 1),
            SecsItemFormat.I2 => DecodeSigned(body, format, 2),
            SecsItemFormat.I4 => DecodeSigned(body, format, 4),
            SecsItemFormat.I8 => DecodeSigned(body, format, 8),
            SecsItemFormat.U1 => DecodeUnsigned(body, format, 1),
            SecsItemFormat.U2 => DecodeUnsigned(body, format, 2),
            SecsItemFormat.U4 => DecodeUnsigned(body, format, 4),
            SecsItemFormat.U8 => DecodeUnsigned(body, format, 8),
            SecsItemFormat.F4 => DecodeFloats(body, format, 4),
            SecsItemFormat.F8 => DecodeFloats(body, format, 8),
            _ => throw new E5CodecException($"格式 {format} 不支持解码。", start),
        };
    }

    private static SecsItem DecodeCh2(ReadOnlySpan<byte> body, int start)
    {
        if (body.Length < 2)
        {
            throw new E5CodecException($"CH2 的 body 只有 {body.Length} 字节，少于 LSH 的 2 字节。", start);
        }

        var encodingCode = BinaryPrimitives.ReadUInt16BigEndian(body);
        var item = new SecsItem(SecsItemFormat.Ch2, body[2..].ToArray())
        {
            EncodingCode = encodingCode,
        };
        return item;
    }

    private static SecsItem DecodeBooleans(ReadOnlySpan<byte> body)
    {
        if (body.Length == 1)
        {
            return new SecsItem(SecsItemFormat.Boolean, body[0] != 0);
        }

        var values = new bool[body.Length];
        for (var i = 0; i < body.Length; i++)
        {
            values[i] = body[i] != 0;
        }

        return new SecsItem(SecsItemFormat.Boolean, values);
    }

    private static SecsItem DecodeSigned(ReadOnlySpan<byte> body, SecsItemFormat format, int width)
    {
        ValidateWidth(body, width, format);
        var count = body.Length / width;
        if (count == 1)
        {
            return new SecsItem(format, ReadSignedScalar(body, width));
        }

        return BuildSignedArray(body, format, width, count);
    }

    private static SecsItem BuildSignedArray(ReadOnlySpan<byte> body, SecsItemFormat format, int width, int count)
    {
        switch (width)
        {
            case 1:
            {
                var values = new sbyte[count];
                for (var i = 0; i < count; i++)
                {
                    values[i] = (sbyte)body[i];
                }

                return new SecsItem(format, values);
            }

            case 2:
            {
                var values = new short[count];
                for (var i = 0; i < count; i++)
                {
                    values[i] = BinaryPrimitives.ReadInt16BigEndian(body.Slice(i * 2, 2));
                }

                return new SecsItem(format, values);
            }

            case 4:
            {
                var values = new int[count];
                for (var i = 0; i < count; i++)
                {
                    values[i] = BinaryPrimitives.ReadInt32BigEndian(body.Slice(i * 4, 4));
                }

                return new SecsItem(format, values);
            }

            default:
            {
                var values = new long[count];
                for (var i = 0; i < count; i++)
                {
                    values[i] = BinaryPrimitives.ReadInt64BigEndian(body.Slice(i * 8, 8));
                }

                return new SecsItem(format, values);
            }
        }
    }

    private static object ReadSignedScalar(ReadOnlySpan<byte> body, int width)
    {
        if (width == 1)
        {
            return (sbyte)body[0];
        }

        if (width == 2)
        {
            return BinaryPrimitives.ReadInt16BigEndian(body);
        }

        if (width == 4)
        {
            return BinaryPrimitives.ReadInt32BigEndian(body);
        }

        if (width == 8)
        {
            return BinaryPrimitives.ReadInt64BigEndian(body);
        }

        throw new E5CodecException($"有符号整数宽度 {width} 非法。", 0);
    }

    private static SecsItem DecodeUnsigned(ReadOnlySpan<byte> body, SecsItemFormat format, int width)
    {
        ValidateWidth(body, width, format);
        var count = body.Length / width;
        if (count == 1)
        {
            return new SecsItem(format, ReadUnsignedScalar(body, width));
        }

        return BuildUnsignedArray(body, format, width, count);
    }

    private static SecsItem BuildUnsignedArray(ReadOnlySpan<byte> body, SecsItemFormat format, int width, int count)
    {
        switch (width)
        {
            case 1:
            {
                var values = new byte[count];
                body[..count].CopyTo(values);
                return new SecsItem(format, values);
            }

            case 2:
            {
                var values = new ushort[count];
                for (var i = 0; i < count; i++)
                {
                    values[i] = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(i * 2, 2));
                }

                return new SecsItem(format, values);
            }

            case 4:
            {
                var values = new uint[count];
                for (var i = 0; i < count; i++)
                {
                    values[i] = BinaryPrimitives.ReadUInt32BigEndian(body.Slice(i * 4, 4));
                }

                return new SecsItem(format, values);
            }

            default:
            {
                var values = new ulong[count];
                for (var i = 0; i < count; i++)
                {
                    values[i] = BinaryPrimitives.ReadUInt64BigEndian(body.Slice(i * 8, 8));
                }

                return new SecsItem(format, values);
            }
        }
    }

    private static object ReadUnsignedScalar(ReadOnlySpan<byte> body, int width)
    {
        if (width == 1)
        {
            return body[0];
        }

        if (width == 2)
        {
            return BinaryPrimitives.ReadUInt16BigEndian(body);
        }

        if (width == 4)
        {
            return BinaryPrimitives.ReadUInt32BigEndian(body);
        }

        if (width == 8)
        {
            return BinaryPrimitives.ReadUInt64BigEndian(body);
        }

        throw new E5CodecException($"无符号整数宽度 {width} 非法。", 0);
    }

    private static SecsItem DecodeFloats(ReadOnlySpan<byte> body, SecsItemFormat format, int width)
    {
        ValidateWidth(body, width, format);
        var count = body.Length / width;
        if (count == 1)
        {
            return width == 4
                ? new SecsItem(format, BinaryPrimitives.ReadSingleBigEndian(body))
                : new SecsItem(format, BinaryPrimitives.ReadDoubleBigEndian(body));
        }

        if (width == 4)
        {
            var values = new float[count];
            for (var i = 0; i < count; i++)
            {
                values[i] = BinaryPrimitives.ReadSingleBigEndian(body.Slice(i * 4, 4));
            }

            return new SecsItem(format, values);
        }

        var doubles = new double[count];
        for (var i = 0; i < count; i++)
        {
            doubles[i] = BinaryPrimitives.ReadDoubleBigEndian(body.Slice(i * 8, 8));
        }

        return new SecsItem(format, doubles);
    }

    private static void ValidateWidth(ReadOnlySpan<byte> body, int width, SecsItemFormat format)
    {
        if (body.Length % width != 0)
        {
            throw new E5CodecException(
                $"格式 {SecsItemFormatInfo.ToJsonName(format)} 的 body {body.Length} 字节不能被值宽度 {width} 整除。",
                0);
        }
    }

    private static byte[] RequireBytes(object? value) => value switch
    {
        byte[] bytes => bytes,
        _ => throw new E5CodecException("该格式的值必须是 byte[]。", 0),
    };

    private static int GetLengthWidth(int length)
    {
        if (length <= 0xFF)
        {
            return 1;
        }

        if (length <= 0xFFFF)
        {
            return 2;
        }

        if (length <= MaxLengthValue)
        {
            return 3;
        }

        throw new E5CodecException($"item length {length} 超过 3 字节上限（{MaxLengthValue}）。", 0);
    }

    private static void WriteLength(Span<byte> destination, int length)
    {
        for (var i = destination.Length - 1; i >= 0; i--)
        {
            destination[i] = (byte)(length & 0xFF);
            length >>= 8;
        }
    }

    private static int ReadLength(ReadOnlySpan<byte> source)
    {
        var value = 0;
        foreach (var b in source)
        {
            value = (value << 8) | b;
        }

        return value;
    }
}
