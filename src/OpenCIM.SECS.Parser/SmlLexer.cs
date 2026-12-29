using System.Text;

namespace OpenCim.Secs.Parser;

/// <summary>SML 词法分析（sml-syntax-reference §2/§6/§8）。</summary>
internal sealed class SmlLexer
{
    private readonly string _source;
    private int _index;
    private int _line = 1;
    private int _column = 1;

    public SmlLexer(string source)
    {
        _source = source;
    }

    public List<SmlToken> Tokenize()
    {
        var tokens = new List<SmlToken>();
        while (true)
        {
            SkipTrivia();
            if (_index >= _source.Length)
            {
                tokens.Add(SmlToken.EndOfFile(_line, _column, _index));
                return tokens;
            }

            tokens.Add(ReadToken());
        }
    }

    private SmlToken ReadToken()
    {
        var line = _line;
        var column = _column;
        var offset = _index;
        var current = Peek();

        switch (current)
        {
            case ',':
                Advance();
                return SmlToken.Punctuation(SmlTokenKind.Comma, line, column, offset);
            case '.':
                Advance();
                return SmlToken.Punctuation(SmlTokenKind.Dot, line, column, offset);
            case '[':
                Advance();
                return SmlToken.Punctuation(SmlTokenKind.LBracket, line, column, offset);
            case ']':
                Advance();
                return SmlToken.Punctuation(SmlTokenKind.RBracket, line, column, offset);
            case '(':
                Advance();
                return SmlToken.Punctuation(SmlTokenKind.LParen, line, column, offset);
            case ')':
                Advance();
                return SmlToken.Punctuation(SmlTokenKind.RParen, line, column, offset);
            case '{':
                Advance();
                return SmlToken.Punctuation(SmlTokenKind.LBrace, line, column, offset);
            case '}':
                Advance();
                return SmlToken.Punctuation(SmlTokenKind.RBrace, line, column, offset);
            case '=':
                Advance();
                return SmlToken.Punctuation(SmlTokenKind.Equals, line, column, offset);
            case '|':
                Advance();
                return SmlToken.Punctuation(SmlTokenKind.Pipe, line, column, offset);
            case '?':
                Advance();
                return SmlToken.Punctuation(SmlTokenKind.Question, line, column, offset);
            case '-':
                if (char.IsDigit(Peek(1)))
                {
                    return ReadNumber();
                }

                Advance();
                return SmlToken.Punctuation(SmlTokenKind.Dash, line, column, offset);
            case '"':
                return ReadString();
            case '<':
                return ReadPlaceholder();
            default:
                if (char.IsDigit(current))
                {
                    return ReadNumber();
                }

                if (char.IsLetter(current) || current == '_')
                {
                    return ReadIdentifier();
                }

                throw Error($"无法识别的字符 '{current}'。", line, column, offset);
        }
    }

    private SmlToken ReadIdentifier()
    {
        var line = _line;
        var column = _column;
        var offset = _index;
        var builder = new StringBuilder();
        while (_index < _source.Length)
        {
            var current = Peek();
            if (!char.IsLetterOrDigit(current) && current != '_')
            {
                break;
            }

            builder.Append(Advance());
        }

        return new SmlToken(SmlTokenKind.Identifier, builder.ToString(), null, false, line, column, offset);
    }

    private SmlToken ReadNumber()
    {
        var line = _line;
        var column = _column;
        var offset = _index;
        var builder = new StringBuilder();

        if (Peek() == '-')
        {
            builder.Append(Advance());
        }

        if (Peek() == '0' && (Peek(1) == 'x' || Peek(1) == 'X'))
        {
            builder.Append(Advance());
            builder.Append(Advance());
            var digits = 0;
            while (IsHexDigit(Peek()))
            {
                builder.Append(Advance());
                digits++;
            }

            if (digits == 0)
            {
                throw Error("十六进制数缺少数字。", line, column, offset);
            }

            return new SmlToken(SmlTokenKind.Number, builder.ToString(), null, true, line, column, offset);
        }

        var integerDigits = 0;
        while (char.IsDigit(Peek()))
        {
            builder.Append(Advance());
            integerDigits++;
        }

        if (integerDigits == 0)
        {
            throw Error("数值缺少数字。", line, column, offset);
        }

        if (Peek() == '.' && char.IsDigit(Peek(1)))
        {
            builder.Append(Advance());
            while (char.IsDigit(Peek()))
            {
                builder.Append(Advance());
            }
        }

        if (Peek() == 'e' || Peek() == 'E')
        {
            builder.Append(Advance());
            if (Peek() == '+' || Peek() == '-')
            {
                builder.Append(Advance());
            }

            var exponentDigits = 0;
            while (char.IsDigit(Peek()))
            {
                builder.Append(Advance());
                exponentDigits++;
            }

            if (exponentDigits == 0)
            {
                throw Error("浮点指数缺少数字。", line, column, offset);
            }
        }

        return new SmlToken(SmlTokenKind.Number, builder.ToString(), null, false, line, column, offset);
    }

    private SmlToken ReadString()
    {
        var line = _line;
        var column = _column;
        var offset = _index;
        Advance(); // opening quote
        var bytes = new List<byte>();

        while (true)
        {
            if (_index >= _source.Length)
            {
                throw Error("字符串未闭合。", line, column, offset);
            }

            var current = Peek();
            if (current == '"')
            {
                Advance();
                return new SmlToken(SmlTokenKind.String, string.Empty, bytes.ToArray(), false, line, column, offset);
            }

            if (current is '\n' or '\r')
            {
                throw Error("字符串内换行必须写成 \\n 或 \\r。", _line, _column, _index);
            }

            if (current == '\\')
            {
                ReadEscape(bytes);
                continue;
            }

            if (current < 0x20)
            {
                throw Error("字符串内控制字符必须转义。", _line, _column, _index);
            }

            ReadCharacter(bytes);
        }
    }

    private void ReadEscape(List<byte> bytes)
    {
        Advance(); // backslash
        if (_index >= _source.Length)
        {
            throw Error("转义序列未完成。", _line, _column, _index);
        }

        var escape = Advance();
        switch (escape)
        {
            case '"':
                bytes.Add((byte)'"');
                break;
            case '\\':
                bytes.Add((byte)'\\');
                break;
            case 'n':
                bytes.Add(0x0A);
                break;
            case 'r':
                bytes.Add(0x0D);
                break;
            case 't':
                bytes.Add(0x09);
                break;
            case 'x':
                bytes.Add((byte)((ReadHexDigit() << 4) | ReadHexDigit()));
                break;
            case 'u':
            {
                var codePoint = 0;
                for (var i = 0; i < 4; i++)
                {
                    codePoint = (codePoint << 4) | ReadHexDigit();
                }

                if (codePoint is >= 0xD800 and <= 0xDFFF)
                {
                    throw Error("\\u 不能直接表示代理项。", _line, _column, _index);
                }

                var text = char.ConvertFromUtf32(codePoint);
                bytes.AddRange(Encoding.UTF8.GetBytes(text));
                break;
            }

            default:
                throw Error($"未知转义序列 '\\{escape}'。", _line, _column, _index);
        }
    }

    private void ReadCharacter(List<byte> bytes)
    {
        var first = Advance();
        string text;
        if (char.IsHighSurrogate(first))
        {
            if (_index >= _source.Length || !char.IsLowSurrogate(Peek()))
            {
                throw Error("字符串包含未配对的代理项。", _line, _column, _index);
            }

            var second = Advance();
            text = new string([first, second]);
        }
        else if (char.IsLowSurrogate(first))
        {
            throw Error("字符串包含未配对的代理项。", _line, _column, _index);
        }
        else
        {
            text = first.ToString();
        }

        bytes.AddRange(Encoding.UTF8.GetBytes(text));
    }

    private int ReadHexDigit()
    {
        if (_index >= _source.Length)
        {
            throw Error("十六进制转义缺少数字。", _line, _column, _index);
        }

        var current = Advance();
        var value = current switch
        {
            >= '0' and <= '9' => current - '0',
            >= 'a' and <= 'f' => current - 'a' + 10,
            >= 'A' and <= 'F' => current - 'A' + 10,
            _ => throw Error($"十六进制转义含非法字符 '{current}'。", _line, _column, _index),
        };
        return value;
    }

    private SmlToken ReadPlaceholder()
    {
        var line = _line;
        var column = _column;
        var offset = _index;
        Advance(); // '<'
        var builder = new StringBuilder();
        while (true)
        {
            if (_index >= _source.Length)
            {
                throw Error("占位符未闭合。", line, column, offset);
            }

            var current = Advance();
            if (current == '>')
            {
                return new SmlToken(SmlTokenKind.Placeholder, builder.ToString(), null, false, line, column, offset);
            }

            if (current is '\n' or '\r')
            {
                throw Error("占位符不能跨行。", _line, _column, _index);
            }

            builder.Append(current);
        }
    }

    private void SkipTrivia()
    {
        while (_index < _source.Length)
        {
            var current = Peek();
            if (char.IsWhiteSpace(current))
            {
                Advance();
                continue;
            }

            if (current == '/' && Peek(1) == '/')
            {
                while (_index < _source.Length && Peek() != '\n')
                {
                    Advance();
                }

                continue;
            }

            if (current == '/' && Peek(1) == '*')
            {
                var line = _line;
                var column = _column;
                var offset = _index;
                Advance();
                Advance();
                var closed = false;
                while (_index < _source.Length)
                {
                    if (Peek() == '*' && Peek(1) == '/')
                    {
                        Advance();
                        Advance();
                        closed = true;
                        break;
                    }

                    Advance();
                }

                if (!closed)
                {
                    throw Error("块注释未闭合。", line, column, offset);
                }

                continue;
            }

            return;
        }
    }

    private char Peek(int ahead = 0)
    {
        var position = _index + ahead;
        return position < _source.Length ? _source[position] : '\0';
    }

    private char Advance()
    {
        var current = _source[_index++];
        if (current == '\n')
        {
            _line++;
            _column = 1;
        }
        else if (current != '\r')
        {
            _column++;
        }

        return current;
    }

    private static bool IsHexDigit(char value) =>
        value is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';

    private static SmlParseException Error(string message, int line, int column, int offset) =>
        new(message, line, column, offset);
}
