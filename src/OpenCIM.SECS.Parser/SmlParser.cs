using System.Globalization;
using OpenCim.Secs.Contracts;

namespace OpenCim.Secs.Parser;

/// <summary>
/// SML 文本解析（sml-syntax-reference §2–§8）：规范多行形式与紧凑单行形式 → 类模型。
/// </summary>
/// <remarks>
/// 支持 `SxFy` 头、可选 `W`、可选 `{ sid=…, sysb=…, ptype=…, stype=… }` 属性；
/// 支持规范/紧凑两种 body 语法、注释、字符串转义与大小写不敏感的助记符。
/// 占位符（形式定义）会被拒绝：形式定义不可直接发送。
/// </remarks>
public static class SmlParser
{
    /// <summary>解析完整 SML 消息（含 SxFy 头；body 可缺省）。</summary>
    /// <exception cref="ArgumentNullException"><paramref name="sml"/> 为 null。</exception>
    /// <exception cref="SmlParseException">语法或语义错误。</exception>
    public static SecsMessage Parse(string sml, SmlParserOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sml);
        return new ParserImpl(sml, options ?? SmlParserOptions.Default).ParseMessage();
    }

    /// <summary>解析 SML 片段中的单个 body item（不含 SxFy 头）。</summary>
    /// <exception cref="ArgumentNullException"><paramref name="sml"/> 为 null。</exception>
    /// <exception cref="SmlParseException">语法或语义错误。</exception>
    public static SecsItem ParseBody(string sml, SmlParserOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sml);
        return new ParserImpl(sml, options ?? SmlParserOptions.Default).ParseBody();
    }

    private sealed class ParserImpl
    {
        private readonly SmlParserOptions _options;
        private readonly List<SmlToken> _tokens;
        private int _position;

        public ParserImpl(string source, SmlParserOptions options)
        {
            _options = options;
            _tokens = new SmlLexer(source).Tokenize();
        }

        private SmlToken Current => _tokens[_position];

        private SmlToken Peek(int ahead)
        {
            var index = _position + ahead;
            return index < _tokens.Count ? _tokens[index] : _tokens[^1];
        }

        public SecsMessage ParseMessage()
        {
            var header = ParseHeader();
            SecsItem? body = null;

            if (Current.Kind == SmlTokenKind.Pipe)
            {
                Advance();
                body = ParseCompactBody();
            }
            else if (Current.Kind != SmlTokenKind.EndOfFile)
            {
                body = ParseCanonicalItem(depth: 0);
            }

            ExpectEndOfFile();
            return new SecsMessage(header, body);
        }

        public SecsItem ParseBody()
        {
            if (Current.Kind == SmlTokenKind.Identifier && TryParseSxFy(Current.Text, out _, out _))
            {
                var message = ParseMessage();
                return message.Body ?? throw Error(Current, "SML 消息没有 body，无法作为 body 片段解析。");
            }

            var item = ParseCanonicalItem(depth: 0);
            ExpectEndOfFile();
            return item;
        }

        private SecsHeader ParseHeader()
        {
            var headerToken = Current;
            if (headerToken.Kind != SmlTokenKind.Identifier ||
                !TryParseSxFy(headerToken.Text, out var stream, out var function))
            {
                throw Error(headerToken, "缺少或非法的 SxFy 消息头。");
            }

            Advance();

            var explicitW = false;
            if (Current.Kind == SmlTokenKind.Identifier && IsKeyword(Current, "W"))
            {
                explicitW = true;
                Advance();
            }

            ushort sessionId = 0;
            uint systemBytes = 0;
            byte pType = 0;
            byte sType = 0;
            if (Current.Kind == SmlTokenKind.LBrace)
            {
                ParseAttributes(ref sessionId, ref systemBytes, ref pType, ref sType);
            }

            var wBit = explicitW || (function & 1) == 1;
            return new SecsHeader(stream, function, wBit, sessionId, systemBytes, pType, sType);
        }

        private void ParseAttributes(ref ushort sessionId, ref uint systemBytes, ref byte pType, ref byte sType)
        {
            Expect(SmlTokenKind.LBrace, "'{'");
            while (Current.Kind != SmlTokenKind.RBrace)
            {
                var nameToken = Expect(SmlTokenKind.Identifier, "属性名");
                Expect(SmlTokenKind.Equals, "'='");

                var valueToken = Current;
                if (valueToken.Kind is not (SmlTokenKind.Number or SmlTokenKind.String))
                {
                    throw Error(valueToken, "属性值必须是数值或字符串。");
                }

                Advance();
                switch (nameToken.Text.ToLowerInvariant())
                {
                    case "sid":
                        sessionId = (ushort)ParseUnsignedToken(valueToken, ushort.MaxValue);
                        break;
                    case "sysb":
                        systemBytes = (uint)ParseUnsignedToken(valueToken, uint.MaxValue);
                        break;
                    case "ptype":
                        pType = (byte)ParseUnsignedToken(valueToken, byte.MaxValue);
                        break;
                    case "stype":
                        sType = (byte)ParseUnsignedToken(valueToken, byte.MaxValue);
                        break;
                    default:
                        break;
                }

                if (Current.Kind == SmlTokenKind.Comma)
                {
                    Advance();
                }
                else if (Current.Kind != SmlTokenKind.RBrace)
                {
                    throw Error(Current, "属性之间需要逗号或 '}'。");
                }
            }

            Expect(SmlTokenKind.RBrace, "'}'");
        }

        private SecsItem? ParseCompactBody()
        {
            SecsItem? body;
            if (Current.Kind == SmlTokenKind.Dash)
            {
                Advance();
                body = null;
            }
            else
            {
                body = ParseCompactItem(depth: 0);
            }

            if (Current.Kind == SmlTokenKind.Pipe)
            {
                Advance();
                var lengthToken = Expect(SmlTokenKind.Number, "紧凑形式长度");
                var declaredLength = ParseNonNegativeInteger(lengthToken);
                if (Current.Kind == SmlTokenKind.Identifier && IsKeyword(Current, "B"))
                {
                    Advance();
                }

                var actualLength = body is null ? 0 : E5ItemCodec.Encode(body).Length;
                if (declaredLength != actualLength)
                {
                    throw Error(lengthToken, $"紧凑形式长度 {declaredLength}B 与实际 body {actualLength}B 不一致。");
                }
            }

            return body;
        }

        private SecsItem ParseCanonicalItem(int depth)
        {
            if (depth > _options.MaxDepth)
            {
                throw Error(Current, $"嵌套深度超过上限 {_options.MaxDepth}。");
            }

            if (Current.Kind == SmlTokenKind.Question)
            {
                return ParseCanonicalUnknownItem();
            }

            if (Current.Kind != SmlTokenKind.Identifier)
            {
                throw Error(Current, "期望 item 格式助记符。");
            }

            if (IsKeyword(Current, "L"))
            {
                return ParseCanonicalList(depth);
            }

            return ParseCanonicalScalar();
        }

        private SecsItem ParseCanonicalList(int depth)
        {
            Advance(); // L
            Expect(SmlTokenKind.Comma, "','");
            var countToken = Expect(SmlTokenKind.Number, "LIST 元素个数");
            var count = ParseNonNegativeInteger(countToken);
            if (count > _options.MaxElements)
            {
                throw Error(countToken, $"LIST 元素个数 {count} 超过上限 {_options.MaxElements}。");
            }

            var children = new List<SecsItem>(count);
            for (var i = 0; i < count; i++)
            {
                var sequenceToken = Expect(SmlTokenKind.Number, "元素序号");
                var sequence = ParseNonNegativeInteger(sequenceToken);
                if (sequence != i + 1)
                {
                    throw Error(sequenceToken, $"元素序号应为 {i + 1}，实际 {sequence}。");
                }

                Expect(SmlTokenKind.Dot, "'.'");
                children.Add(ParseCanonicalItem(depth + 1));
            }

            return SecsItem.List(children.ToArray());
        }

        private SecsItem ParseCanonicalScalar()
        {
            var formatToken = Advance();
            var format = ParseFormatName(formatToken);
            var declaredLength = ParseOptionalLength();
            var values = new List<SmlToken>();

            while (true)
            {
                var token = Current;
                if (!IsValueStart(token))
                {
                    break;
                }

                if (token.Kind == SmlTokenKind.Number && Peek(1).Kind == SmlTokenKind.Dot)
                {
                    break;
                }

                if (token.Kind == SmlTokenKind.Placeholder)
                {
                    throw Error(token, "形式定义不可直接发送：占位符不能出现在运行数据中。");
                }

                values.Add(token);
                Advance();

                if (Current.Kind == SmlTokenKind.Comma &&
                    IsValueStart(Peek(1)) &&
                    !(Peek(1).Kind == SmlTokenKind.Number && Peek(2).Kind == SmlTokenKind.Dot))
                {
                    Advance();
                }
            }

            return BuildScalar(format, declaredLength, values, formatToken);
        }

        private SecsItem ParseCanonicalUnknownItem()
        {
            var question = Advance(); // ?
            var octalToken = Expect(SmlTokenKind.Number, "未识别格式码的八进制值");
            var octal = ParseOctalValue(octalToken);
            var declaredLength = ParseOptionalLength();
            var values = new List<SmlToken>();

            while (true)
            {
                var token = Current;
                if (token.Kind != SmlTokenKind.Number)
                {
                    break;
                }

                if (Peek(1).Kind == SmlTokenKind.Dot)
                {
                    break;
                }

                values.Add(token);
                Advance();
            }

            var bytes = BuildHexBytes(values, question);
            ValidateLength(declaredLength, bytes.Length, question);
            return CreateUnknownItem(octal, bytes, octalToken);
        }

        private SecsItem ParseCompactItem(int depth)
        {
            if (depth > _options.MaxDepth)
            {
                throw Error(Current, $"嵌套深度超过上限 {_options.MaxDepth}。");
            }

            if (Current.Kind == SmlTokenKind.Question)
            {
                return ParseCompactUnknownItem();
            }

            var token = Expect(SmlTokenKind.Identifier, "item 格式助记符");
            if (IsKeyword(token, "L"))
            {
                return ParseCompactList(depth);
            }

            var format = ParseFormatName(token);
            var declaredLength = ParseOptionalLength();
            Expect(SmlTokenKind.Equals, "'='（紧凑形式标量需要 =）");

            var values = new List<SmlToken>();
            if (Current.Kind == SmlTokenKind.LBracket)
            {
                Advance();
                while (Current.Kind != SmlTokenKind.RBracket)
                {
                    if (!IsValueStart(Current))
                    {
                        throw Error(Current, "紧凑形式的值列表中出现非法值。");
                    }

                    values.Add(Current);
                    Advance();
                    if (Current.Kind == SmlTokenKind.Comma)
                    {
                        Advance();
                    }
                    else if (Current.Kind != SmlTokenKind.RBracket)
                    {
                        throw Error(Current, "紧凑形式值之间需要逗号或 ']'。");
                    }
                }

                Expect(SmlTokenKind.RBracket, "']'");
            }
            else
            {
                if (!IsValueStart(Current))
                {
                    throw Error(Current, "紧凑形式标量缺少值。");
                }

                values.Add(Current);
                Advance();
            }

            foreach (var value in values)
            {
                if (value.Kind == SmlTokenKind.Placeholder)
                {
                    throw Error(value, "形式定义不可直接发送：占位符不能出现在运行数据中。");
                }
            }

            return BuildScalar(format, declaredLength, values, token);
        }

        private SecsItem ParseCompactList(int depth)
        {
            Expect(SmlTokenKind.Comma, "','");
            var countToken = Expect(SmlTokenKind.Number, "LIST 元素个数");
            var count = ParseNonNegativeInteger(countToken);
            if (count > _options.MaxElements)
            {
                throw Error(countToken, $"LIST 元素个数 {count} 超过上限 {_options.MaxElements}。");
            }

            if (count == 0)
            {
                return SecsItem.List();
            }

            Expect(SmlTokenKind.LParen, "'('");
            var children = new List<SecsItem>(count);
            for (var i = 0; i < count; i++)
            {
                children.Add(ParseCompactItem(depth + 1));
                if (i < count - 1)
                {
                    Expect(SmlTokenKind.Comma, "','");
                }
            }

            if (Current.Kind == SmlTokenKind.Comma)
            {
                Advance();
            }

            Expect(SmlTokenKind.RParen, "')'");
            return SecsItem.List(children.ToArray());
        }

        private SecsItem ParseCompactUnknownItem()
        {
            var question = Advance(); // ?
            var octalToken = Expect(SmlTokenKind.Number, "未识别格式码的八进制值");
            var octal = ParseOctalValue(octalToken);
            var declaredLength = ParseOptionalLength();
            Expect(SmlTokenKind.Equals, "'='（紧凑形式未识别 item 需要 =）");

            var values = new List<SmlToken>();
            if (Current.Kind == SmlTokenKind.LBracket)
            {
                Advance();
                while (Current.Kind != SmlTokenKind.RBracket)
                {
                    values.Add(Current);
                    Advance();
                    if (Current.Kind == SmlTokenKind.Comma)
                    {
                        Advance();
                    }
                    else if (Current.Kind != SmlTokenKind.RBracket)
                    {
                        throw Error(Current, "紧凑形式值之间需要逗号或 ']'。");
                    }
                }

                Expect(SmlTokenKind.RBracket, "']'");
            }
            else
            {
                if (Current.Kind != SmlTokenKind.Number)
                {
                    throw Error(Current, "未识别格式必须给原始十六进制字节。");
                }

                values.Add(Current);
                Advance();
            }

            var bytes = BuildHexBytes(values, question);
            ValidateLength(declaredLength, bytes.Length, question);
            return CreateUnknownItem(octal, bytes, octalToken);
        }

        private SecsItem BuildScalar(
            SecsItemFormat format,
            int? declaredLength,
            List<SmlToken> values,
            SmlToken formatToken) => format switch
        {
            SecsItemFormat.B => BuildBinaryItem(declaredLength, values, formatToken),
            SecsItemFormat.Boolean => BuildBooleanItem(declaredLength, values, formatToken),
            SecsItemFormat.A or SecsItemFormat.J or SecsItemFormat.Ch2 =>
                BuildTextItem(format, declaredLength, values, formatToken),
            _ => BuildNumericItem(format, declaredLength, values, formatToken),
        };

        private SecsItem BuildBinaryItem(int? declaredLength, List<SmlToken> values, SmlToken formatToken)
        {
            var bytes = BuildHexBytes(values, formatToken);
            ValidateLength(declaredLength, bytes.Length, formatToken);
            return new SecsItem(SecsItemFormat.B, bytes);
        }

        private SecsItem BuildBooleanItem(int? declaredLength, List<SmlToken> values, SmlToken formatToken)
        {
            var flags = new bool[values.Count];
            for (var i = 0; i < values.Count; i++)
            {
                var token = values[i];
                if (token.Kind != SmlTokenKind.Identifier ||
                    !(IsKeyword(token, "TRUE") || IsKeyword(token, "FALSE")))
                {
                    throw Error(token, "BOOLEAN 的值必须是 TRUE 或 FALSE。");
                }

                flags[i] = IsKeyword(token, "TRUE");
            }

            ValidateNumericLength(declaredLength, values.Count, width: 1, formatToken);
            return flags.Length == 1
                ? new SecsItem(SecsItemFormat.Boolean, flags[0])
                : new SecsItem(SecsItemFormat.Boolean, flags);
        }

        private SecsItem BuildTextItem(
            SecsItemFormat format,
            int? declaredLength,
            List<SmlToken> values,
            SmlToken formatToken)
        {
            if (values.Count > 1)
            {
                throw Error(formatToken, $"{SecsItemFormatInfo.ToJsonName(format)} 只能有一个字符串值。");
            }

            byte[] bytes;
            if (values.Count == 0)
            {
                bytes = Array.Empty<byte>();
            }
            else
            {
                var token = values[0];
                if (token.Kind != SmlTokenKind.String || token.Bytes is null)
                {
                    throw Error(token, $"{SecsItemFormatInfo.ToJsonName(format)} 的值必须是双引号字符串。");
                }

                bytes = token.Bytes;
                if (bytes.Length > _options.MaxStringBytes)
                {
                    throw Error(token, $"字符串 {bytes.Length} 字节超过上限 {_options.MaxStringBytes}。");
                }
            }

            var expectedLength = format == SecsItemFormat.Ch2 ? 2 + bytes.Length : bytes.Length;
            ValidateLength(declaredLength, expectedLength, formatToken);
            return new SecsItem(format, bytes);
        }

        private SecsItem BuildNumericItem(
            SecsItemFormat format,
            int? declaredLength,
            List<SmlToken> values,
            SmlToken formatToken)
        {
            var width = SecsItemFormatInfo.GetValueWidth(format)
                ?? throw Error(formatToken, $"格式 {format} 不是标量数值格式。");
            ValidateNumericLength(declaredLength, values.Count, width, formatToken);

            if (values.Count == 0)
            {
                return EmptyNumericItem(format);
            }

            return format switch
            {
                SecsItemFormat.I1 => BuildI1(values),
                SecsItemFormat.I2 => BuildI2(values),
                SecsItemFormat.I4 => BuildI4(values),
                SecsItemFormat.I8 => BuildI8(values),
                SecsItemFormat.U1 => BuildU1(values),
                SecsItemFormat.U2 => BuildU2(values),
                SecsItemFormat.U4 => BuildU4(values),
                SecsItemFormat.U8 => BuildU8(values),
                SecsItemFormat.F4 => BuildF4(values),
                SecsItemFormat.F8 => BuildF8(values),
                _ => throw Error(formatToken, $"格式 {format} 不支持数值编码。"),
            };
        }

        private static SecsItem EmptyNumericItem(SecsItemFormat format) => format switch
        {
            SecsItemFormat.I1 => new SecsItem(format, Array.Empty<sbyte>()),
            SecsItemFormat.I2 => new SecsItem(format, Array.Empty<short>()),
            SecsItemFormat.I4 => new SecsItem(format, Array.Empty<int>()),
            SecsItemFormat.I8 => new SecsItem(format, Array.Empty<long>()),
            SecsItemFormat.U1 => new SecsItem(format, Array.Empty<byte>()),
            SecsItemFormat.U2 => new SecsItem(format, Array.Empty<ushort>()),
            SecsItemFormat.U4 => new SecsItem(format, Array.Empty<uint>()),
            SecsItemFormat.U8 => new SecsItem(format, Array.Empty<ulong>()),
            SecsItemFormat.F4 => new SecsItem(format, Array.Empty<float>()),
            SecsItemFormat.F8 => new SecsItem(format, Array.Empty<double>()),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "不是数值格式。"),
        };

        private SecsItem BuildI1(List<SmlToken> values)
        {
            var parsed = new sbyte[values.Count];
            for (var i = 0; i < values.Count; i++)
            {
                parsed[i] = (sbyte)ParseSigned(values[i], 1, sbyte.MinValue, sbyte.MaxValue);
            }

            return parsed.Length == 1 ? new SecsItem(SecsItemFormat.I1, parsed[0]) : new SecsItem(SecsItemFormat.I1, parsed);
        }

        private SecsItem BuildI2(List<SmlToken> values)
        {
            var parsed = new short[values.Count];
            for (var i = 0; i < values.Count; i++)
            {
                parsed[i] = (short)ParseSigned(values[i], 2, short.MinValue, short.MaxValue);
            }

            return parsed.Length == 1 ? new SecsItem(SecsItemFormat.I2, parsed[0]) : new SecsItem(SecsItemFormat.I2, parsed);
        }

        private SecsItem BuildI4(List<SmlToken> values)
        {
            var parsed = new int[values.Count];
            for (var i = 0; i < values.Count; i++)
            {
                parsed[i] = (int)ParseSigned(values[i], 4, int.MinValue, int.MaxValue);
            }

            return parsed.Length == 1 ? new SecsItem(SecsItemFormat.I4, parsed[0]) : new SecsItem(SecsItemFormat.I4, parsed);
        }

        private SecsItem BuildI8(List<SmlToken> values)
        {
            var parsed = new long[values.Count];
            for (var i = 0; i < values.Count; i++)
            {
                parsed[i] = ParseSigned(values[i], 8, long.MinValue, long.MaxValue);
            }

            return parsed.Length == 1 ? new SecsItem(SecsItemFormat.I8, parsed[0]) : new SecsItem(SecsItemFormat.I8, parsed);
        }

        private SecsItem BuildU1(List<SmlToken> values)
        {
            var parsed = new byte[values.Count];
            for (var i = 0; i < values.Count; i++)
            {
                parsed[i] = (byte)ParseUnsigned(values[i], byte.MaxValue);
            }

            return parsed.Length == 1 ? new SecsItem(SecsItemFormat.U1, parsed[0]) : new SecsItem(SecsItemFormat.U1, parsed);
        }

        private SecsItem BuildU2(List<SmlToken> values)
        {
            var parsed = new ushort[values.Count];
            for (var i = 0; i < values.Count; i++)
            {
                parsed[i] = (ushort)ParseUnsigned(values[i], ushort.MaxValue);
            }

            return parsed.Length == 1 ? new SecsItem(SecsItemFormat.U2, parsed[0]) : new SecsItem(SecsItemFormat.U2, parsed);
        }

        private SecsItem BuildU4(List<SmlToken> values)
        {
            var parsed = new uint[values.Count];
            for (var i = 0; i < values.Count; i++)
            {
                parsed[i] = (uint)ParseUnsigned(values[i], uint.MaxValue);
            }

            return parsed.Length == 1 ? new SecsItem(SecsItemFormat.U4, parsed[0]) : new SecsItem(SecsItemFormat.U4, parsed);
        }

        private SecsItem BuildU8(List<SmlToken> values)
        {
            var parsed = new ulong[values.Count];
            for (var i = 0; i < values.Count; i++)
            {
                parsed[i] = ParseUnsigned(values[i], ulong.MaxValue);
            }

            return parsed.Length == 1 ? new SecsItem(SecsItemFormat.U8, parsed[0]) : new SecsItem(SecsItemFormat.U8, parsed);
        }

        private SecsItem BuildF4(List<SmlToken> values)
        {
            var parsed = new float[values.Count];
            for (var i = 0; i < values.Count; i++)
            {
                parsed[i] = (float)ParseFloat(values[i], isSingle: true);
            }

            return parsed.Length == 1 ? new SecsItem(SecsItemFormat.F4, parsed[0]) : new SecsItem(SecsItemFormat.F4, parsed);
        }

        private SecsItem BuildF8(List<SmlToken> values)
        {
            var parsed = new double[values.Count];
            for (var i = 0; i < values.Count; i++)
            {
                parsed[i] = ParseFloat(values[i], isSingle: false);
            }

            return parsed.Length == 1 ? new SecsItem(SecsItemFormat.F8, parsed[0]) : new SecsItem(SecsItemFormat.F8, parsed);
        }

        private ulong ParseUnsignedToken(SmlToken token, ulong max)
        {
            if (token.Kind != SmlTokenKind.Number)
            {
                throw Error(token, "属性值必须是十进制或 0x 十六进制整数。");
            }

            return ParseUnsigned(token, max);
        }

        private long ParseSigned(SmlToken token, int width, long min, long max)
        {
            if (token.Kind != SmlTokenKind.Number)
            {
                throw Error(token, "期望整数。");
            }

            long value;
            if (token.IsHex)
            {
                var raw = ParseHexUnsigned(token);
                var maxUnsigned = width == 8 ? ulong.MaxValue : (1UL << (width * 8)) - 1;
                if (raw > maxUnsigned)
                {
                    throw Error(token, $"十六进制值 0x{raw:X} 超出 {width * 8} 位宽度。");
                }

                if (width == 8)
                {
                    value = unchecked((long)raw);
                }
                else
                {
                    var signBit = 1UL << ((width * 8) - 1);
                    value = raw >= signBit
                        ? (long)raw - (long)(1UL << (width * 8))
                        : (long)raw;
                }
            }
            else if (!long.TryParse(token.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
            {
                throw Error(token, $"'{token.Text}' 不是合法整数。");
            }

            if (value < min || value > max)
            {
                throw Error(token, $"值 {value} 超出范围 [{min}, {max}]。");
            }

            return value;
        }

        private ulong ParseUnsigned(SmlToken token, ulong max)
        {
            if (token.Kind != SmlTokenKind.Number)
            {
                throw Error(token, "期望无符号整数。");
            }

            ulong value;
            if (token.IsHex)
            {
                value = ParseHexUnsigned(token);
            }
            else if (!ulong.TryParse(token.Text, NumberStyles.None, CultureInfo.InvariantCulture, out value))
            {
                throw Error(token, $"'{token.Text}' 不是合法无符号整数。");
            }

            if (value > max)
            {
                throw Error(token, $"值 {value} 超出上限 {max}。");
            }

            return value;
        }

        private double ParseFloat(SmlToken token, bool isSingle)
        {
            if (token.Kind != SmlTokenKind.Number || token.IsHex)
            {
                throw Error(token, "期望十进制浮点数。");
            }

            if (!double.TryParse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                throw Error(token, $"'{token.Text}' 不是合法浮点数。");
            }

            if (isSingle && (value > float.MaxValue || value < float.MinValue))
            {
                throw Error(token, $"值 {value} 超出 F4 范围。");
            }

            return value;
        }

        private ulong ParseHexUnsigned(SmlToken token)
        {
            var text = token.Text;
            if (!text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                throw Error(token, "十六进制数以 0x 开头。");
            }

            var digits = text[2..];
            if (!ulong.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
            {
                throw Error(token, $"'{text}' 不是合法十六进制数。");
            }

            return value;
        }

        private byte[] BuildHexBytes(List<SmlToken> values, SmlToken anchor)
        {
            var bytes = new List<byte>();
            foreach (var token in values)
            {
                if (token.Kind != SmlTokenKind.Number || !token.IsHex)
                {
                    throw Error(token, "期望 0x 十六进制字节串。");
                }

                var text = token.Text;
                var digits = text[2..];
                if (digits.Length % 2 != 0)
                {
                    throw Error(token, $"十六进制字节串 '{text}' 的位数必须为偶数。");
                }

                try
                {
                    bytes.AddRange(Convert.FromHexString(digits));
                }
                catch (FormatException ex)
                {
                    throw new SmlParseException($"非法十六进制字节串 '{text}'：{ex.Message}", token.Line, token.Column, token.Offset);
                }
            }

            if (bytes.Count > _options.MaxStringBytes)
            {
                throw Error(anchor, $"字节串 {bytes.Count} 字节超过上限 {_options.MaxStringBytes}。");
            }

            return bytes.ToArray();
        }

        private SecsItem CreateUnknownItem(ushort octal, byte[] bytes, SmlToken octalToken)
        {
            try
            {
                return SecsItem.Unknown(octal, bytes);
            }
            catch (ArgumentOutOfRangeException ex)
            {
                throw new SmlParseException(
                    $"未识别格式码 {octal} 非法：{ex.Message}",
                    octalToken.Line,
                    octalToken.Column,
                    octalToken.Offset);
            }
        }

        private int? ParseOptionalLength()
        {
            if (Current.Kind != SmlTokenKind.LBracket)
            {
                return null;
            }

            Advance();
            var token = Expect(SmlTokenKind.Number, "length");
            var length = ParseNonNegativeInteger(token);
            Expect(SmlTokenKind.RBracket, "']'");
            return length;
        }

        private void ValidateLength(int? declaredLength, int actualLength, SmlToken token)
        {
            if (declaredLength.HasValue && declaredLength.Value != actualLength)
            {
                throw Error(token, $"length 声明 {declaredLength.Value} 与实际 {actualLength} 不一致。");
            }
        }

        /// <summary>
        /// 数值/布尔 item 的方括号长度兼容两种常见写法：值个数（SML 常用）或 body 字节数（E5 语义）。
        /// 例如 U4 [1] 1001 与 U4 [4] 1001 均接受；无法整除宽度的字节数会被拒绝。
        /// </summary>
        private void ValidateNumericLength(int? declaredLength, int valueCount, int width, SmlToken token)
        {
            if (!declaredLength.HasValue)
            {
                return;
            }

            var declared = declaredLength.Value;
            if (declared == valueCount)
            {
                return;
            }

            if (declared == valueCount * width)
            {
                return;
            }

            throw Error(
                token,
                $"length 声明 {declared} 既不是值个数 {valueCount}，也不是 body 字节数 {valueCount * width}。");
        }

        private SecsItemFormat ParseFormatName(SmlToken token)
        {
            if (!SecsItemFormatInfo.TryParseJsonName(token.Text, out var format) ||
                format is SecsItemFormat.L or SecsItemFormat.Unknown)
            {
                throw Error(token, $"未知或不可作为标量的格式助记符 '{token.Text}'。");
            }

            return format;
        }

        private ushort ParseOctalValue(SmlToken token)
        {
            var value = ParseNonNegativeInteger(token);
            if (value > 77)
            {
                throw Error(token, $"格式码八进制值 {value} 超过 77。");
            }

            return (ushort)value;
        }

        private int ParseNonNegativeInteger(SmlToken token)
        {
            if (!int.TryParse(token.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < 0)
            {
                throw Error(token, $"'{token.Text}' 不是非负整数。");
            }

            return value;
        }

        private SmlToken Advance()
        {
            var token = Current;
            if (token.Kind != SmlTokenKind.EndOfFile)
            {
                _position++;
            }

            return token;
        }

        private SmlToken Expect(SmlTokenKind kind, string description)
        {
            if (Current.Kind != kind)
            {
                throw Error(Current, $"期望 {description}，实际 {Describe(Current)}。");
            }

            return Advance();
        }

        private void ExpectEndOfFile()
        {
            if (Current.Kind != SmlTokenKind.EndOfFile)
            {
                throw Error(Current, $"消息结束后出现多余内容 {Describe(Current)}。");
            }
        }

        private static bool IsValueStart(SmlToken token) => token.Kind switch
        {
            SmlTokenKind.Number or SmlTokenKind.String or SmlTokenKind.Placeholder => true,
            SmlTokenKind.Identifier => IsKeyword(token, "TRUE") || IsKeyword(token, "FALSE"),
            _ => false,
        };

        private static bool IsKeyword(SmlToken token, string keyword) =>
            token.Kind == SmlTokenKind.Identifier &&
            string.Equals(token.Text, keyword, StringComparison.OrdinalIgnoreCase);

        private static string Describe(SmlToken token) => token.Kind switch
        {
            SmlTokenKind.Identifier => $"'{token.Text}'",
            SmlTokenKind.Number => $"'{token.Text}'",
            SmlTokenKind.String => "字符串",
            SmlTokenKind.Placeholder => $"<{token.Text}>",
            SmlTokenKind.EndOfFile => "文件结束",
            _ => token.Kind.ToString(),
        };

        private static SmlParseException Error(SmlToken token, string message) =>
            new(message, token.Line, token.Column, token.Offset);

        private static bool TryParseSxFy(string text, out byte stream, out byte function)
        {
            stream = 0;
            function = 0;
            if (text.Length < 4 || (text[0] != 'S' && text[0] != 's'))
            {
                return false;
            }

            var index = 1;
            var streamStart = index;
            while (index < text.Length && char.IsDigit(text[index]))
            {
                index++;
            }

            if (index == streamStart || index >= text.Length || (text[index] != 'F' && text[index] != 'f'))
            {
                return false;
            }

            var streamText = text[streamStart..index];
            index++;
            var functionStart = index;
            while (index < text.Length && char.IsDigit(text[index]))
            {
                index++;
            }

            if (index == functionStart || index != text.Length)
            {
                return false;
            }

            if (!byte.TryParse(streamText, NumberStyles.None, CultureInfo.InvariantCulture, out stream) || stream > 127)
            {
                return false;
            }

            return byte.TryParse(text[functionStart..], NumberStyles.None, CultureInfo.InvariantCulture, out function);
        }
    }
}
