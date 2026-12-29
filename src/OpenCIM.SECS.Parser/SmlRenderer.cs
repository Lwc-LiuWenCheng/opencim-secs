using System.Globalization;
using System.Text;
using OpenCim.Secs.Contracts;

namespace OpenCim.Secs.Parser;

/// <summary>
/// SML 渲染（sml-syntax-reference §9）：规范多行 / 紧凑单行 / 十六进制三种输出形式。
/// </summary>
/// <remarks>
/// 规范形式可被 <see cref="SmlParser"/> 原样回填解析；长度字段一律写出（C-3）。
/// 数值/布尔 item 的方括号长度使用值个数（与设计示例 <c>U4 [1] 1001</c> 一致），
/// 解析器同时接受值个数或 body 字节数；A/J/B/CH2 使用字节数。
/// 字符集不在此层硬编码：A/J/CH2 的 <see cref="string"/> 值按 UTF-8 取字节，
/// <see cref="byte"/>[] 值按原始字节以 <c>\xHH</c> 转义，保证字节级往返一致。
/// </remarks>
public static class SmlRenderer
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>按指定形式渲染消息。</summary>
    /// <exception cref="ArgumentNullException"><paramref name="message"/> 为 null。</exception>
    /// <exception cref="ArgumentOutOfRangeException">未知的 <paramref name="form"/>。</exception>
    public static string Render(SecsMessage message, SmlForm form, SmlRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        return form switch
        {
            SmlForm.Canonical => Canonical(message, options),
            SmlForm.Compact => Compact(message, options),
            SmlForm.Hex => Hex(message, options),
            _ => throw new ArgumentOutOfRangeException(nameof(form), form, "未知的 SML 输出形式。"),
        };
    }

    /// <summary>渲染规范多行形式。</summary>
    public static string Canonical(SecsMessage message, SmlRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        var effective = options ?? SmlRenderOptions.Default;
        var lines = new List<string> { FormatHeader(message.Header, effective) };

        if (message.Body is not null)
        {
            AppendCanonicalItem(lines, message.Body, depth: 0, prefix: string.Empty, effective);
        }

        return string.Join("\n", lines);
    }

    /// <summary>渲染紧凑单行形式。</summary>
    public static string Compact(SecsMessage message, SmlRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        var effective = options ?? SmlRenderOptions.Default;
        var bodyText = message.Body is null ? "-" : FormatCompactItem(message.Body);
        var bodyBytes = message.Body is null ? 0 : E5ItemCodec.Encode(message.Body).Length;
        var full = $"{FormatHeader(message.Header, effective)} | {bodyText} | {bodyBytes}B";

        if (effective.MaxCompactLength <= 0 || full.Length <= effective.MaxCompactLength)
        {
            return full;
        }

        var suffix = $"... truncated, full={bodyBytes}B";
        if (effective.MaxCompactLength <= suffix.Length)
        {
            return suffix;
        }

        var keep = effective.MaxCompactLength - suffix.Length;
        return string.Concat(full.AsSpan(0, keep), suffix);
    }

    /// <summary>渲染十六进制形式（头字段摘要 + body 字节）。</summary>
    public static string Hex(SecsMessage message, SmlRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        var effective = options ?? SmlRenderOptions.Default;
        var body = message.Body is null ? Array.Empty<byte>() : E5ItemCodec.Encode(message.Body);
        var header = message.Header;
        var summary =
            $"{FormatHeader(header, effective)}  wBit={header.WBit}  bodyLen={body.Length}  sid={header.SessionId}  "
            + $"sysb=0x{header.SystemBytes:X8}  ptype={header.PType}  stype={header.SType}";

        if (body.Length == 0)
        {
            return $"{summary}\n(empty body)";
        }

        var limit = effective.MaxHexBytes <= 0 ? body.Length : Math.Min(body.Length, effective.MaxHexBytes);
        var perLine = effective.HexBytesPerLine <= 0 ? 16 : effective.HexBytesPerLine;
        var builder = new StringBuilder();
        builder.AppendLine(summary);
        for (var offset = 0; offset < limit; offset += perLine)
        {
            var count = Math.Min(perLine, limit - offset);
            for (var i = 0; i < count; i++)
            {
                if (i > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(body[offset + i].ToString("X2", CultureInfo.InvariantCulture));
            }

            builder.AppendLine();
        }

        if (limit < body.Length)
        {
            builder.Append($"... truncated, full={body.Length}B");
        }

        return builder.ToString().TrimEnd('\n');
    }

    private static string FormatHeader(SecsHeader header, SmlRenderOptions options)
    {
        var builder = new StringBuilder();
        builder.Append('S').Append(header.Stream.ToString(CultureInfo.InvariantCulture))
            .Append('F').Append(header.Function.ToString(CultureInfo.InvariantCulture));
        if (header.WBit)
        {
            builder.Append(" W");
        }

        if (options.IncludeHeaderAttributes)
        {
            builder.Append(" { sid=").Append(header.SessionId.ToString(CultureInfo.InvariantCulture))
                .Append(", sysb=").Append(header.SystemBytes.ToString(CultureInfo.InvariantCulture))
                .Append(", ptype=").Append(header.PType.ToString(CultureInfo.InvariantCulture))
                .Append(", stype=").Append(header.SType.ToString(CultureInfo.InvariantCulture))
                .Append(" }");
        }

        return builder.ToString();
    }

    private static void AppendCanonicalItem(
        List<string> lines,
        SecsItem item,
        int depth,
        string prefix,
        SmlRenderOptions options)
    {
        var indent = depth == 0 ? string.Empty : new string(' ', (depth * (options.IndentWidth + 1)) - 1);
        if (item.Format == SecsItemFormat.L)
        {
            lines.Add($"{indent}{prefix}L,{item.Children.Count.ToString(CultureInfo.InvariantCulture)}");
            for (var i = 0; i < item.Children.Count; i++)
            {
                AppendCanonicalItem(
                    lines,
                    item.Children[i],
                    depth + 1,
                    $"{i + 1}. ",
                    options);
            }

            return;
        }

        lines.Add($"{indent}{prefix}{FormatScalar(item)}");
    }

    private static string FormatScalar(SecsItem item)
    {
        var name = SecsItemFormatInfo.ToJsonName(item.Format);
        switch (item.Format)
        {
            case SecsItemFormat.B:
            {
                var bytes = RequireBytes(item.Value);
                var hex = bytes.Length == 0 ? string.Empty : $" 0x{Convert.ToHexString(bytes)}";
                return $"{name} [{bytes.Length.ToString(CultureInfo.InvariantCulture)}]{hex}";
            }

            case SecsItemFormat.Boolean:
            {
                var (count, text) = FormatBooleans(item.Value);
                return $"{name} [{count.ToString(CultureInfo.InvariantCulture)}]{FormatValues(text)}";
            }

            case SecsItemFormat.A:
            case SecsItemFormat.J:
            case SecsItemFormat.Ch2:
            {
                var bytes = GetTextBytes(item);
                var length = item.Format == SecsItemFormat.Ch2 ? 2 + bytes.Length : bytes.Length;
                return $"{name} [{length.ToString(CultureInfo.InvariantCulture)}] \"{FormatString(bytes)}\"";
            }

            case SecsItemFormat.Unknown:
            {
                var bytes = RequireBytes(item.Value);
                var hex = bytes.Length == 0 ? string.Empty : $" 0x{Convert.ToHexString(bytes)}";
                return $"?{item.FormatOctal.ToString(CultureInfo.InvariantCulture)} "
                    + $"[{bytes.Length.ToString(CultureInfo.InvariantCulture)}]{hex}";
            }

            default:
            {
                var (count, text) = FormatNumbers(item);
                return $"{name} [{count.ToString(CultureInfo.InvariantCulture)}]{FormatValues(text)}";
            }
        }
    }

    private static string FormatValues(string text) => text.Length == 0 ? string.Empty : $" {text}";

    private static (int Count, string Text) FormatBooleans(object? value)
    {
        return value switch
        {
            bool flag => (1, flag ? "TRUE" : "FALSE"),
            bool[] flags => (flags.Length, string.Join(" ", flags.Select(flag => flag ? "TRUE" : "FALSE"))),
            _ => throw new ArgumentException("BOOLEAN 值必须是 bool 或 bool[]。", nameof(value)),
        };
    }

    private static (int Count, string Text) FormatNumbers(SecsItem item)
    {
        return item.Value switch
        {
            sbyte value => (1, FormatNumber(value)),
            sbyte[] values => (values.Length, string.Join(" ", values.Select(FormatNumber))),
            short value => (1, FormatNumber(value)),
            short[] values => (values.Length, string.Join(" ", values.Select(FormatNumber))),
            int value => (1, FormatNumber(value)),
            int[] values => (values.Length, string.Join(" ", values.Select(FormatNumber))),
            long value => (1, FormatNumber(value)),
            long[] values => (values.Length, string.Join(" ", values.Select(FormatNumber))),
            byte value => (1, FormatNumber(value)),
            byte[] values => (values.Length, string.Join(" ", values.Select(FormatNumber))),
            ushort value => (1, FormatNumber(value)),
            ushort[] values => (values.Length, string.Join(" ", values.Select(FormatNumber))),
            uint value => (1, FormatNumber(value)),
            uint[] values => (values.Length, string.Join(" ", values.Select(FormatNumber))),
            ulong value => (1, FormatNumber(value)),
            ulong[] values => (values.Length, string.Join(" ", values.Select(FormatNumber))),
            float value => (1, FormatNumber(value)),
            float[] values => (values.Length, string.Join(" ", values.Select(FormatNumber))),
            double value => (1, FormatNumber(value)),
            double[] values => (values.Length, string.Join(" ", values.Select(FormatNumber))),
            _ => throw new ArgumentException($"格式值类型 {item.Value?.GetType().Name ?? "null"} 不是数值。", nameof(item)),
        };
    }

    private static string FormatNumber(sbyte value) => value.ToString(CultureInfo.InvariantCulture);

    private static string FormatNumber(short value) => value.ToString(CultureInfo.InvariantCulture);

    private static string FormatNumber(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string FormatNumber(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static string FormatNumber(byte value) => value.ToString(CultureInfo.InvariantCulture);

    private static string FormatNumber(ushort value) => value.ToString(CultureInfo.InvariantCulture);

    private static string FormatNumber(uint value) => value.ToString(CultureInfo.InvariantCulture);

    private static string FormatNumber(ulong value) => value.ToString(CultureInfo.InvariantCulture);

    private static string FormatNumber(float value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string FormatNumber(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string FormatCompactItem(SecsItem item)
    {
        if (item.Format == SecsItemFormat.L)
        {
            return item.Children.Count == 0
                ? "L,0"
                : $"L,{item.Children.Count.ToString(CultureInfo.InvariantCulture)}({string.Join(",", item.Children.Select(FormatCompactItem))})";
        }

        var name = SecsItemFormatInfo.ToJsonName(item.Format);
        switch (item.Format)
        {
            case SecsItemFormat.B:
            {
                var bytes = RequireBytes(item.Value);
                return bytes.Length == 0 ? $"{name}=[]" : $"{name}=0x{Convert.ToHexString(bytes)}";
            }
            case SecsItemFormat.Boolean:
            {
                var (count, text) = FormatBooleans(item.Value);
                return count == 1 ? $"{name}={text}" : $"{name}=[{text.Replace(' ', ',')}]";
            }

            case SecsItemFormat.A:
            case SecsItemFormat.J:
            case SecsItemFormat.Ch2:
                return $"{name}=\"{FormatString(GetTextBytes(item))}\"";
            case SecsItemFormat.Unknown:
            {
                var bytes = RequireBytes(item.Value);
                return bytes.Length == 0
                    ? $"?{item.FormatOctal.ToString(CultureInfo.InvariantCulture)}=[]"
                    : $"?{item.FormatOctal.ToString(CultureInfo.InvariantCulture)}=0x{Convert.ToHexString(bytes)}";
            }

            default:
            {
                var (count, text) = FormatNumbers(item);
                return count == 1 ? $"{name}={text}" : $"{name}=[{text.Replace(' ', ',')}]";
            }
        }
    }

    private static byte[] GetTextBytes(SecsItem item) => item.Value switch
    {
        string text => Encoding.UTF8.GetBytes(text),
        byte[] bytes => bytes,
        _ => throw new ArgumentException("A/J/CH2 值必须是 string 或 byte[]。", nameof(item)),
    };

    private static byte[] RequireBytes(object? value) => value switch
    {
        byte[] bytes => bytes,
        _ => throw new ArgumentException("该格式的值必须是 byte[]。", nameof(value)),
    };

    /// <summary>
    /// 转义字符串内容：能按 UTF-8 无损解码时直接输出可打印字符；
    /// 否则逐字节输出 <c>\xHH</c>，保证字节级往返一致。
    /// </summary>
    private static string FormatString(byte[] bytes)
    {
        string? decoded = null;
        try
        {
            decoded = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            decoded = null;
        }

        var builder = new StringBuilder(bytes.Length + 8);
        if (decoded is not null)
        {
            foreach (var character in decoded)
            {
                AppendEscapedCharacter(builder, character);
            }

            return builder.ToString();
        }

        foreach (var value in bytes)
        {
            switch (value)
            {
                case (byte)'"':
                    builder.Append("\\\"");
                    break;
                case (byte)'\\':
                    builder.Append("\\\\");
                    break;
                case 0x0A:
                    builder.Append("\\n");
                    break;
                case 0x0D:
                    builder.Append("\\r");
                    break;
                case 0x09:
                    builder.Append("\\t");
                    break;
                default:
                    if (value is >= 0x20 and <= 0x7E)
                    {
                        builder.Append((char)value);
                    }
                    else
                    {
                        builder.Append("\\x").Append(value.ToString("X2", CultureInfo.InvariantCulture));
                    }

                    break;
            }
        }

        return builder.ToString();
    }

    private static void AppendEscapedCharacter(StringBuilder builder, char character)
    {
        switch (character)
        {
            case '"':
                builder.Append("\\\"");
                break;
            case '\\':
                builder.Append("\\\\");
                break;
            case '\n':
                builder.Append("\\n");
                break;
            case '\r':
                builder.Append("\\r");
                break;
            case '\t':
                builder.Append("\\t");
                break;
            default:
                if (character < 0x20 || character == 0x7F)
                {
                    builder.Append("\\u").Append(((int)character).ToString("X4", CultureInfo.InvariantCulture));
                }
                else
                {
                    builder.Append(character);
                }

                break;
        }
    }
}
