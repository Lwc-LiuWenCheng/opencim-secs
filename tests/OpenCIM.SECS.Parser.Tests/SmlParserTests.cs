using System.Text;
using OpenCim.Secs.Contracts;

namespace OpenCim.Secs.Parser.Tests;

/// <summary>SML 解析（sml-syntax-reference §2–§8）：规范/紧凑、头属性、转义与错误定位。</summary>
public sealed class SmlParserTests
{
    [Fact]
    public void ParsesCanonicalSampleIntoModel()
    {
        var message = SmlParser.Parse(TestSamples.ReadSml("s6f11-nested"));

        Assert.Equal(6, message.Header.Stream);
        Assert.Equal(11, message.Header.Function);
        Assert.True(message.Header.WBit);
        Assert.False(message.Header.IsReply);

        Assert.NotNull(message.Body);
        Assert.Equal(3, message.Body.Children.Count);
        Assert.Equal(1001u, message.Body.Children[0].Value);
        Assert.Equal("LP01", Encoding.UTF8.GetString((byte[])message.Body.Children[1].Children[0].Children[1].Children[0].Value!));
        Assert.Empty(message.Body.Children[2].Children);
    }

    [Fact]
    public void ParsesCompactForm()
    {
        const string compact =
            "S6F11 W | L,3(U4=1001, L,1(L,2(U4=1, L,2(A=\"LP01\", A=\"FOUP123456\"))), L,0) | 40B";

        var message = SmlParser.Parse(compact);

        Assert.Equal(TestSamples.ReadSml("s6f11-nested"), SmlRenderer.Canonical(message));
        Assert.Equal(TestSamples.ReadHex("s6f11-nested"), E5ItemCodec.Encode(message.Body!));
    }

    [Fact]
    public void ParsesCompactHeaderOnly()
    {
        var message = SmlParser.Parse("S1F1 W | - | 0B");
        Assert.Null(message.Body);
        Assert.True(message.Header.WBit);
        Assert.Equal(1, message.Header.Stream);
        Assert.Equal(1, message.Header.Function);
    }

    [Fact]
    public void ParsesCompactMultiValuesAndUnknownFormat()
    {
        var message = SmlParser.Parse("S1F2 | L,2(U1=[1,2,3], ?12=0x0102) | 11B");

        Assert.NotNull(message.Body);
        Assert.Equal(new byte[] { 1, 2, 3 }, message.Body.Children[0].Value);
        Assert.Equal(SecsItemFormat.Unknown, message.Body.Children[1].Format);
        Assert.Equal((ushort)12, message.Body.Children[1].FormatOctal);
    }

    [Fact]
    public void ParsesHeaderAttributes()
    {
        var message = SmlParser.Parse(
            """
            S6F11 W { sid=101, sysb=42, ptype=0, stype=0 }
            L,0
            """);

        Assert.Equal(101, message.Header.SessionId);
        Assert.Equal(42u, message.Header.SystemBytes);
        Assert.Equal(0, message.Header.PType);
        Assert.Equal(0, message.Header.SType);
        Assert.NotNull(message.Body);
    }

    [Fact]
    public void ParsesCommentsAndIsCaseInsensitive()
    {
        var message = SmlParser.Parse(
            """
            // header
            s1f14
            /* body */
            l,0
            """);

        Assert.Equal(1, message.Header.Stream);
        Assert.Equal(14, message.Header.Function);
        Assert.False(message.Header.WBit);
        Assert.True(message.Body!.IsList);
    }

    [Fact]
    public void ParsesStringEscapes()
    {
        var message = SmlParser.Parse("S1F2\nA [4] \"A\\\"B\\n\"");

        Assert.Equal(new byte[] { 0x41, 0x22, 0x42, 0x0A }, message.Body!.Value);

        var hex = SmlParser.Parse("S1F2\nA [2] \"\\x00\\xFF\"");
        Assert.Equal(new byte[] { 0x00, 0xFF }, hex.Body!.Value);

        var unicode = SmlParser.Parse("S1F2\nA [3] \"\\u4E2D\"");
        Assert.Equal(Encoding.UTF8.GetBytes("中"), unicode.Body!.Value);
    }

    [Fact]
    public void ParsesRootScalarAndBodyFragment()
    {
        var message = SmlParser.Parse("S1F2\nU4 [1] 1");
        Assert.Equal(SecsItemFormat.U4, message.Body!.Format);
        Assert.Equal(1u, message.Body.Value);

        var fragment = SmlParser.ParseBody("L,1\n  1. U4 [1] 1");
        Assert.True(fragment.IsList);
        Assert.Single(fragment.Children);
    }

    [Fact]
    public void ParsesHexBitPatternForSignedAndUnsigned()
    {
        var signed = SmlParser.Parse("S1F2\nI1 [1] 0xFF");
        Assert.Equal((sbyte)-1, signed.Body!.Value);

        var unsigned = SmlParser.Parse("S1F2\nU1 [1] 0xFF");
        Assert.Equal((byte)255, unsigned.Body!.Value);
    }

    [Fact]
    public void ParsesBooleanAndEmptyArrays()
    {
        var message = SmlParser.Parse("S1F2\nL,2\n  1. BOOLEAN [2] TRUE FALSE\n  2. U4 [0]");

        Assert.NotNull(message.Body);
        Assert.Equal(new[] { true, false }, message.Body.Children[0].Value);
        Assert.Equal(Array.Empty<uint>(), message.Body.Children[1].Value);
    }

    [Fact]
    public void PlaceholderIsRejectedWithPosition()
    {
        var exception = Assert.Throws<SmlParseException>(() => SmlParser.Parse("S1F2\nA [1] <MDLN>"));
        Assert.Contains("形式定义不可直接发送", exception.Message, StringComparison.Ordinal);
        Assert.True(exception.Line > 0);
        Assert.True(exception.Column > 0);
    }

    [Fact]
    public void LengthMismatchIsRejected()
    {
        Assert.Throws<SmlParseException>(() => SmlParser.Parse("S1F2\nA [5] \"LP01\""));
        Assert.Throws<SmlParseException>(() => SmlParser.Parse("S1F2\nU4 [9] 1"));
    }

    [Fact]
    public void SequenceMismatchIsRejected()
    {
        Assert.Throws<SmlParseException>(() => SmlParser.Parse(
            "S1F2\nL,2\n  1. U4 [1] 1\n  3. U4 [1] 2"));
    }

    [Fact]
    public void OutOfRangeAndUnknownFormatAreRejected()
    {
        Assert.Throws<SmlParseException>(() => SmlParser.Parse("S1F2\nU1 [1] 256"));
        Assert.Throws<SmlParseException>(() => SmlParser.Parse("S1F2\nZ9 [1] 1"));
    }

    [Fact]
    public void MissingHeaderIsRejected()
    {
        Assert.Throws<SmlParseException>(() => SmlParser.Parse("L,0"));
    }

    [Fact]
    public void CompactLengthMismatchIsRejected()
    {
        Assert.Throws<SmlParseException>(() => SmlParser.Parse("S1F1 W | - | 9B"));
    }

    [Fact]
    public void CompactUnknownFormatHasNoLengthAmbiguity()
    {
        var message = SmlParser.Parse("S1F2 | ?12=0x0102 | 4B");
        Assert.Equal(SecsItemFormat.Unknown, message.Body!.Format);
        Assert.Equal(new byte[] { 0x01, 0x02 }, message.Body.Value);
    }

    [Fact]
    public void DepthAndElementLimitsAreEnforced()
    {
        var nested = "S1F2\nL,1\n  1. L,1\n     1. L,0";
        Assert.Throws<SmlParseException>(() => SmlParser.Parse(nested, new SmlParserOptions { MaxDepth = 1 }));

        var twoElements = "S1F2\nL,2\n  1. U1 [1] 1\n  2. U1 [1] 2";
        Assert.Throws<SmlParseException>(() => SmlParser.Parse(twoElements, new SmlParserOptions { MaxElements = 1 }));
    }

    [Fact]
    public void StringByteLimitIsEnforced()
    {
        Assert.Throws<SmlParseException>(() => SmlParser.Parse(
            "S1F2\nA [4] \"LP01\"",
            new SmlParserOptions { MaxStringBytes = 2 }));
    }
}
