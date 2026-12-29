namespace OpenCim.Secs.Parser;

internal enum SmlTokenKind
{
    EndOfFile,
    Identifier,
    Number,
    String,
    Placeholder,
    Comma,
    Dot,
    LBracket,
    RBracket,
    LParen,
    RParen,
    LBrace,
    RBrace,
    Equals,
    Pipe,
    Question,
    Dash,
}

internal readonly struct SmlToken
{
    public SmlToken(
        SmlTokenKind kind,
        string text,
        byte[]? bytes,
        bool isHex,
        int line,
        int column,
        int offset)
    {
        Kind = kind;
        Text = text;
        Bytes = bytes;
        IsHex = isHex;
        Line = line;
        Column = column;
        Offset = offset;
    }

    public SmlTokenKind Kind { get; }

    public string Text { get; }

    public byte[]? Bytes { get; }

    public bool IsHex { get; }

    public int Line { get; }

    public int Column { get; }

    public int Offset { get; }

    public static SmlToken EndOfFile(int line, int column, int offset) =>
        new(SmlTokenKind.EndOfFile, string.Empty, null, false, line, column, offset);

    public static SmlToken Punctuation(SmlTokenKind kind, int line, int column, int offset) =>
        new(kind, string.Empty, null, false, line, column, offset);
}
