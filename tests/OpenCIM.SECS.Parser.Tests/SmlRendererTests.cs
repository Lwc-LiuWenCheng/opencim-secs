using OpenCim.Secs.Contracts;

namespace OpenCim.Secs.Parser.Tests;

/// <summary>SML 渲染（sml-syntax-reference §9）：三种形式、长度、转义与截断。</summary>
public sealed class SmlRendererTests
{
    [Fact]
    public void CanonicalMatchesGoldenFile()
    {
        var message = SmlParser.Parse(TestSamples.ReadSml("s6f11-nested"));
        Assert.Equal(TestSamples.ReadSml("s6f11-nested"), SmlRenderer.Canonical(message));
    }

    [Fact]
    public void CanonicalHeaderOnly()
    {
        var message = new SecsMessage(new SecsHeader(1, 1, wBit: true));
        Assert.Equal("S1F1 W", SmlRenderer.Canonical(message));
    }

    [Fact]
    public void CanonicalEscapesNonPrintableBytesLosslessly()
    {
        var item = new SecsItem(SecsItemFormat.A, new byte[] { 0x41, 0x22, 0x0A, 0xFF });
        var message = new SecsMessage(new SecsHeader(1, 2), item);

        var text = SmlRenderer.Canonical(message);
        Assert.Contains("A [4] \"A\\\"\\n\\xFF\"", text, StringComparison.Ordinal);

        var parsed = SmlParser.Parse(text);
        Assert.Equal(new byte[] { 0x41, 0x22, 0x0A, 0xFF }, parsed.Body!.Value);
        Assert.Equal(text, SmlRenderer.Canonical(parsed));
    }

    [Fact]
    public void CanonicalIncludesOptionalHeaderAttributes()
    {
        var message = new SecsMessage(new SecsHeader(6, 11, true, 101, 42));
        var text = SmlRenderer.Canonical(message, new SmlRenderOptions { IncludeHeaderAttributes = true });

        Assert.Equal("S6F11 W { sid=101, sysb=42, ptype=0, stype=0 }", text);
        Assert.Equal(message.Header.SessionId, SmlParser.Parse(text).Header.SessionId);
    }

    [Fact]
    public void CompactIsSingleLineWithLength()
    {
        var message = SmlParser.Parse(TestSamples.ReadSml("s6f11-nested"));
        var text = SmlRenderer.Compact(message);

        Assert.DoesNotContain("\n", text, StringComparison.Ordinal);
        Assert.StartsWith("S6F11 W | L,3(", text, StringComparison.Ordinal);
        Assert.EndsWith("| 40B", text, StringComparison.Ordinal);
        Assert.Equal(
            SmlRenderer.Canonical(message),
            SmlRenderer.Canonical(SmlParser.Parse(text)));
    }

    [Fact]
    public void CompactHeaderOnly()
    {
        var message = new SecsMessage(new SecsHeader(1, 1, wBit: true));
        Assert.Equal("S1F1 W | - | 0B", SmlRenderer.Compact(message));
    }

    [Fact]
    public void CompactTruncatesAtConfiguredLength()
    {
        var message = SmlParser.Parse(TestSamples.ReadSml("s6f11-nested"));
        var text = SmlRenderer.Compact(message, new SmlRenderOptions { MaxCompactLength = 48 });

        Assert.Equal(48, text.Length);
        Assert.Contains("truncated", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void HexShowsHeaderSummaryAndBodyBytes()
    {
        var parsed = SmlParser.Parse(TestSamples.ReadSml("s6f11-nested"));
        var message = new SecsMessage(new SecsHeader(6, 11, wBit: true, sessionId: 101, systemBytes: 42), parsed.Body);
        var text = SmlRenderer.Hex(message);

        Assert.Contains("S6F11 W", text, StringComparison.Ordinal);
        Assert.Contains("bodyLen=40", text, StringComparison.Ordinal);
        Assert.Contains("sysb=0x0000002A", text, StringComparison.Ordinal);
        Assert.Contains("01 03 B1", text, StringComparison.Ordinal);
        Assert.Contains("\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void HexTruncatesAtConfiguredLength()
    {
        var message = SmlParser.Parse(TestSamples.ReadSml("s6f11-nested"));
        var text = SmlRenderer.Hex(message, new SmlRenderOptions { MaxHexBytes = 4 });

        Assert.Contains("truncated, full=40B", text, StringComparison.Ordinal);
        Assert.Contains("01 03 B1 04", text, StringComparison.Ordinal);
    }

    [Fact]
    public void RendersUnknownFormat()
    {
        var message = SmlParser.Parse(TestSamples.ReadSml("unknown-format"));
        Assert.Contains("?12 [2] 0x0102", SmlRenderer.Canonical(message), StringComparison.Ordinal);
        Assert.Contains("?12=0x0102", SmlRenderer.Compact(message), StringComparison.Ordinal);
    }

    [Fact]
    public void RenderDispatchesAllForms()
    {
        var message = SmlParser.Parse(TestSamples.ReadSml("s1f14-link"));

        Assert.Equal(SmlRenderer.Canonical(message), SmlRenderer.Render(message, SmlForm.Canonical));
        Assert.Equal(SmlRenderer.Compact(message), SmlRenderer.Render(message, SmlForm.Compact));
        Assert.Equal(SmlRenderer.Hex(message), SmlRenderer.Render(message, SmlForm.Hex));
    }

    [Fact]
    public void CompactRoundTripsBackToBytes()
    {
        var original = TestSamples.ReadHex("s2f33-reports");
        var message = SmlParser.Parse(SmlRenderer.Compact(
            new SecsMessage(new SecsHeader(2, 33, wBit: true), E5ItemCodec.Decode(original))));

        Assert.Equal(original, E5ItemCodec.Encode(message.Body!));
    }
}
